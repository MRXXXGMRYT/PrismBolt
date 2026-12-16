using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismBolt.App.Icons;
using PrismBolt.App.Services;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.ViewModels;

public enum AddressSuggestionKind
{
    Command,
    Shortcut,
    Search,
}

/// <summary>One row in the address-bar drop-down.</summary>
public sealed record AddressSuggestion(
    string Title,
    string Subtitle,
    string Icon,
    string Value,
    AddressSuggestionKind Kind,
    string CommandId = "",
    string CommandArgument = "")
{
    public bool IsCommand => Kind == AddressSuggestionKind.Command;
}

public sealed record LoginPromptRequest(string Origin, string Url, string Username, string Password)
{
    public string SiteLabel
    {
        get
        {
            if (Uri.TryCreate(Url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            {
                return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
            }

            return Origin;
        }
    }
}

/// <summary>
/// M3 browsing tools: ad blocking, per-site tools, reading mode, captures, translation,
/// address-bar commands/suggestions, the password vault bridge, and link previews.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly HttpClient SuggestionClient = CreateSuggestionClient();

    private readonly AdBlockService _adBlock;
    private readonly VaultService _vault;
    private readonly DispatcherTimer _statusTimer = new(DispatcherPriority.Background);

    private CancellationTokenSource? _addressSuggestCts;
    private bool _suppressAddressSuggestions;
    private int _clipboardClearVersion;

    public ObservableCollection<AddressSuggestion> AddressSuggestions { get; } = new();

    [ObservableProperty]
    private bool _isAddressSuggestionsOpen;

    [ObservableProperty]
    private int _selectedAddressSuggestionIndex = -1;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusVisible;

    [ObservableProperty]
    private string _statusIcon = LucideIcons.Info;

    public event EventHandler? SiteSettingsRequested;
    public event EventHandler? ExtensionsRequested;
    public event EventHandler? VaultRequested;
    public event EventHandler<LoginPromptRequest>? SaveLoginRequested;
    public event EventHandler<string>? PeekRequested;

    public bool CanUsePageTools => ActiveTab?.CanUsePageTools == true;
    public bool IsReaderModeOn => ActiveTab?.IsReaderMode == true;
    public bool IsPageTranslated => ActiveTab?.IsTranslated == true;
    public bool IsSiteAdBlockActive => ActiveTab?.IsAdBlockActive == true;
    public bool HasBlockedRequests => ActiveTab?.HasBlockedRequests == true;
    public string BlockedCountLabel => ActiveTab?.BlockedCountLabel ?? string.Empty;
    public bool TranslateEnabled => _settings.Current.Translate.Enabled;
    public bool HasAddressSuggestions => AddressSuggestions.Count > 0;

    public string AdBlockToolTip
    {
        get
        {
            var tab = ActiveTab;
            if (tab is null || tab.IsHomeVisible)
            {
                return "Ad blocking";
            }

            if (!_adBlock.IsEnabled)
            {
                return "Ad blocking is off in Settings";
            }

            var host = tab.SiteHostLabel;
            if (!tab.IsAdBlockActive)
            {
                return $"Ad blocking is off for {host}";
            }

            return tab.BlockedCount > 0
                ? $"{tab.BlockedCount:N0} requests blocked on {host}"
                : $"Ad blocking is on for {host}";
        }
    }

    public string VaultLockLabel => _vault.IsUnlocked ? "Passwords unlocked" : "Passwords locked";

    public bool IsVaultUnlocked => _vault.IsUnlocked;

    private void InitializeTools()
    {
        _statusTimer.Interval = TimeSpan.FromSeconds(4);
        _statusTimer.Tick += OnStatusTimerTick;
        _vault.LockStateChanged += OnVaultLockStateChanged;
        _adBlock.EngineChanged += OnAdBlockStateChanged;
    }

    private void OnVaultLockStateChanged(object? sender, EventArgs e) => RaisePageToolFlags();

    private void OnAdBlockStateChanged(object? sender, EventArgs e) => RaisePageToolFlags();

    private static HttpClient CreateSuggestionClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) PrismBolt/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    // ----- Status toast -----

    public void ShowStatus(string message, string? icon = null)
    {
        if (_disposed)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            IsStatusVisible = false;
            return;
        }

        StatusMessage = message.Trim();
        StatusIcon = icon ?? LucideIcons.Info;
        IsStatusVisible = true;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private void OnStatusTimerTick(object? sender, EventArgs e)
    {
        _statusTimer.Stop();
        IsStatusVisible = false;
    }

    // ----- Address bar: commands and suggestions -----

    partial void OnAddressTextChanged(string value)
    {
        if (_suppressAddressSuggestions)
        {
            return;
        }

        if (!IsAddressBarFocused)
        {
            HideAddressSuggestions();
            return;
        }

        _ = RefreshAddressSuggestionsAsync(value);
    }

    partial void OnIsAddressSuggestionsOpenChanged(bool value)
    {
        if (!value)
        {
            SelectedAddressSuggestionIndex = -1;
        }
    }

    private async Task RefreshAddressSuggestionsAsync(string rawInput)
    {
        _addressSuggestCts?.Cancel();
        _addressSuggestCts?.Dispose();
        var cts = new CancellationTokenSource();
        _addressSuggestCts = cts;

        var input = rawInput.Trim();
        if (input.Length == 0)
        {
            HideAddressSuggestions();
            return;
        }

        try
        {
            var local = BuildLocalSuggestions(input);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            ApplyAddressSuggestions(local);

            if (!ShouldRequestWebSuggestions(input))
            {
                return;
            }

            await Task.Delay(180, cts.Token);
            var engine = ResolveEngine();
            var suggestionsUrl = engine.BuildSuggestionsUrl(input);
            if (string.IsNullOrWhiteSpace(suggestionsUrl))
            {
                return;
            }

            var json = await SuggestionClient.GetStringAsync(suggestionsUrl, cts.Token);
            if (cts.IsCancellationRequested || _disposed || !IsAddressBarFocused)
            {
                return;
            }

            if (!string.Equals(AddressText.Trim(), input, StringComparison.Ordinal))
            {
                return;
            }

            var combined = local.ToList();
            foreach (var item in engine.ParseSuggestions(json))
            {
                if (combined.Any(s => string.Equals(s.Title, item, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                combined.Add(new AddressSuggestion(
                    item,
                    $"Search with {engine.Name}",
                    LucideIcons.Search,
                    engine.BuildSearchUrl(item),
                    AddressSuggestionKind.Search));
            }

            ApplyAddressSuggestions(combined);
        }
        catch (OperationCanceledException)
        {
        }
        catch (HttpRequestException)
        {
            // Suggestions are optional; the typed text still navigates normally.
        }
        catch (Exception ex)
        {
            _log.Warn($"Address suggestions failed: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_addressSuggestCts, cts))
            {
                _addressSuggestCts = null;
                cts.Dispose();
            }
        }
    }

    private IReadOnlyList<AddressSuggestion> BuildLocalSuggestions(string input)
    {
        var items = new List<AddressSuggestion>();

        if (input[0] == AddressCommands.Prefix)
        {
            return BuildCommandSuggestions(input);
        }

        if (SiteShortcutMatcher.TryResolve(input, _settings.Current.Search.Shortcuts, out var shortcutUrl))
        {
            var keyword = input.Split([' ', '\t'], 2)[0].TrimStart('!');
            var shortcut = _settings.Current.Search.Shortcuts
                .FirstOrDefault(s => string.Equals(s.Keyword, keyword, StringComparison.OrdinalIgnoreCase));
            var name = string.IsNullOrWhiteSpace(shortcut?.Name) ? keyword : shortcut.Name;
            items.Add(new AddressSuggestion(
                $"{name}: {input[(input.IndexOfAny([' ', '\t']) + 1)..].Trim()}",
                $"Open {name} with the {keyword} shortcut",
                LucideIcons.Globe,
                shortcutUrl,
                AddressSuggestionKind.Shortcut));
        }

        var engine = ResolveEngine();
        if (!LooksLikeUrl(input))
        {
            items.Add(new AddressSuggestion(
                $"Search {engine.Name} for \u201c{input}\u201d",
                "Search",
                LucideIcons.Search,
                engine.BuildSearchUrl(input),
                AddressSuggestionKind.Search));
        }

        return items;
    }

    private static IReadOnlyList<AddressSuggestion> BuildCommandSuggestions(string fragment)
    {
        var items = new List<AddressSuggestion>();
        foreach (var command in AddressCommands.Match(fragment))
        {
            var alias = command.Aliases[0];
            items.Add(new AddressSuggestion(
                $":{alias}",
                command.Description,
                LucideIcons.SlidersHorizontal,
                $":{alias}",
                AddressSuggestionKind.Command,
                command.Id));
        }

        return items;
    }

    private static bool LooksLikeUrl(string input)
    {
        if (input.Contains("://", StringComparison.Ordinal))
        {
            return true;
        }

        if (input.Contains(' '))
        {
            return false;
        }

        return input.Contains('.') && input.IndexOf('.') < input.Length - 1;
    }

    private bool ShouldRequestWebSuggestions(string input)
    {
        if (!_settings.Current.Search.SuggestionsEnabled
            || input[0] == AddressCommands.Prefix
            || ActiveTab?.IsPrivate == true
            || input.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        // A bare host or a shortcut query is handled without contacting the provider.
        return !LooksLikeUrl(input)
            && !SiteShortcutMatcher.TryResolve(input, _settings.Current.Search.Shortcuts, out _);
    }

    private void ApplyAddressSuggestions(IReadOnlyList<AddressSuggestion> suggestions)
    {
        AddressSuggestions.Clear();
        foreach (var suggestion in suggestions.Take(9))
        {
            AddressSuggestions.Add(suggestion);
        }

        OnPropertyChanged(nameof(HasAddressSuggestions));
        IsAddressSuggestionsOpen = AddressSuggestions.Count > 0 && IsAddressBarFocused;
        SelectedAddressSuggestionIndex = -1;
    }

    public void HideAddressSuggestions()
    {
        _addressSuggestCts?.Cancel();
        _addressSuggestCts?.Dispose();
        _addressSuggestCts = null;
        IsAddressSuggestionsOpen = false;
        SelectedAddressSuggestionIndex = -1;
        if (AddressSuggestions.Count > 0)
        {
            AddressSuggestions.Clear();
            OnPropertyChanged(nameof(HasAddressSuggestions));
        }
    }

    public void MoveAddressSuggestionSelection(int delta)
    {
        if (!IsAddressSuggestionsOpen || AddressSuggestions.Count == 0)
        {
            return;
        }

        var count = AddressSuggestions.Count;
        var next = SelectedAddressSuggestionIndex;
        if (next < 0)
        {
            next = delta >= 0 ? 0 : count - 1;
        }
        else
        {
            next = ((next + delta) % count + count) % count;
        }

        SelectedAddressSuggestionIndex = next;
    }

    public void AcceptSelectedAddressSuggestion()
    {
        if (!IsAddressSuggestionsOpen || AddressSuggestions.Count == 0)
        {
            return;
        }

        var index = SelectedAddressSuggestionIndex;
        if (index < 0 || index >= AddressSuggestions.Count)
        {
            index = 0;
        }

        AcceptAddressSuggestion(AddressSuggestions[index]);
    }

    public void AcceptAddressSuggestion(AddressSuggestion? suggestion)
    {
        if (suggestion is null)
        {
            return;
        }

        HideAddressSuggestions();
        if (suggestion.IsCommand)
        {
            ExecuteAddressCommand(suggestion.CommandId, suggestion.CommandArgument);
            return;
        }

        SetAddressTextSilently(suggestion.Value);
        NavigateToUrl(suggestion.Value);
    }

    private void SetAddressTextSilently(string value)
    {
        _suppressAddressSuggestions = true;
        try
        {
            AddressText = value;
        }
        finally
        {
            _suppressAddressSuggestions = false;
        }
    }

    private void ExecuteAddressCommand(string commandId, string argument)
    {
        switch (commandId)
        {
            case "commands":
                SetAddressTextSilently(":");
                IsAddressBarFocused = true;
                ApplyAddressSuggestions(BuildCommandSuggestions(":"));
                IsAddressSuggestionsOpen = true;
                return;
            case "settings":
                SettingsRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "history":
                OpenHistoryPanel();
                break;
            case "downloads":
                OpenDownloadsPanel();
                break;
            case "bookmarks":
                OpenSidePanel(SidePanelKind.Bookmarks);
                break;
            case "pins":
                OpenSidePanel(SidePanelKind.Pinned);
                break;
            case "playing":
                OpenSidePanel(SidePanelKind.Playing);
                break;
            case "extensions":
                ExtensionsRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "passwords":
                VaultRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "reader":
                _ = ToggleReaderModeAsync();
                break;
            case "capture":
                _ = CapturePageAsync(argument.Contains("full", StringComparison.OrdinalIgnoreCase));
                break;
            case "translate":
                _ = TranslatePageAsync(argument);
                break;
            case "private":
                CreateNewPrivateTab();
                break;
            case "home":
                NavigateHome();
                break;
            default:
                ShowStatus($"Unknown address command \u201c:{commandId}\u201d.");
                break;
        }

        ResetAddressText();
    }

    // ----- Ad blocking -----

    [RelayCommand]
    private void ToggleSiteAdBlock() => _ = ToggleSiteAdBlockAsync();

    public async Task ToggleSiteAdBlockAsync()
    {
        var tab = ActiveTab;
        if (tab?.Session is null || !tab.CanUsePageTools)
        {
            return;
        }

        if (!_adBlock.IsEnabled)
        {
            ShowStatus("Ad blocking is off in Settings. Turn it on to block requests.", LucideIcons.ShieldOff);
            return;
        }

        var session = tab.Session;
        var settings = await session.LoadSiteSettingsAsync().ConfigureAwait(true)
            ?? session.GetOrCreateSiteSettings();
        settings.AdBlockEnabled = !settings.AdBlockEnabled;
        await session.SaveSiteSettingsAsync(settings).ConfigureAwait(true);
        RaisePageToolFlags();

        if (settings.AdBlockEnabled)
        {
            ShowStatus($"Ad blocking is on for {tab.SiteHostLabel}. Reload to block everything.", LucideIcons.ShieldCheck);
        }
        else
        {
            ShowStatus($"Ad blocking is off for {tab.SiteHostLabel}. Reload to restore blocked requests.", LucideIcons.ShieldOff);
        }
    }

    // ----- Reading mode / captures -----

    [RelayCommand]
    private void ToggleReaderMode() => _ = ToggleReaderModeAsync();

    public async Task ToggleReaderModeAsync()
    {
        var tab = ActiveTab;
        if (tab?.Session is null || !tab.CanUsePageTools)
        {
            ShowStatus("Reading mode isn't available on this page.");
            return;
        }

        var wasReader = tab.IsReaderMode;
        var ok = await tab.Session.ToggleReaderModeAsync().ConfigureAwait(true);
        RaisePageToolFlags();

        if (wasReader)
        {
            ShowStatus("Reading mode closed.", LucideIcons.BookOpen);
        }
        else if (ok)
        {
            ShowStatus("Reading mode is on. Use the toolbar again to return to the page.", LucideIcons.BookOpen);
        }
        else
        {
            ShowStatus("Reading mode couldn't find an article on this page.", LucideIcons.CircleAlert);
        }
    }

    [RelayCommand]
    private void CaptureViewport() => _ = CapturePageAsync(fullPage: false);

    [RelayCommand]
    private void CaptureFullPage() => _ = CapturePageAsync(fullPage: true);

    public async Task CapturePageAsync(bool fullPage)
    {
        var tab = ActiveTab;
        if (tab?.Session is null || !tab.CanUsePageTools)
        {
            ShowStatus("This page can't be captured.", LucideIcons.Image);
            return;
        }

        ShowStatus(fullPage ? "Capturing the full page\u2026" : "Capturing the visible page\u2026", LucideIcons.Image);
        var path = await tab.Session.CaptureScreenshotAsync(fullPage).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path))
        {
            ShowStatus("The page couldn't be captured.", LucideIcons.CircleAlert);
            return;
        }

        ShowStatus(
            $"Saved {(fullPage ? "full page" : "viewport")} capture to {Path.Combine("Downloads", "PrismBolt", "Captures")}\\{Path.GetFileName(path)}",
            LucideIcons.CircleCheck);
    }

    // ----- Translation -----

    [RelayCommand]
    private void TranslatePage() => _ = TranslatePageAsync();

    [RelayCommand]
    private void ShowOriginalPage()
    {
        var tab = ActiveTab;
        if (tab?.TranslatedFromUrl is not { Length: > 0 } original)
        {
            ShowStatus("This tab isn't showing a translated page.");
            return;
        }

        tab.TranslatedFromUrl = null;
        NavigateToUrl(original);
        ShowStatus("Showing the original page.", LucideIcons.Globe);
    }

    public async Task TranslatePageAsync(string? language = null)
    {
        var tab = ActiveTab;
        if (tab is null || !tab.CanUsePageTools)
        {
            ShowStatus("There's no page to translate.", LucideIcons.Globe);
            return;
        }

        if (!_settings.Current.Translate.Enabled)
        {
            ShowStatus("Google Translate is off. Turn it on in Settings \u203a Language first.", LucideIcons.CircleAlert);
            return;
        }

        if (tab.IsTranslated)
        {
            ShowOriginalPage();
            return;
        }

        var target = language;
        if (!TranslateUrl.TryNormalizeLanguage(target, out var normalized))
        {
            if (tab.Session is not null)
            {
                var site = await tab.Session.LoadSiteSettingsAsync().ConfigureAwait(true);
                target = site?.TranslateLanguage;
            }

            if (!TranslateUrl.TryNormalizeLanguage(target, out normalized))
            {
                target = _settings.Current.Translate.PreferredLanguage;
            }

            if (!TranslateUrl.TryNormalizeLanguage(target, out normalized))
            {
                normalized = "en";
            }
        }

        var translatedUrl = TranslateUrl.Build(tab.Url, normalized);
        if (string.IsNullOrWhiteSpace(translatedUrl))
        {
            ShowStatus("This page can't be sent through Google Translate.", LucideIcons.CircleAlert);
            return;
        }

        // Remember an explicit language per site so the next visit matches the request.
        if (!string.IsNullOrWhiteSpace(language)
            && tab.Session is not null
            && !tab.IsPrivate)
        {
            var settings = await tab.Session.LoadSiteSettingsAsync().ConfigureAwait(true)
                ?? tab.Session.GetOrCreateSiteSettings();
            settings.TranslateLanguage = normalized;
            await tab.Session.SaveSiteSettingsAsync(settings).ConfigureAwait(true);
        }

        tab.TranslatedFromUrl = tab.Url;
        NavigateToUrl(translatedUrl);
        ShowStatus($"Translating to {TranslateUrl.LanguageLabel(normalized)} with Google.", LucideIcons.Globe);
    }

    // ----- Per-site tools -----

    [RelayCommand]
    private void OpenSiteSettings()
    {
        if (ActiveTab?.Session is null || !CanUsePageTools)
        {
            ShowStatus("Open a page to adjust its settings.");
            return;
        }

        SiteSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void HideAnything() => _ = HideElementAsync();

    public async Task HideElementAsync()
    {
        var tab = ActiveTab;
        if (tab?.Session is null || !tab.CanUsePageTools)
        {
            ShowStatus("Open a page to hide elements.");
            return;
        }

        if (tab.IsPrivate)
        {
            ShowStatus("Hiding elements in a private tab stays in this tab only.");
        }

        var session = tab.Session;
        var selector = await session.PickElementAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(selector))
        {
            ShowStatus("Nothing was selected.", LucideIcons.EyeOff);
            return;
        }

        var settings = await session.LoadSiteSettingsAsync().ConfigureAwait(true)
            ?? session.GetOrCreateSiteSettings();
        var selectors = settings.HiddenSelectors
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (!selectors.Contains(selector, StringComparer.Ordinal))
        {
            selectors.Add(selector);
        }

        settings.HiddenSelectors = string.Join(", ", selectors);
        await session.SaveSiteSettingsAsync(settings).ConfigureAwait(true);
        ShowStatus($"Element hidden on {tab.SiteHostLabel}.", LucideIcons.EyeOff);
    }

    // ----- Extensions / vault -----

    [RelayCommand]
    private void OpenExtensions() => ExtensionsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenVault() => VaultRequested?.Invoke(this, EventArgs.Empty);

    public void HandleLoginCaptured(LoginCapturedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        SaveLoginRequested?.Invoke(this, new LoginPromptRequest(e.Origin, e.Url, e.Username, e.Password));
    }

    public void HandleLinkPeekRequested(string url)
    {
        if (_disposed)
        {
            return;
        }

        if (ActiveTab?.IsPrivate == true)
        {
            ShowStatus("Link previews are off in private tabs.", LucideIcons.EyeOff);
            return;
        }

        PeekRequested?.Invoke(this, url);
    }

    public async Task<bool> SaveLoginAsync(LoginPromptRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Password))
        {
            return false;
        }

        var entry = new PasswordEntry
        {
            Origin = request.Origin,
            Url = request.Url,
            Title = request.SiteLabel,
            Username = request.Username,
            Password = request.Password,
        };

        var result = await _vault.SaveLoginAsync(entry).ConfigureAwait(true);
        ShowStatus(
            result.Success ? (string.IsNullOrWhiteSpace(result.Message) ? "Password saved." : result.Message) : result.Message,
            result.Success ? LucideIcons.Lock : LucideIcons.CircleAlert);
        return result.Success;
    }

    public async Task<bool> FillPasswordAsync(PasswordEntry entry)
    {
        var tab = ActiveTab;
        if (tab?.Session is null || !tab.CanUsePageTools)
        {
            ShowStatus("Open the sign-in page first.", LucideIcons.Lock);
            return false;
        }

        if (tab.IsPrivate)
        {
            ShowStatus("Saved passwords don't fill in private tabs.", LucideIcons.ShieldOff);
            return false;
        }

        if (!await _vault.VerifyBeforeFillAsync().ConfigureAwait(true))
        {
            ShowStatus("Windows Hello verification was not completed.", LucideIcons.CircleAlert);
            return false;
        }

        var filled = await tab.Session.FillPasswordAsync(entry.Username, entry.Password).ConfigureAwait(true);
        if (!filled)
        {
            ShowStatus("No matching sign-in fields were found on this page.", LucideIcons.CircleAlert);
            return false;
        }

        _vault.Touch();
        ShowStatus($"Filled the saved login for {entry.DisplayTitle}.", LucideIcons.Check);
        return true;
    }

    public void CopyPassword(string value, bool sensitive)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        try
        {
            Clipboard.SetText(value);
            var version = ++_clipboardClearVersion;
            if (sensitive && _settings.Current.Vault.ClearClipboardAfterCopy)
            {
                _ = ClearClipboardLaterAsync(value, version);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Copying to the clipboard failed: {ex.Message}");
        }
    }

    private async Task ClearClipboardLaterAsync(string expected, int version)
    {
        await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        try
        {
            await dispatcher.InvokeAsync(() =>
            {
                if (version != _clipboardClearVersion || _disposed)
                {
                    return;
                }

                try
                {
                    if (Clipboard.ContainsText() && string.Equals(Clipboard.GetText(), expected, StringComparison.Ordinal))
                    {
                        Clipboard.Clear();
                    }
                }
                catch
                {
                }
            });
        }
        catch
        {
        }
    }

    // ----- Flag plumbing -----

    private void RaisePageToolFlags()
    {
        OnPropertyChanged(nameof(CanUsePageTools));
        OnPropertyChanged(nameof(IsReaderModeOn));
        OnPropertyChanged(nameof(IsPageTranslated));
        OnPropertyChanged(nameof(IsSiteAdBlockActive));
        OnPropertyChanged(nameof(HasBlockedRequests));
        OnPropertyChanged(nameof(BlockedCountLabel));
        OnPropertyChanged(nameof(AdBlockToolTip));
        OnPropertyChanged(nameof(TranslateEnabled));
        OnPropertyChanged(nameof(IsVaultUnlocked));
        OnPropertyChanged(nameof(VaultLockLabel));
    }

    private void DisposeTools()
    {
        _statusTimer.Stop();
        _statusTimer.Tick -= OnStatusTimerTick;
        _vault.LockStateChanged -= OnVaultLockStateChanged;
        _adBlock.EngineChanged -= OnAdBlockStateChanged;
        _clipboardClearVersion++;
        _addressSuggestCts?.Cancel();
        _addressSuggestCts?.Dispose();
        _addressSuggestCts = null;
        AddressSuggestions.Clear();
        IsAddressSuggestionsOpen = false;
        IsStatusVisible = false;
    }
}

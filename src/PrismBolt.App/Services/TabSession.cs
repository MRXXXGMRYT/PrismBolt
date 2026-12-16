using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PrismBolt.App.ViewModels;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>
/// Owns one WebView2 instance for one tab: navigation, history, favicons, private leases,
/// downloads, media/find bridge, accelerators, and per-tab error state.
/// </summary>
public sealed partial class TabSession : IDisposable
{
    internal static readonly HashSet<CoreWebView2WebErrorStatus> ConnectionFallbackStatuses =
    [
        CoreWebView2WebErrorStatus.CannotConnect,
        CoreWebView2WebErrorStatus.ConnectionAborted,
        CoreWebView2WebErrorStatus.ConnectionReset,
        CoreWebView2WebErrorStatus.Disconnected,
        CoreWebView2WebErrorStatus.ServerUnreachable,
    ];

    internal static readonly HashSet<CoreWebView2PermissionKind> AllowedPermissions =
    [
        CoreWebView2PermissionKind.ClipboardRead,
        CoreWebView2PermissionKind.Autoplay,
        CoreWebView2PermissionKind.PersistentStorage,
    ];

    private readonly TabViewModel _tab;
    private readonly SettingsService _settings;
    private readonly WebViewEnvironmentService _environments;
    private readonly FaviconCacheService _favicons;
    private readonly ProfileDataService _data;
    private readonly FileLogger _log;
    private readonly string _profileId;
    private readonly string _privateSessionKey;
    private readonly bool _isPrivate;

    private Task? _initTask;
    private CoreWebView2? _core;
    private bool _disposed;
    private bool _hasPrivateLease;
    private bool _historyRecordedForCurrent;
    private bool _fallbackEligible;
    private bool _fallbackTried;
    private ulong _latestNavigationId;
    private string? _currentNavigationUri;
    private string? _lastFailedUrl;
    private string? _acceleratorScriptId;

    public WebView2 View { get; }

    public TabSession(TabViewModel tab)
    {
        _tab = tab ?? throw new ArgumentNullException(nameof(tab));
        var services = App.Services;
        _settings = services.GetRequiredService<SettingsService>();
        _environments = services.GetRequiredService<WebViewEnvironmentService>();
        _favicons = services.GetRequiredService<FaviconCacheService>();
        _data = services.GetRequiredService<ProfileDataService>();
        _log = services.GetRequiredService<FileLogger>();
        _adBlock = services.GetRequiredService<AdBlockService>();
        _userscripts = services.GetRequiredService<UserscriptService>();
        _profileId = services.GetRequiredService<ProfileService>().ActiveProfileId;
        _isPrivate = tab.IsPrivate;
        _privateSessionKey = _isPrivate
            ? (_settings.Current.Privacy.PrivateTabIsolation == PrivateTabIsolationMode.PerTabProfile
                ? tab.Id.ToString("N")
                : "shared")
            : string.Empty;

        View = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 12, 12, 14),
            Visibility = Visibility.Collapsed,
        };

        _adBlock.EngineChanged += OnAdBlockEngineChanged;
        _userscripts.Changed += OnUserscriptsChanged;
        LoginCaptured += OnOwnerLoginCaptured;
        LinkPeekRequested += OnOwnerLinkPeekRequested;
    }

    private void OnOwnerLoginCaptured(object? sender, LoginCapturedEventArgs e) =>
        _tab.Owner.HandleLoginCaptured(e);

    private void OnOwnerLinkPeekRequested(object? sender, string url) =>
        _tab.Owner.HandleLinkPeekRequested(url);

    public Task EnsureInitializedAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        return _initTask ??= InitializeCoreAsync();
    }

    private async Task InitializeCoreAsync()
    {
        try
        {
            CoreWebView2Environment environment;
            if (_isPrivate)
            {
                environment = await _environments.AcquirePrivateEnvironmentAsync(_profileId, _privateSessionKey).ConfigureAwait(true);
                _hasPrivateLease = true;
                if (_disposed)
                {
                    _environments.ReleasePrivateEnvironment(_profileId, _privateSessionKey);
                    _hasPrivateLease = false;
                    return;
                }
            }
            else
            {
                environment = await _environments.GetEnvironmentAsync(_profileId, isPrivate: false).ConfigureAwait(true);
            }

            if (_disposed)
            {
                return;
            }

            await View.EnsureCoreWebView2Async(environment);
            if (_disposed)
            {
                return;
            }

            _core = View.CoreWebView2
                ?? throw new InvalidOperationException("WebView2 did not create a browser instance.");

            ApplyCoreSettings();
            WireCoreEvents();
            await InstallAcceleratorScriptAsync(executeInCurrentDocument: false);
            await InstallMediaScriptAsync(executeInCurrentDocument: false);
            await InstallPageToolsScriptAsync(executeInCurrentDocument: false);
            await ApplyUserscriptsAsync(executeInCurrentDocument: false);

            var initial = _tab.InitialTarget;
            _tab.InitialTarget = null;
            if (initial is not null && !_disposed)
            {
                await NavigateCoreAsync(initial);
            }
        }
        catch (Exception ex)
        {
            _initTask = null;
            if (!_disposed)
            {
                _log.Exception($"WebView2 initialization failed for tab {_tab.Id}", ex);
                ShowInitializationError(ex);
            }
        }
    }

    public async Task NavigateAsync(NavigationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        try
        {
            await EnsureInitializedAsync();
            if (_disposed || _core is null)
            {
                return;
            }

            await NavigateCoreAsync(target);
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                _log.Exception($"Navigation failed for tab {_tab.Id}", ex);
                ShowInitializationError(ex);
            }
        }
    }

    private Task NavigateCoreAsync(NavigationTarget target)
    {
        if (_core is null)
        {
            return Task.CompletedTask;
        }

        Resume();
        _tab.InitialTarget = null;
        _fallbackEligible = target.ImplicitHttps;
        _fallbackTried = false;
        _lastFailedUrl = null;
        _tab.IsHomeVisible = false;
        _tab.ErrorMessage = null;
        _tab.ErrorDetail = null;
        _tab.Title = string.Empty;
        _tab.Url = target.Url;
        _tab.Favicon = _favicons.TryGetCached(target.Url, _isPrivate);
        _tab.Owner.OnTabNavigationStarted(_tab);
        ResetMediaState();

        _core.Navigate(target.Url);
        if (ReferenceEquals(_tab.Owner.ActiveTab, _tab))
        {
            View.Focus();
        }

        return Task.CompletedTask;
    }

    public void GoBack()
    {
        if (_core?.CanGoBack == true)
        {
            _core.GoBack();
        }
    }

    public void GoForward()
    {
        if (_core?.CanGoForward == true)
        {
            _core.GoForward();
        }
    }

    public void Reload()
    {
        if (_tab.ErrorMessage is not null)
        {
            _ = RetryAsync();
            return;
        }

        _core?.Reload();
    }

    public void HardReload() => _ = HardReloadAsync();

    private async Task HardReloadAsync()
    {
        if (_core is null)
        {
            return;
        }

        try
        {
            await _core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
        }
        catch (Exception ex)
        {
            _log.Warn($"Hard reload failed: {ex.Message}");
        }
    }

    public void OpenDevTools()
    {
        try
        {
            _core?.OpenDevToolsWindow();
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not open DevTools: {ex.Message}");
        }
    }

    public void Focus()
    {
        if (!_disposed && View.Visibility == Visibility.Visible)
        {
            View.Focus();
        }
    }

    public async Task<bool> TrySuspendAsync()
    {
        if (_disposed || _core is null || _tab.IsHomeVisible || _tab.HasError)
        {
            return false;
        }

        try
        {
            var suspended = await _core.TrySuspendAsync().ConfigureAwait(true);
            if (suspended && !_disposed)
            {
                _tab.IsSleeping = true;
            }

            return suspended;
        }
        catch (Exception ex)
        {
            _log.Warn($"Tab suspend failed: {ex.Message}");
            return false;
        }
    }

    public void Resume()
    {
        if (_disposed || _core is null)
        {
            return;
        }

        try
        {
            if (_tab.IsSleeping || _core.IsSuspended)
            {
                _core.Resume();
            }
        }
        catch
        {
        }

        _tab.IsSleeping = false;
    }

    public async Task ToggleMediaPlaybackAsync()
    {
        if (_disposed || _core is null)
        {
            return;
        }

        try
        {
            await _core.ExecuteScriptAsync("""
                (() => {
                  const all = Array.from(document.querySelectorAll('video,audio'));
                  if (!all.length) { return; }
                  const playing = all.find(e => !e.paused && !e.ended);
                  if (playing) { all.forEach(e => e.pause()); }
                  else {
                    const target = all.find(e => e.currentTime > 0) || all[0];
                    if (target) { target.play().catch(() => {}); }
                  }
                })()
                """);
        }
        catch (Exception ex)
        {
            _log.Warn($"Media toggle failed: {ex.Message}");
        }
    }

    public async Task<(int Count, int Index)> FindAsync(string query, bool caseSensitive)
    {
        if (_disposed || _core is null || _tab.IsHomeVisible || string.IsNullOrEmpty(query))
        {
            return (0, 0);
        }

        try
        {
            var queryJson = JsonSerializer.Serialize(query);
            var script = """
                (() => {
                  const query = __QUERY__;
                  const caseSensitive = __CASE__;
                  const roots = [];
                  const walker = document.createTreeWalker(document.body || document.documentElement, NodeFilter.SHOW_TEXT, {
                    acceptNode(node) {
                      const parent = node.parentElement;
                      if (!parent) { return NodeFilter.FILTER_REJECT; }
                      const tag = parent.tagName;
                      if (tag === 'SCRIPT' || tag === 'STYLE' || tag === 'NOSCRIPT' || tag === 'TEXTAREA') { return NodeFilter.FILTER_REJECT; }
                      return node.nodeValue && node.nodeValue.trim().length ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT;
                    }
                  });
                  let node;
                  while ((node = walker.nextNode())) { roots.push(node); }
                  const needle = caseSensitive ? query : query.toLowerCase();
                  const ranges = [];
                  for (const textNode of roots) {
                    const text = textNode.nodeValue || '';
                    const haystack = caseSensitive ? text : text.toLowerCase();
                    if (!haystack) { continue; }
                    let from = 0;
                    while (from <= haystack.length - needle.length) {
                      const at = haystack.indexOf(needle, from);
                      if (at < 0) { break; }
                      const range = document.createRange();
                      range.setStart(textNode, at);
                      range.setEnd(textNode, at + needle.length);
                      ranges.push(range);
                      from = at + Math.max(1, needle.length);
                    }
                  }
                  window.__pbFindRanges = ranges;
                  window.__pbFindIndex = 0;
                  if (!ranges.length) {
                    window.getSelection()?.removeAllRanges();
                    return { count: 0, index: 0 };
                  }
                  const show = (i) => {
                    const range = ranges[i];
                    const selection = window.getSelection();
                    selection?.removeAllRanges();
                    selection?.addRange(range);
                    const el = range.startContainer.parentElement;
                    if (el) { el.scrollIntoView({ block: 'center', inline: 'nearest' }); }
                  };
                  show(0);
                  return { count: ranges.length, index: 1 };
                })()
                """.Replace("__QUERY__", queryJson, StringComparison.Ordinal)
                   .Replace("__CASE__", caseSensitive ? "true" : "false", StringComparison.Ordinal);
            return ParseFindResult(await _core.ExecuteScriptAsync(script).ConfigureAwait(true));
        }
        catch (Exception ex)
        {
            _log.Warn($"Find failed: {ex.Message}");
            return (0, 0);
        }
    }

    public async Task<(int Count, int Index)> FindMoveAsync(int delta)
    {
        if (_disposed || _core is null || _tab.IsHomeVisible)
        {
            return (0, 0);
        }

        try
        {
            var script = """
                (() => {
                  const ranges = window.__pbFindRanges || [];
                  if (!ranges.length) { return { count: 0, index: 0 }; }
                  let index = window.__pbFindIndex || 0;
                  index = ((index + (__DELTA__)) % ranges.length + ranges.length) % ranges.length;
                  window.__pbFindIndex = index;
                  const range = ranges[index];
                  const selection = window.getSelection();
                  selection?.removeAllRanges();
                  selection?.addRange(range);
                  const el = range.startContainer.parentElement;
                  if (el) { el.scrollIntoView({ block: 'center', inline: 'nearest' }); }
                  return { count: ranges.length, index: index + 1 };
                })()
                """.Replace("__DELTA__", delta.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            return ParseFindResult(await _core.ExecuteScriptAsync(script).ConfigureAwait(true));
        }
        catch (Exception ex)
        {
            _log.Warn($"Find move failed: {ex.Message}");
            return (0, 0);
        }
    }

    public async Task ClearFindAsync()
    {
        if (_disposed || _core is null)
        {
            return;
        }

        try
        {
            await _core.ExecuteScriptAsync("window.__pbFindRanges = []; window.__pbFindIndex = 0; window.getSelection()?.removeAllRanges();");
        }
        catch
        {
        }
    }

    private static (int Count, int Index) ParseFindResult(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                using var inner = JsonDocument.Parse(root.GetString() ?? "{}");
                return ReadFindResult(inner.RootElement);
            }

            return ReadFindResult(root);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static (int Count, int Index) ReadFindResult(JsonElement element)
    {
        var count = element.TryGetProperty("count", out var c) && c.TryGetInt32(out var cv) ? cv : 0;
        var index = element.TryGetProperty("index", out var i) && i.TryGetInt32(out var iv) ? iv : 0;
        return (count, index);
    }

    public void GoHome()
    {
        _tab.IsHomeVisible = true;
        _tab.ErrorMessage = null;
        _tab.ErrorDetail = null;
        _tab.Title = string.Empty;
        _tab.Url = string.Empty;
        _tab.Favicon = null;
        _tab.IsLoading = false;
        _tab.CanGoBack = false;
        _tab.CanGoForward = false;
        _tab.IsBookmarked = false;
        _tab.IsSleeping = false;
        _tab.BlockedCount = 0;
        _tab.IsReaderMode = false;
        _tab.TranslatedFromUrl = null;
        _tab.IsAdBlockActive = _adBlock.IsEnabled;
        ResetMediaState();
        Resume();
        _tab.Owner.OnTabWentHome(_tab);
    }

    public async Task RetryAsync()
    {
        var failedUrl = _lastFailedUrl;
        await EnsureInitializedAsync();
        if (_disposed || _core is null)
        {
            return;
        }

        _tab.ErrorMessage = null;
        _tab.ErrorDetail = null;
        if (!string.IsNullOrWhiteSpace(failedUrl))
        {
            await NavigateAsync(new NavigationTarget(NavigationKind.Url, failedUrl, null, false));
        }
        else
        {
            _core.Reload();
        }
    }

    public async Task ApplySettingsAsync()
    {
        if (_disposed || _core is null)
        {
            return;
        }

        try
        {
            ApplyProfileSettings(_settings.Current);
            await InstallAcceleratorScriptAsync(executeInCurrentDocument: true);
            await ApplyPageToolSettingsAsync();
        }
        catch (Exception ex)
        {
            _log.Warn($"Applying WebView2 settings failed: {ex.Message}");
        }
    }

    private void ApplyCoreSettings()
    {
        if (_core is null)
        {
            return;
        }

        var coreSettings = _core.Settings;
        coreSettings.AreBrowserAcceleratorKeysEnabled = false;
        coreSettings.AreDefaultContextMenusEnabled = true;
        coreSettings.AreDevToolsEnabled = true;
        coreSettings.IsStatusBarEnabled = false;
        coreSettings.IsZoomControlEnabled = true;
        coreSettings.IsPinchZoomEnabled = true;
        coreSettings.IsSwipeNavigationEnabled = false;
        coreSettings.IsGeneralAutofillEnabled = false;
        coreSettings.IsPasswordAutosaveEnabled = false;
        coreSettings.IsBuiltInErrorPageEnabled = false;
        coreSettings.IsWebMessageEnabled = true;
        ApplyProfileSettings(_settings.Current);
    }

    private void ApplyProfileSettings(AppSettings settings)
    {
        if (_core is null)
        {
            return;
        }

        var profile = _core.Profile;
        profile.PreferredTrackingPreventionLevel = settings.Privacy.PreventCrossSiteTracking
            ? CoreWebView2TrackingPreventionLevel.Strict
            : CoreWebView2TrackingPreventionLevel.None;
        profile.IsGeneralAutofillEnabled = false;
        profile.IsPasswordAutosaveEnabled = false;

        try
        {
            var downloads = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "PrismBolt");
            Directory.CreateDirectory(downloads);
            profile.DefaultDownloadFolderPath = downloads;
        }
        catch
        {
        }
    }

    private void WireCoreEvents()
    {
        if (_core is null)
        {
            return;
        }

        _core.NavigationStarting += OnNavigationStarting;
        _core.SourceChanged += OnSourceChanged;
        _core.NavigationCompleted += OnNavigationCompleted;
        _core.HistoryChanged += OnHistoryChanged;
        _core.DocumentTitleChanged += OnDocumentTitleChanged;
        _core.FaviconChanged += OnFaviconChanged;
        _core.WebMessageReceived += OnWebMessageReceived;
        _core.NewWindowRequested += OnNewWindowRequested;
        _core.PermissionRequested += OnPermissionRequested;
        _core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;
        _core.WindowCloseRequested += OnWindowCloseRequested;
        _core.ProcessFailed += OnProcessFailed;
        _core.DownloadStarting += OnDownloadStarting;
        _core.WebResourceRequested += HandleWebResourceRequested;
        _core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
    }

    private void DetachCoreEvents()
    {
        if (_core is null)
        {
            return;
        }

        _core.NavigationStarting -= OnNavigationStarting;
        _core.SourceChanged -= OnSourceChanged;
        _core.NavigationCompleted -= OnNavigationCompleted;
        _core.HistoryChanged -= OnHistoryChanged;
        _core.DocumentTitleChanged -= OnDocumentTitleChanged;
        _core.FaviconChanged -= OnFaviconChanged;
        _core.WebMessageReceived -= OnWebMessageReceived;
        _core.NewWindowRequested -= OnNewWindowRequested;
        _core.PermissionRequested -= OnPermissionRequested;
        _core.LaunchingExternalUriScheme -= OnLaunchingExternalUriScheme;
        _core.WindowCloseRequested -= OnWindowCloseRequested;
        _core.ProcessFailed -= OnProcessFailed;
        _core.DownloadStarting -= OnDownloadStarting;
        try
        {
            _core.WebResourceRequested -= HandleWebResourceRequested;
            _core.RemoveWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        }
        catch (ArgumentException)
        {
        }
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        e.Handled = true;
        try
        {
            _tab.Owner.RegisterDownload(e.DownloadOperation, _isPrivate);
        }
        catch (Exception ex)
        {
            _log.Exception("Failed to register download", ex);
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _latestNavigationId = e.NavigationId;
        _currentNavigationUri = e.Uri;
        _historyRecordedForCurrent = false;
        _tab.BlockedCount = 0;
        _tab.IsReaderMode = false;
        if (!TranslateUrl.IsTranslated(e.Uri))
        {
            _tab.TranslatedFromUrl = null;
        }

        if (e.IsUserInitiated && !e.IsRedirected)
        {
            _fallbackEligible = false;
        }

        _tab.IsLoading = true;
        _tab.ErrorMessage = null;
        _tab.ErrorDetail = null;
        _tab.IsHomeVisible = false;
        _tab.IsBookmarked = false;
        ResetMediaState();
        _tab.Owner.OnTabNavigationStarted(_tab);

        if (!string.IsNullOrEmpty(e.Uri))
        {
            _tab.Url = e.Uri;
        }
    }

    private void OnSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (_disposed || _core is null)
        {
            return;
        }

        var source = _core.Source;
        if (!string.IsNullOrWhiteSpace(source))
        {
            _tab.Url = source;
            var cached = _favicons.TryGetCached(source, _isPrivate);
            if (cached is not null)
            {
                _tab.Favicon = cached;
            }

            _tab.Owner.OnTabLocationChanged(_tab);
        }
    }

    private async void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.NavigationId != _latestNavigationId)
        {
            return;
        }

        _tab.IsLoading = false;
        UpdateNavigationState();

        if (e.IsSuccess)
        {
            _fallbackEligible = false;
            _lastFailedUrl = null;
            _tab.ErrorMessage = null;
            _tab.ErrorDetail = null;
            UpdateTitleFromCore();

            var url = _core?.Source;
            if (IsWebUrl(url) && !_isPrivate && _settings.Current.Privacy.SaveHistory)
            {
                _historyRecordedForCurrent = true;
                var title = _core?.DocumentTitle ?? string.Empty;
                try
                {
                    await _data.History.RecordVisitAsync(url!, title);
                    _tab.Owner.NotifyHistoryChanged();
                    _tab.Owner.ScheduleHomeRefresh();
                }
                catch (Exception ex)
                {
                    _log.Exception($"History record failed for '{url}'", ex);
                }
            }

            _tab.Owner.OnTabNavigationCompleted(_tab);
            await PrepareSitePageAsync();
            await RefreshFaviconAsync();
            return;
        }

        if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
        {
            return;
        }

        if (TryUseHttpFallback(e.WebErrorStatus))
        {
            return;
        }

        ShowError(e.WebErrorStatus);
    }

    private void UpdateNavigationState()
    {
        if (_core is null)
        {
            return;
        }

        _tab.CanGoBack = _core.CanGoBack;
        _tab.CanGoForward = _core.CanGoForward;
    }

    private void OnHistoryChanged(object? sender, object e) => UpdateNavigationState();

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        if (_disposed)
        {
            return;
        }

        UpdateTitleFromCore();
        if (_historyRecordedForCurrent && _core is not null && !_isPrivate && IsWebUrl(_core.Source))
        {
            _ = UpdateHistoryTitleAsync(_core.Source, _core.DocumentTitle ?? string.Empty);
        }
    }

    private void UpdateTitleFromCore()
    {
        if (_core is null)
        {
            return;
        }

        _tab.Title = string.IsNullOrWhiteSpace(_core.DocumentTitle) ? string.Empty : _core.DocumentTitle.Trim();
    }

    private async Task UpdateHistoryTitleAsync(string url, string title)
    {
        try
        {
            await _data.History.UpdateTitleAsync(url, title);
            _tab.Owner.NotifyHistoryChanged();
            _tab.Owner.ScheduleHomeRefresh();
        }
        catch (Exception ex)
        {
            _log.Warn($"History title update failed for '{url}': {ex.Message}");
        }
    }

    private bool TryUseHttpFallback(CoreWebView2WebErrorStatus status)
    {
        if (!_fallbackEligible || _fallbackTried || _core is null)
        {
            return false;
        }

        if (!ConnectionFallbackStatuses.Contains(status))
        {
            return false;
        }

        var failed = _currentNavigationUri;
        if (string.IsNullOrWhiteSpace(failed) || !failed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var http = "http://" + failed["https://".Length..];
        _fallbackTried = true;
        _fallbackEligible = false;
        _tab.ErrorMessage = null;
        _tab.ErrorDetail = null;
        _tab.Url = http;
        _log.Info($"HTTPS connection failed; trying HTTP fallback for '{failed}'");
        _core.Navigate(http);
        return true;
    }

    private void ShowError(CoreWebView2WebErrorStatus status)
    {
        _lastFailedUrl = _currentNavigationUri;
        _tab.IsLoading = false;
        _tab.Favicon = null;
        _tab.ErrorMessage = "This page couldn't be loaded";
        _tab.ErrorDetail = $"{DescribeError(status)}\n{_currentNavigationUri ?? _tab.Url}";
        ResetMediaState();
    }

    private void ShowInitializationError(Exception exception)
    {
        _tab.IsLoading = false;
        _tab.IsHomeVisible = false;
        _tab.ErrorMessage = "The page couldn't be opened";
        _tab.ErrorDetail = exception.Message;
        ResetMediaState();
    }

    internal static string DescribeError(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved => "The server's address could not be found.",
        CoreWebView2WebErrorStatus.CannotConnect
            or CoreWebView2WebErrorStatus.ConnectionAborted
            or CoreWebView2WebErrorStatus.ConnectionReset
            or CoreWebView2WebErrorStatus.Disconnected => "The site refused the connection or is unreachable.",
        CoreWebView2WebErrorStatus.ServerUnreachable => "The server could not be reached.",
        CoreWebView2WebErrorStatus.Timeout => "The connection timed out.",
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect
            or CoreWebView2WebErrorStatus.CertificateExpired
            or CoreWebView2WebErrorStatus.CertificateRevoked
            or CoreWebView2WebErrorStatus.CertificateIsInvalid => "The site's security certificate is not valid.",
        CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse => "The server returned an invalid response.",
        CoreWebView2WebErrorStatus.RedirectFailed => "The redirect could not be completed.",
        CoreWebView2WebErrorStatus.ValidAuthenticationCredentialsRequired
            or CoreWebView2WebErrorStatus.ValidProxyAuthenticationRequired => "The server requires authentication.",
        _ => "The page could not be loaded.",
    };

    private async void OnFaviconChanged(object? sender, object e)
    {
        try
        {
            await RefreshFaviconAsync();
        }
        catch (Exception ex)
        {
            _log.Warn($"Favicon refresh failed: {ex.Message}");
        }
    }

    private async Task RefreshFaviconAsync()
    {
        if (_disposed || _core is null || _tab.IsHomeVisible)
        {
            return;
        }

        var url = _core.Source;
        if (!IsWebUrl(url))
        {
            return;
        }

        var image = await _favicons.GetFaviconAsync(url!, _core, _isPrivate);
        if (!_disposed && _core is not null && string.Equals(_core.Source, url, StringComparison.Ordinal))
        {
            _tab.Favicon = image;
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (_isPrivate)
        {
            if (string.IsNullOrWhiteSpace(e.Uri))
            {
                _tab.Owner.CreateTab(activate: true, isPrivate: true);
            }
            else
            {
                var target = AddressParser.Parse(e.Uri, SearchEngineCatalog.Resolve(_settings.Current.Search));
                if (target is not null)
                {
                    _tab.Owner.CreateTab(target, null, activate: true, isPrivate: true);
                }
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(e.Uri))
        {
            _tab.Owner.CreateTab();
        }
        else
        {
            _tab.Owner.OpenUrlInCompactOrMain(e.Uri);
        }
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        e.State = AllowedPermissions.Contains(e.PermissionKind)
            ? CoreWebView2PermissionState.Allow
            : CoreWebView2PermissionState.Deny;
        e.SavesInProfile = false;
        e.Handled = true;
    }

    private void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs e)
    {
        e.Cancel = true;
        if (!e.IsUserInitiated)
        {
            _log.Warn($"Blocked non-user-initiated external scheme launch: {e.Uri}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not launch external URI '{e.Uri}': {ex.Message}");
        }
    }

    private void OnWindowCloseRequested(object? sender, object e) => _tab.Owner.RequestCloseTab(_tab);

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e) =>
        _log.Warn($"WebView2 process failed ({e.ProcessFailedKind}, exit {e.ExitCode}) for tab {_tab.Id}");

    private void ResetMediaState()
    {
        _tab.HasMedia = false;
        _tab.IsMediaPlaying = false;
        _tab.MediaTitle = string.Empty;
        _tab.MediaArtist = string.Empty;
        _tab.Owner.NotifyTabMediaChanged();
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed || !IsTopLevelMessage(e.Source))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("pb", out var pb))
            {
                return;
            }

            switch (pb.GetString())
            {
                case "accel":
                    if (root.TryGetProperty("action", out var actionElement))
                    {
                        _tab.Owner.HandleAccelerator(actionElement.GetString());
                    }

                    break;
                case "media":
                    if (_tab.IsHomeVisible || _tab.HasError)
                    {
                        return;
                    }

                    _tab.HasMedia = root.TryGetProperty("hasMedia", out var hm) && hm.ValueKind == JsonValueKind.True;
                    _tab.IsMediaPlaying = root.TryGetProperty("playing", out var pl) && pl.ValueKind == JsonValueKind.True;
                    _tab.MediaTitle = root.TryGetProperty("title", out var ti) ? ti.GetString() ?? string.Empty : string.Empty;
                    _tab.MediaArtist = root.TryGetProperty("artist", out var ar) ? ar.GetString() ?? string.Empty : string.Empty;
                    _tab.Owner.NotifyTabMediaChanged();
                    break;
                case "peek":
                    HandlePeekMessage(root.TryGetProperty("url", out var peekUrl) ? peekUrl.GetString() : null);
                    break;
                case "login":
                    HandleLoginMessage(root);
                    break;
                case "picked":
                    HandlePickedMessage(root.TryGetProperty("selector", out var picked) ? picked.GetString() : null);
                    break;
            }
        }
        catch (JsonException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private bool IsTopLevelMessage(string source)
    {
        if (_core is null)
        {
            return false;
        }

        static string WithoutFragment(string? value) =>
            string.IsNullOrEmpty(value) ? string.Empty : value.Split('#')[0];

        return string.Equals(
            WithoutFragment(source),
            WithoutFragment(_core.Source),
            StringComparison.OrdinalIgnoreCase);
    }

    private async Task InstallAcceleratorScriptAsync(bool executeInCurrentDocument)
    {
        if (_core is null)
        {
            return;
        }

        try
        {
            if (_acceleratorScriptId is not null)
            {
                _core.RemoveScriptToExecuteOnDocumentCreated(_acceleratorScriptId);
                _acceleratorScriptId = null;
            }

            var script = BuildAcceleratorScript(_settings.Current.Behavior.ReopenClosedTabWithCtrlZ);
            _acceleratorScriptId = await _core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            if (executeInCurrentDocument)
            {
                await _core.ExecuteScriptAsync(script);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Accelerator script installation failed: {ex.Message}");
        }
    }

    private async Task InstallMediaScriptAsync(bool executeInCurrentDocument)
    {
        if (_core is null)
        {
            return;
        }

        try
        {
            var script = BuildMediaScript();
            await _core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            if (executeInCurrentDocument)
            {
                await _core.ExecuteScriptAsync(script);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Media script installation failed: {ex.Message}");
        }
    }

    internal static string BuildMediaScript() => """
        (() => {
          if (window.__pbMediaInstalled) { window.__pbScanMedia && window.__pbScanMedia(); return; }
          window.__pbMediaInstalled = true;
          let last = '';
          const isPlaying = (el) => !el.paused && !el.ended && el.readyState > 2;
          const report = () => {
            const all = Array.from(document.querySelectorAll('video,audio'));
            const active = all.find(isPlaying) || all.find(e => e.currentTime > 0 || !e.paused) || all[0];
            const hasMedia = all.length > 0;
            let title = '';
            let artist = '';
            const meta = navigator.mediaSession && navigator.mediaSession.metadata;
            if (meta) { title = meta.title || ''; artist = meta.artist || ''; }
            if (!title && active) { title = active.currentSrc || active.src || document.title || location.hostname; }
            if (!artist && active) { artist = document.title && document.title !== title ? document.title : location.hostname; }
            const payload = { pb: 'media', hasMedia, playing: !!(active && isPlaying(active)), title, artist };
            const key = JSON.stringify(payload);
            if (key !== last && window.chrome && window.chrome.webview) {
              last = key;
              window.chrome.webview.postMessage(payload);
            }
          };
          window.__pbScanMedia = report;
          const attach = (el) => {
            if (el.__pbMediaBound) { return; }
            el.__pbMediaBound = true;
            ['play','pause','ended','playing','loadedmetadata','emptied','volumechange'].forEach(n =>
              el.addEventListener(n, () => setTimeout(report, 30), true));
          };
          const scan = () => {
            document.querySelectorAll('video,audio').forEach(attach);
            report();
          };
          scan();
          try {
            const obs = new MutationObserver(() => scan());
            if (document.documentElement) {
              obs.observe(document.documentElement, { childList: true, subtree: true });
            }
          } catch {}
          setInterval(scan, 1600);
        })();
        """;

    internal static string BuildAcceleratorScript(bool reopenWithCtrlZ)
    {
        var ctrlZ = reopenWithCtrlZ ? "true" : "false";
        return """
            (() => {
              window.__pbReopenWithCtrlZ = __REOPEN_CTRLZ__;
              if (window.__pbAcceleratorsInstalled) { return; }
              window.__pbAcceleratorsInstalled = true;

              const isEditable = (el) => {
                if (!el || !el.tagName) { return false; }
                const tag = el.tagName.toLowerCase();
                return tag === 'input' || tag === 'textarea' || tag === 'select' || el.isContentEditable === true;
              };
              const post = (action) => {
                if (window.chrome && window.chrome.webview) {
                  window.chrome.webview.postMessage({ pb: 'accel', action });
                }
              };

              window.addEventListener('mousedown', (event) => {
                if (event.button === 3) { event.preventDefault(); post('back'); }
                else if (event.button === 4) { event.preventDefault(); post('forward'); }
              }, true);

              window.addEventListener('keydown', (event) => {
                if (event.defaultPrevented || !window.chrome || !window.chrome.webview) { return; }

                const code = event.code || '';
                const ctrl = event.ctrlKey;
                const shift = event.shiftKey;
                const alt = event.altKey;
                const meta = event.metaKey;
                const reopenWithCtrlZ = window.__pbReopenWithCtrlZ === true;
                let action = null;

                if (ctrl && alt && !meta) {
                  if (code === 'KeyS') { action = 'toggle-placement'; }
                } else if (ctrl && !alt && !meta) {
                  if (code === 'KeyT') { action = shift ? 'reopen-tab' : 'new-tab'; }
                  else if (code === 'KeyN' && shift) { action = 'new-private-tab'; }
                  else if (code === 'KeyW') { action = 'close-tab'; }
                  else if (code === 'KeyL') { action = 'focus-address'; }
                  else if (code === 'KeyR') { action = shift ? 'hard-reload' : 'reload'; }
                  else if (code === 'KeyI' && shift) { action = 'devtools'; }
                  else if (code === 'KeyF') { action = 'find'; }
                  else if (code === 'KeyJ') { action = 'downloads'; }
                  else if (code === 'KeyH') { action = 'history'; }
                  else if (code === 'KeyD') { action = 'bookmark-toggle'; }
                  else if (code === 'KeyZ' && !shift && reopenWithCtrlZ && !isEditable(event.target)) { action = 'reopen-tab'; }
                  else if (code === 'Tab') { action = shift ? 'prev-tab' : 'next-tab'; }
                  else if (code === 'Comma') { action = 'settings'; }
                  else if (/^Digit[1-9]$/.test(code)) { action = 'select-tab:' + code.charAt(5); }
                } else if (alt && !ctrl && !shift && !meta) {
                  if (code === 'ArrowLeft') { action = 'back'; }
                  else if (code === 'ArrowRight') { action = 'forward'; }
                } else if (!ctrl && !alt && !meta) {
                  if (code === 'F5') { action = shift ? 'hard-reload' : 'reload'; }
                  else if (code === 'F12') { action = 'devtools'; }
                  else if (code === 'F3') { action = shift ? 'find-prev' : 'find-next'; }
                  else if (code === 'Escape') { action = 'find-close'; }
                }

                if (action) {
                  event.preventDefault();
                  event.stopPropagation();
                  post(action);
                }
              }, true);
            })();
            """.Replace("__REOPEN_CTRLZ__", ctrlZ, StringComparison.Ordinal);
    }

    internal static bool IsWebUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposePageTools();
        try
        {
            DetachCoreEvents();
        }
        catch
        {
        }

        try
        {
            if (View.Parent is Panel panel)
            {
                panel.Children.Remove(View);
            }
        }
        catch
        {
        }

        try
        {
            View.Dispose();
        }
        catch
        {
        }

        _core = null;
        if (_hasPrivateLease)
        {
            _hasPrivateLease = false;
            _environments.ReleasePrivateEnvironment(_profileId, _privateSessionKey);
        }
    }
}

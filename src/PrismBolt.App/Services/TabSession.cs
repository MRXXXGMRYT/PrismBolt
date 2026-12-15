using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PrismBolt.App.ViewModels;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;
using PrismBolt.Data;

namespace PrismBolt.App.Services;

/// <summary>
/// Owns one WebView2 instance for one tab: navigation, history recording, favicons,
/// accelerators, and per-tab error state. Created by TabHost and never shared.
/// </summary>
public sealed class TabSession : IDisposable
{
    private static readonly HashSet<CoreWebView2WebErrorStatus> ConnectionFallbackStatuses =
    [
        CoreWebView2WebErrorStatus.CannotConnect,
        CoreWebView2WebErrorStatus.ConnectionAborted,
        CoreWebView2WebErrorStatus.ConnectionReset,
        CoreWebView2WebErrorStatus.Disconnected,
        CoreWebView2WebErrorStatus.ServerUnreachable,
    ];

    private static readonly HashSet<CoreWebView2PermissionKind> AllowedPermissions =
    [
        CoreWebView2PermissionKind.ClipboardRead,
        CoreWebView2PermissionKind.Autoplay,
        CoreWebView2PermissionKind.PersistentStorage,
    ];

    private readonly TabViewModel _tab;
    private readonly SettingsService _settings;
    private readonly WebViewEnvironmentService _environments;
    private readonly FaviconCacheService _favicons;
    private readonly HistoryRepository _history;
    private readonly FileLogger _log;
    private readonly string _profileId;

    private Task? _initTask;
    private CoreWebView2? _core;
    private bool _disposed;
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
        _history = services.GetRequiredService<HistoryRepository>();
        _log = services.GetRequiredService<FileLogger>();
        _profileId = services.GetRequiredService<ProfileService>().ActiveProfileId;

        View = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 12, 12, 14),
            Visibility = Visibility.Collapsed,
        };
    }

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
            var environment = await _environments.GetEnvironmentAsync(_profileId, _tab.IsPrivate);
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

        _tab.InitialTarget = null;
        _fallbackEligible = target.ImplicitHttps;
        _fallbackTried = false;
        _lastFailedUrl = null;
        _tab.IsHomeVisible = false;
        _tab.ErrorMessage = null;
        _tab.ErrorDetail = null;
        _tab.Title = string.Empty;
        _tab.Url = target.Url;
        _tab.Favicon = _favicons.TryGetCached(target.Url);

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

        if (e.IsUserInitiated && !e.IsRedirected)
        {
            _fallbackEligible = false;
        }

        _tab.IsLoading = true;
        _tab.ErrorMessage = null;
        _tab.ErrorDetail = null;
        _tab.IsHomeVisible = false;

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
            var cached = _favicons.TryGetCached(source);
            if (cached is not null)
            {
                _tab.Favicon = cached;
            }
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
            if (IsWebUrl(url) && !_tab.IsPrivate && _settings.Current.Privacy.SaveHistory)
            {
                _historyRecordedForCurrent = true;
                var title = _core?.DocumentTitle ?? string.Empty;
                try
                {
                    await _history.RecordVisitAsync(url!, title);
                    _tab.Owner.ScheduleHomeRefresh();
                }
                catch (Exception ex)
                {
                    _log.Exception($"History record failed for '{url}'", ex);
                }
            }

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

        if (_historyRecordedForCurrent && _core is not null && !_tab.IsPrivate && IsWebUrl(_core.Source))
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
            await _history.UpdateTitleAsync(url, title);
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
        if (string.IsNullOrWhiteSpace(failed)
            || !failed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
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
    }

    private void ShowInitializationError(Exception exception)
    {
        _tab.IsLoading = false;
        _tab.IsHomeVisible = false;
        _tab.ErrorMessage = "The page couldn't be opened";
        _tab.ErrorDetail = exception.Message;
    }

    private static string DescribeError(CoreWebView2WebErrorStatus status) => status switch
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

        var image = await _favicons.GetFaviconAsync(url!, _core);
        if (!_disposed && _core is not null && string.Equals(_core.Source, url, StringComparison.Ordinal))
        {
            _tab.Favicon = image;
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;

        if (string.IsNullOrWhiteSpace(e.Uri))
        {
            _tab.Owner.CreateTab();
        }
        else
        {
            _tab.Owner.OpenUrlInNewTab(e.Uri);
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

    private void OnWindowCloseRequested(object? sender, object e)
    {
        _tab.Owner.RequestCloseTab(_tab);
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        _log.Warn($"WebView2 process failed ({e.ProcessFailedKind}, exit {e.ExitCode}) for tab {_tab.Id}");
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
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("pb", out var pb)
                || pb.GetString() != "accel"
                || !root.TryGetProperty("action", out var actionElement))
            {
                return;
            }

            _tab.Owner.HandleAccelerator(actionElement.GetString());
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

    private static string BuildAcceleratorScript(bool reopenWithCtrlZ)
    {
        var ctrlZ = reopenWithCtrlZ ? "true" : "false";
        return """
            (() => {
              if (window.__pbAcceleratorsInstalled) { return; }
              window.__pbAcceleratorsInstalled = true;

              const isEditable = (el) => {
                if (!el || !el.tagName) { return false; }
                const tag = el.tagName.toLowerCase();
                return tag === 'input' || tag === 'textarea' || tag === 'select' || el.isContentEditable === true;
              };

              window.addEventListener('keydown', (event) => {
                if (event.defaultPrevented || !window.chrome || !window.chrome.webview) { return; }

                const code = event.code || '';
                const ctrl = event.ctrlKey;
                const shift = event.shiftKey;
                const alt = event.altKey;
                const meta = event.metaKey;
                const reopenWithCtrlZ = __REOPEN_CTRLZ__;
                let action = null;

                if (ctrl && alt && !meta) {
                  if (code === 'KeyS') { action = 'toggle-sidebar'; }
                } else if (ctrl && !alt && !meta) {
                  if (code === 'KeyT') { action = shift ? 'reopen-tab' : 'new-tab'; }
                  else if (code === 'KeyW') { action = 'close-tab'; }
                  else if (code === 'KeyL') { action = 'focus-address'; }
                  else if (code === 'KeyR') { action = shift ? 'hard-reload' : 'reload'; }
                  else if (code === 'KeyI' && shift) { action = 'devtools'; }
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
                }

                if (action) {
                  event.preventDefault();
                  event.stopPropagation();
                  window.chrome.webview.postMessage({ pb: 'accel', action: action });
                }
              }, true);
            })();
            """.Replace("__REOPEN_CTRLZ__", ctrlZ, StringComparison.Ordinal);
    }

    private static bool IsWebUrl(string? url) =>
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
    }
}

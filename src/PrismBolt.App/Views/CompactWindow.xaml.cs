using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using PrismBolt.App.Icons;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Views;

/// <summary>
/// Small always-separate browser window used for links that settings route away from the
/// main window. It shares the active profile's normal WebView2 environment (never a private
/// one), records history like a normal tab, and closes itself when the profile changes.
/// </summary>
public partial class CompactWindow : Window
{
    private readonly MainViewModel _main;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly ProfileDataService _data;
    private readonly WebViewEnvironmentService _environments;
    private readonly FileLogger _log;
    private readonly string _profileId;

    private CoreWebView2? _core;
    private Task? _initTask;
    private bool _initFailed;
    private bool _sourceInitialized;
    private bool _closed;
    private bool _disposed;
    private bool _addressFocused;
    private string? _acceleratorScriptId;
    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private NavigationTarget? _pendingTarget;
    private bool _historyRecordedForCurrent;
    private ulong _latestNavigationId;
    private string? _currentNavigationUri;
    private string? _lastFailedUrl;
    private bool _fallbackEligible;
    private bool _fallbackTried;

    public CompactWindow(
        MainViewModel main,
        ThemeService theme,
        SettingsService settings,
        ProfileDataService data,
        WebViewEnvironmentService environments,
        FileLogger log)
    {
        InitializeComponent();

        _main = main;
        _theme = theme;
        _settings = settings;
        _data = data;
        _environments = environments;
        _log = log;
        _profileId = main.ActiveProfileId;

        WindowControls.MinimizeRequested += OnMinimizeRequested;
        WindowControls.MaximizeRequested += OnMaximizeRequested;
        WindowControls.CloseRequested += OnCloseRequested;
        _theme.ThemeChanged += OnThemeChanged;
        _settings.Changed += OnSettingsChanged;
        _main.ProfileChanged += OnProfileChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        Closed += OnClosed;
    }

    /// <summary>Navigates this window. Safe to call before the window is shown.</summary>
    public void OpenUrl(string url)
    {
        if (_closed || _disposed || string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        var target = AddressParser.Parse(url, SearchEngineCatalog.Resolve(_settings.Current.Search));
        if (target is null)
        {
            return;
        }

        _pendingTarget = target;
        SetAddressText(target.Url);
        if (_core is not null)
        {
            _ = NavigatePendingAsync();
        }
        else
        {
            EnsureInitializationStarted();
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _sourceInitialized = true;
        WindowSizing.ClampToWorkArea(this);
        ApplyBackdrop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        WindowControls.SetMaximized(WindowState == WindowState.Maximized);
        EnsureInitializationStarted();
    }

    private void EnsureInitializationStarted()
    {
        if (_core is not null || _closed || _disposed)
        {
            return;
        }

        if (_initFailed)
        {
            _initTask = null;
            _initFailed = false;
        }

        if (_initTask is null)
        {
            _ = InitializeAsync();
        }
    }

    private async Task InitializeAsync()
    {
        if (_initTask is not null)
        {
            await _initTask;
            return;
        }

        _initTask = InitializeCoreAsync();
        try
        {
            await _initTask;
        }
        catch (Exception ex)
        {
            _initFailed = true;
            _log.Exception("Compact window WebView2 initialization failed", ex);
            ShowError("This page couldn't be opened", ex.Message);
        }
    }

    private async Task InitializeCoreAsync()
    {
        var environment = await _environments.GetEnvironmentAsync(_profileId, false);
        if (_closed || _disposed)
        {
            return;
        }

        await WebView.EnsureCoreWebView2Async(environment);
        if (_closed || _disposed)
        {
            return;
        }

        _core = WebView.CoreWebView2;
        ApplyCoreSettings();
        WireCoreEvents();
        await InstallAcceleratorScriptAsync(executeInCurrentDocument: false);
        await NavigatePendingAsync();
    }

    private async Task NavigatePendingAsync()
    {
        var target = _pendingTarget;
        if (target is null || _core is null || _closed || _disposed)
        {
            return;
        }

        _pendingTarget = null;
        _fallbackEligible = target.ImplicitHttps;
        _fallbackTried = false;
        _lastFailedUrl = null;
        HideError();
        SetAddressText(target.Url);
        SetLoading(true);

        try
        {
            _core.Navigate(target.Url);
        }
        catch (Exception ex)
        {
            ShowError("This page couldn't be loaded", ex.Message);
        }

        await Task.CompletedTask;
    }

    // ----- WebView2 wiring -----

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
        ApplyProfileSettings();
    }

    private void ApplyProfileSettings()
    {
        if (_core is null)
        {
            return;
        }

        var profile = _core.Profile;
        profile.PreferredTrackingPreventionLevel = _settings.Current.Privacy.PreventCrossSiteTracking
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
        _core.WebMessageReceived += OnWebMessageReceived;
        _core.NewWindowRequested += OnNewWindowRequested;
        _core.PermissionRequested += OnPermissionRequested;
        _core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;
        _core.WindowCloseRequested += OnWindowCloseRequested;
        _core.ProcessFailed += OnProcessFailed;
        _core.DownloadStarting += OnDownloadStarting;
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
        _core.WebMessageReceived -= OnWebMessageReceived;
        _core.NewWindowRequested -= OnNewWindowRequested;
        _core.PermissionRequested -= OnPermissionRequested;
        _core.LaunchingExternalUriScheme -= OnLaunchingExternalUriScheme;
        _core.WindowCloseRequested -= OnWindowCloseRequested;
        _core.ProcessFailed -= OnProcessFailed;
        _core.DownloadStarting -= OnDownloadStarting;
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

        HideError();
        SetLoading(true);
        if (!_addressFocused && !string.IsNullOrEmpty(e.Uri))
        {
            AddressBox.Text = e.Uri;
        }

        UpdateNavButtons();
    }

    private void OnSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (_disposed || _core is null)
        {
            return;
        }

        var source = _core.Source;
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        SetAddressText(source);
        AddressIcon.Text = source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? LucideIcons.Lock
            : LucideIcons.Globe;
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

        SetLoading(false);
        UpdateNavButtons();

        if (e.IsSuccess)
        {
            _fallbackEligible = false;
            _lastFailedUrl = null;
            HideError();
            WebView.Visibility = Visibility.Visible;
            UpdateTitleFromCore();
            await RecordHistoryAsync();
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

        ShowError("This page couldn't be loaded", $"{TabSession.DescribeError(e.WebErrorStatus)}\n{_currentNavigationUri ?? AddressBox.Text}");
    }

    private void OnHistoryChanged(object? sender, object e) => UpdateNavButtons();

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        if (_disposed || _core is null)
        {
            return;
        }

        UpdateTitleFromCore();
        if (_historyRecordedForCurrent && TabSession.IsWebUrl(_core.Source))
        {
            _ = UpdateHistoryTitleAsync(_core.Source!, _core.DocumentTitle ?? string.Empty);
        }
    }

    private void UpdateTitleFromCore()
    {
        if (_core is null)
        {
            return;
        }

        var title = string.IsNullOrWhiteSpace(_core.DocumentTitle)
            ? (string.IsNullOrWhiteSpace(_core.Source) ? "New tab" : _core.Source)
            : _core.DocumentTitle.Trim();
        TitleText.Text = title;
        Title = title;
    }

    private async Task RecordHistoryAsync()
    {
        if (_historyRecordedForCurrent || _core is null || !_settings.Current.Privacy.SaveHistory)
        {
            return;
        }

        var url = _core.Source;
        if (!TabSession.IsWebUrl(url))
        {
            return;
        }

        _historyRecordedForCurrent = true;
        try
        {
            await _data.History.RecordVisitAsync(url!, _core.DocumentTitle ?? string.Empty);
            _main.NotifyHistoryChanged();
            _main.ScheduleHomeRefresh();
        }
        catch (Exception ex)
        {
            _log.Exception($"Compact window history record failed for '{url}'", ex);
        }
    }

    private async Task UpdateHistoryTitleAsync(string url, string title)
    {
        try
        {
            await _data.History.UpdateTitleAsync(url, title);
            _main.NotifyHistoryChanged();
            _main.ScheduleHomeRefresh();
        }
        catch (Exception ex)
        {
            _log.Warn($"Compact window history title update failed for '{url}': {ex.Message}");
        }
    }

    private bool TryUseHttpFallback(CoreWebView2WebErrorStatus status)
    {
        if (!_fallbackEligible || _fallbackTried || _core is null
            || !TabSession.ConnectionFallbackStatuses.Contains(status))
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
        _log.Info($"Compact window HTTPS connection failed; trying HTTP fallback for '{failed}'");
        _core.Navigate(http);
        return true;
    }

    private void ShowError(string title, string detail)
    {
        _lastFailedUrl = _core?.Source ?? _currentNavigationUri;
        SetLoading(false);
        ErrorTitleText.Text = title;
        ErrorDetailText.Text = detail;
        ErrorPanel.Visibility = Visibility.Visible;
        WebView.Visibility = Visibility.Collapsed;
    }

    private void HideError()
    {
        ErrorPanel.Visibility = Visibility.Collapsed;
        if (_core is not null)
        {
            WebView.Visibility = Visibility.Visible;
        }
    }

    private void SetLoading(bool loading)
    {
        LoadingLine.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateNavButtons()
    {
        BackButton.IsEnabled = _core?.CanGoBack == true;
        ForwardButton.IsEnabled = _core?.CanGoForward == true;
    }

    // ----- WebView2 events -----

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        e.Handled = true;
        try
        {
            _main.RegisterDownload(e.DownloadOperation, false);
        }
        catch (Exception ex)
        {
            _log.Exception("Compact window failed to register download", ex);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (string.IsNullOrWhiteSpace(e.Uri))
        {
            _main.CreateNewTab();
        }
        else
        {
            _main.OpenUrlInNewTab(e.Uri);
        }

        ActivateMainWindow();
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        e.State = TabSession.AllowedPermissions.Contains(e.PermissionKind)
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

    private void OnWindowCloseRequested(object? sender, object e) => Close();

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e) =>
        _log.Warn($"Compact window WebView2 process failed ({e.ProcessFailedKind}, exit {e.ExitCode})");

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed)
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

            if (pb.GetString() == "accel" && root.TryGetProperty("action", out var actionElement))
            {
                HandleAcceleratorAction(actionElement.GetString());
            }
        }
        catch (JsonException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void HandleAcceleratorAction(string? action)
    {
        switch (action)
        {
            case "back":
                GoBack();
                break;
            case "forward":
                GoForward();
                break;
            case "reload":
                Reload();
                break;
            case "hard-reload":
                HardReload();
                break;
            case "focus-address":
                FocusAddressBar();
                break;
            case "devtools":
                _core?.OpenDevToolsWindow();
                break;
            case "close-tab":
                Close();
                break;
            case "new-tab":
                _main.CreateNewTab();
                ActivateMainWindow();
                Close();
                break;
            case "new-private-tab":
                _main.CreateNewPrivateTab();
                ActivateMainWindow();
                Close();
                break;
            case "settings":
                ActivateMainWindow();
                _main.OpenSettingsCommand.Execute(null);
                Close();
                break;
            case "downloads":
                _main.OpenDownloadsPanel();
                ActivateMainWindow();
                Close();
                break;
            case "history":
                _main.OpenHistoryPanel();
                ActivateMainWindow();
                Close();
                break;
            case "bookmark-toggle":
                ToggleBookmark();
                break;
        }
    }

    private void ToggleBookmark()
    {
        if (_core is null || !TabSession.IsWebUrl(_core.Source))
        {
            return;
        }

        _ = _main.AddBookmarkAsync(
            null,
            string.IsNullOrWhiteSpace(_core.DocumentTitle) ? _core.Source! : _core.DocumentTitle,
            _core.Source!);
    }

    private async Task InstallAcceleratorScriptAsync(bool executeInCurrentDocument)
    {
        if (_core is null)
        {
            return;
        }

        try
        {
            var script = TabSession.BuildAcceleratorScript(_settings.Current.Behavior.ReopenClosedTabWithCtrlZ);
            if (_acceleratorScriptId is not null)
            {
                try
                {
                    _core.RemoveScriptToExecuteOnDocumentCreated(_acceleratorScriptId);
                }
                catch (Exception ex)
                {
                    _log.Warn($"Could not remove old compact accelerator script: {ex.Message}");
                }

                _acceleratorScriptId = null;
            }

            _acceleratorScriptId = await _core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            if (executeInCurrentDocument)
            {
                await _core.ExecuteScriptAsync(script);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Compact window accelerator script installation failed: {ex.Message}");
        }
    }

    // ----- Navigation commands -----

    private void GoBack()
    {
        if (_core?.CanGoBack == true)
        {
            _core.GoBack();
        }
    }

    private void GoForward()
    {
        if (_core?.CanGoForward == true)
        {
            _core.GoForward();
        }
    }

    private void Reload()
    {
        if (_core is null)
        {
            return;
        }

        HideError();
        _core.Reload();
    }

    private void HardReload()
    {
        if (_core is null)
        {
            return;
        }

        HideError();
        _core.Reload();
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => GoBack();

    private void OnForwardClick(object sender, RoutedEventArgs e) => GoForward();

    private void OnReloadClick(object sender, RoutedEventArgs e) => Reload();

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (_core is null)
        {
            _initFailed = false;
            _initTask = null;
            EnsureInitializationStarted();
            return;
        }

        var url = _lastFailedUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            Reload();
            return;
        }

        var target = AddressParser.Parse(url, SearchEngineCatalog.Resolve(_settings.Current.Search));
        if (target is null)
        {
            return;
        }

        _pendingTarget = target;
        _ = NavigatePendingAsync();
    }

    private void OnOpenInMainClick(object sender, RoutedEventArgs e)
    {
        var url = _core?.Source;
        if (!TabSession.IsWebUrl(url))
        {
            url = AddressBox.Text;
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            _main.CreateNewTab();
        }
        else
        {
            _main.OpenUrlInNewTab(url);
        }

        ActivateMainWindow();
        Close();
    }

    // ----- Address bar -----

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var text = AddressBox.Text;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var target = AddressParser.Parse(text, SearchEngineCatalog.Resolve(_settings.Current.Search));
                if (target is not null)
                {
                    _pendingTarget = target;
                    if (_core is not null)
                    {
                        _ = NavigatePendingAsync();
                    }
                    else
                    {
                        EnsureInitializationStarted();
                    }
                }
            }

            if (_core is not null)
            {
                WebView.Focus();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ResetAddressText();
            WebView.Focus();
            e.Handled = true;
        }
    }

    private void OnAddressGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _addressFocused = true;
        AddressBox.SelectAll();
    }

    private void OnAddressLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _addressFocused = false;
        SetAddressText(_core?.Source ?? string.Empty);
    }

    private void SetAddressText(string text)
    {
        if (!_addressFocused && AddressBox.Text != text)
        {
            AddressBox.Text = text;
        }
    }

    private void ResetAddressText()
    {
        AddressBox.Text = _core?.Source ?? string.Empty;
        _addressFocused = false;
    }

    private void FocusAddressBar()
    {
        AddressBox.Focus();
        Keyboard.Focus(AddressBox);
        AddressBox.SelectAll();
    }

    // ----- Window chrome -----

    private void OnMinimizeRequested(object? sender, EventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRequested(object? sender, EventArgs e) => ToggleMaximize();

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnStateChanged(object? sender, EventArgs e) =>
        WindowControls.SetMaximized(WindowState == WindowState.Maximized);

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject original && FindAncestor<System.Windows.Controls.Button>(original) is not null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            e.Handled = true;
            return;
        }

        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            var restore = RestoreBounds;
            var mouse = e.GetPosition(this);
            var ratioX = ActualWidth > 0 ? mouse.X / ActualWidth : 0.5;
            var ratioY = ActualHeight > 0 ? mouse.Y / ActualHeight : 0.1;
            var screen = PointToScreen(mouse);
            var dpi = VisualTreeHelper.GetDpi(this);
            var screenDip = new Point(screen.X / dpi.DpiScaleX, screen.Y / dpi.DpiScaleY);

            WindowState = WindowState.Normal;
            Width = restore.Width;
            Height = restore.Height;
            Left = screenDip.X - (ratioX * Width);
            Top = Math.Max(0, screenDip.Y - (ratioY * Height));
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The mouse may have been released between the press and this call.
        }
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match)
            {
                return match;
            }

            node = VisualTreeHelper.GetParent(node);
        }

        return null;
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1)
        {
            GoBack();
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.XButton2)
        {
            GoForward();
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        var ctrl = modifiers.HasFlag(ModifierKeys.Control);
        var alt = modifiers.HasFlag(ModifierKeys.Alt);
        var shift = modifiers.HasFlag(ModifierKeys.Shift);
        var meta = modifiers.HasFlag(ModifierKeys.Windows);

        if (meta)
        {
            return;
        }

        if (ctrl && !alt)
        {
            if (key == Key.L && !shift)
            {
                FocusAddressBar();
                e.Handled = true;
            }
            else if (key == Key.W && !shift)
            {
                Close();
                e.Handled = true;
            }
            else if (key == Key.R)
            {
                if (shift)
                {
                    HardReload();
                }
                else
                {
                    Reload();
                }

                e.Handled = true;
            }
            else if (key == Key.T && !shift)
            {
                _main.CreateNewTab();
                ActivateMainWindow();
                Close();
                e.Handled = true;
            }
            else if (key == Key.N && shift)
            {
                _main.CreateNewPrivateTab();
                ActivateMainWindow();
                Close();
                e.Handled = true;
            }
            else if (key == Key.I && shift)
            {
                _core?.OpenDevToolsWindow();
                e.Handled = true;
            }
            else if (key == Key.OemComma && !shift)
            {
                ActivateMainWindow();
                _main.OpenSettingsCommand.Execute(null);
                Close();
                e.Handled = true;
            }
        }
        else if (alt && !ctrl && !shift)
        {
            if (key == Key.Left)
            {
                GoBack();
                e.Handled = true;
            }
            else if (key == Key.Right)
            {
                GoForward();
                e.Handled = true;
            }
        }
        else if (!ctrl && !alt && !meta)
        {
            if (key == Key.F5)
            {
                if (shift)
                {
                    HardReload();
                }
                else
                {
                    Reload();
                }

                e.Handled = true;
            }
            else if (key == Key.F12)
            {
                _core?.OpenDevToolsWindow();
                e.Handled = true;
            }
        }
    }

    // ----- Theme / settings / lifecycle -----

    private void ApplyBackdrop()
    {
        if (!_sourceInitialized)
        {
            return;
        }

        _backdrop = WindowEffects.Apply(this, _settings.Current.Appearance.Backdrop, _theme.IsDark);
        if (TryFindResource("WindowBackgroundBrush") is Brush solid)
        {
            Background = WindowEffects.WindowBackgroundFor(_backdrop, solid);
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyBackdrop();

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            ApplyProfileSettings();
            _ = InstallAcceleratorScriptAsync(executeInCurrentDocument: true);
        }
        catch (Exception ex)
        {
            _log.Warn($"Compact window settings update failed: {ex.Message}");
        }
    }

    private void OnProfileChanged(object? sender, EventArgs e)
    {
        if (!string.Equals(_main.ActiveProfileId, _profileId, StringComparison.OrdinalIgnoreCase))
        {
            Close();
        }
    }

    private void ActivateMainWindow()
    {
        if (Application.Current?.MainWindow is not { } main)
        {
            return;
        }

        if (main.WindowState == WindowState.Minimized)
        {
            main.WindowState = WindowState.Normal;
        }

        main.Activate();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _closed = true;
        _disposed = true;

        WindowControls.MinimizeRequested -= OnMinimizeRequested;
        WindowControls.MaximizeRequested -= OnMaximizeRequested;
        WindowControls.CloseRequested -= OnCloseRequested;
        _theme.ThemeChanged -= OnThemeChanged;
        _settings.Changed -= OnSettingsChanged;
        _main.ProfileChanged -= OnProfileChanged;

        try
        {
            if (_core is not null)
            {
                DetachCoreEvents();
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Compact window event detach failed: {ex.Message}");
        }

        _core = null;

        try
        {
            WebView.Dispose();
        }
        catch (Exception ex)
        {
            _log.Warn($"Compact window WebView dispose failed: {ex.Message}");
        }
    }
}

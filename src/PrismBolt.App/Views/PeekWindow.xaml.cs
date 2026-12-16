using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Views;

/// <summary>
/// Small, non-modal link preview opened with Alt+Click. Preview tabs are never used in
/// private tabs, so this window always runs against the normal profile environment.
/// </summary>
public partial class PeekWindow : Window
{
    private readonly MainViewModel _main;
    private readonly WebViewEnvironmentService _environments;
    private readonly ProfileService _profiles;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;
    private readonly string _url;
    private readonly Uri? _uri;

    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private bool _sourceInitialized;
    private bool _initialized;
    private bool _disposed;

    public PeekWindow(
        MainViewModel main,
        string url,
        WebViewEnvironmentService environments,
        ProfileService profiles,
        ThemeService theme,
        SettingsService settings,
        FileLogger log)
    {
        InitializeComponent();

        _main = main;
        _environments = environments;
        _profiles = profiles;
        _theme = theme;
        _settings = settings;
        _log = log;
        _url = url;

        UriText();
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            _uri = uri;
            HostText.Text = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                ? uri.Host[4..]
                : uri.Host;
        }
        else
        {
            OpenButton.IsEnabled = false;
            ShowError("This link can't be previewed.");
        }

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void UriText()
    {
        UrlText.Text = _url;
        UrlText.ToolTip = _url;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_uri is null)
        {
            return;
        }

        try
        {
            var environment = await _environments
                .GetEnvironmentAsync(_profiles.ActiveProfileId, isPrivate: false)
                .ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            await PreviewView.EnsureCoreWebView2Async(environment).ConfigureAwait(true);
            if (_disposed || PreviewView.CoreWebView2 is not { } core)
            {
                return;
            }

            _initialized = true;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.NewWindowRequested += OnNewWindowRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;

            PreviewView.Visibility = Visibility.Visible;
            core.Navigate(_uri.AbsoluteUri);
        }
        catch (Exception ex)
        {
            _log.Warn($"Link preview failed: {ex.Message}");
            ShowError("The preview could not be loaded. The link can still be opened in a tab.");
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!string.IsNullOrWhiteSpace(e.Uri))
        {
            _main.CreateTab(
                new NavigationTarget(NavigationKind.Url, e.Uri, null, false),
                null,
                activate: true);
            Close();
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        LoadingPanel.Visibility = Visibility.Visible;
        ErrorPanel.Visibility = Visibility.Collapsed;
        PreviewView.Visibility = Visibility.Visible;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        LoadingPanel.Visibility = Visibility.Collapsed;
        if (!e.IsSuccess)
        {
            ShowError($"The page could not be previewed ({e.WebErrorStatus}).");
            return;
        }

        if (PreviewView.CoreWebView2 is { } core)
        {
            if (!string.IsNullOrWhiteSpace(core.DocumentTitle))
            {
                Title = core.DocumentTitle;
            }

            UrlText.Text = core.Source;
            UrlText.ToolTip = core.Source;
        }
    }

    private void ShowError(string message)
    {
        LoadingPanel.Visibility = Visibility.Collapsed;
        PreviewView.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Visible;
        ErrorText.Text = message;
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (_uri is null)
        {
            return;
        }

        _main.CreateTab(
            new NavigationTarget(NavigationKind.Url, _uri.AbsoluteUri, null, false),
            null,
            activate: true);
        Close();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_url);
            HostText.Text = "Link copied";
        }
        catch (Exception ex)
        {
            _log.Warn($"Copying the preview link failed: {ex.Message}");
            HostText.Text = "The link could not be copied";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _sourceInitialized = true;
        WindowSizing.ClampToWorkArea(this, margin: 24, owner: Owner);
        ApplyBackdrop();
    }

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

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _disposed = true;
        SourceInitialized -= OnSourceInitialized;
        Loaded -= OnLoaded;
        Closed -= OnClosed;

        if (_initialized && PreviewView.CoreWebView2 is { } core)
        {
            core.NewWindowRequested -= OnNewWindowRequested;
            core.NavigationStarting -= OnNavigationStarting;
            core.NavigationCompleted -= OnNavigationCompleted;
            PreviewView.Dispose();
        }
    }
}

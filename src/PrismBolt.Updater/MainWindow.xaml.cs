using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PrismBolt.App.Icons;
using PrismBolt.Core.Updater;

namespace PrismBolt.Updater;

public partial class MainWindow : Window
{
    private readonly UpdaterArguments _args;
    private readonly UpdaterEnvironment _environment;
    private readonly CancellationTokenSource _lifetime = new();

    private CancellationTokenSource? _operation;
    private UpdateCheckResult? _check;
    private string? _downloadedInstaller;
    private bool _installing;
    private bool _launching;

    public int ExitCode { get; private set; }

    public MainWindow(UpdaterArguments args, UpdaterEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(environment);

        InitializeComponent();

        _args = args;
        _environment = environment;
        FeedText.Text = environment.FeedUrl;

        Loaded += OnLoaded;
        Closing += OnWindowClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _ = StartCheckAsync();
    }

    private async Task StartCheckAsync()
    {
        ResetOperation();
        var token = _operation!.Token;

        _installing = false;
        _launching = false;
        ExitCode = 0;
        ShowPanel(CheckingPanel);
        CheckingStatusText.Text = "Contacting the update feed…";
        TitleCloseButton.IsEnabled = true;

        try
        {
            using var client = new GitHubReleaseClient();
            var result = await UpdaterEngine.CheckAsync(_environment, client, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _check = result;
            if (result.IsUpdateAvailable)
            {
                ShowAvailable(result);
            }
            else
            {
                ShowCurrent(result);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_lifetime.IsCancellationRequested)
            {
                ExitCode = 0;
                Close();
            }
        }
        catch (Exception ex)
        {
            ShowResult(
                success: false,
                "Couldn't check for updates",
                ex.Message,
                canRetry: true);
        }
    }

    private void ShowCurrent(UpdateCheckResult result)
    {
        CurrentSummaryText.Text = $"PrismBolt {result.CurrentVersion} is the latest version.";
        CurrentDetailText.Text = "PrismBolt will open in a moment. You can also open it right away.";
        CurrentFeedText.Text = "Update feed: " + _environment.FeedUrl;
        ShowPanel(CurrentPanel);
        _ = AutoLaunchWhenCurrentAsync();
    }

    private async Task AutoLaunchWhenCurrentAsync()
    {
        var token = _operation?.Token ?? _lifetime.Token;
        try
        {
            await Task.Delay(1800, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_lifetime.IsCancellationRequested || _launching || _installing)
        {
            return;
        }

        LaunchAndClose();
    }

    private void ShowAvailable(UpdateCheckResult result)
    {
        var asset = GitHubReleaseParser.SelectInstallerAsset(result.Release);
        if (asset is null)
        {
            ShowResult(
                success: false,
                "No installer available",
                $"Release {result.LatestVersion} does not include a downloadable setup executable.",
                canRetry: true);
            return;
        }

        UpdateSummaryText.Text =
            $"PrismBolt {result.LatestVersion} is available. You have version {result.CurrentVersion}.";
        ReleaseNotesText.Text = TrimReleaseNotes(result.Release.Body);
        AssetNameText.Text = asset.Name;
        AssetMetaText.Text = asset.Size > 0 ? UpdaterEngine.FormatBytes(asset.Size) : string.Empty;
        ShowPanel(AvailablePanel);
    }

    private static string TrimReleaseNotes(string? body)
    {
        var text = (body ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0)
        {
            return "No release notes were provided for this update.";
        }

        const int limit = 1400;
        return text.Length <= limit ? text : text[..limit].TrimEnd() + "…";
    }

    private async void OnUpdateNowClick(object sender, RoutedEventArgs e)
    {
        await StartInstallAsync();
    }

    private async Task StartInstallAsync()
    {
        if (_check is null || _installing)
        {
            return;
        }

        var result = _check;
        ResetOperation();
        _downloadedInstaller = null;
        _installing = false;
        var token = _operation!.Token;

        ShowProgress(
            "Downloading update",
            $"PrismBolt {result.LatestVersion} is downloading.",
            LucideIcons.Download);
        ProgressStatusText.Text = "Starting download…";
        ProgressDetailText.Text = "0%";
        ProgressCancelButton.Visibility = Visibility.Visible;
        ProgressCancelButton.IsEnabled = true;
        ProgressFootnote.Text =
            "Keep this window open while the update downloads. Your profiles, history, and settings are kept.";

        try
        {
            using var client = new GitHubReleaseClient();
            string installerPath;

            if (!string.IsNullOrWhiteSpace(_args.InstallerPath))
            {
                installerPath = Path.GetFullPath(_args.InstallerPath);
                if (!File.Exists(installerPath))
                {
                    throw new UpdateException("The installer file was not found: " + installerPath);
                }

                ProgressStatusText.Text = "Using the provided installer…";
            }
            else
            {
                var asset = GitHubReleaseParser.SelectInstallerAsset(result.Release)
                    ?? throw new UpdateException("The release does not include a downloadable setup executable.");

                var downloadProgress = new Progress<UpdateDownloadProgress>(OnDownloadProgress);
                var status = new Progress<string>(text =>
                {
                    if (!_installing)
                    {
                        ProgressStatusText.Text = text;
                    }
                });

                installerPath = await UpdaterEngine.DownloadAndVerifyAsync(
                    client,
                    result.Release,
                    asset,
                    result.LatestVersion,
                    _environment.Token,
                    downloadProgress,
                    status,
                    token);
                _downloadedInstaller = installerPath;
            }

            if (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }

            _installing = true;
            ProgressTitleText.Text = "Installing update";
            ProgressIcon.Text = LucideIcons.RotateCw;
            ProgressSubtitleText.Text =
                $"PrismBolt {result.LatestVersion} is replacing version {result.CurrentVersion}.";
            ProgressStatusText.Text = "Closing PrismBolt…";
            ProgressBar.Value = 100;
            ProgressDetailText.Text = "Installing";
            ProgressCancelButton.Visibility = Visibility.Collapsed;
            ProgressCancelButton.IsEnabled = false;
            TitleCloseButton.IsEnabled = false;
            ProgressFootnote.Text =
                "Setup is replacing the program files. This window closes automatically when the update finishes.";

            var installStatus = new Progress<string>(text => ProgressStatusText.Text = text);
            await UpdaterEngine.CloseRunningAppAsync(_environment.AppDir, installStatus, token);
            await UpdaterEngine.RunInstallerAsync(installerPath, _environment.AppDir, installStatus, token);

            var downloaded = _downloadedInstaller;
            _downloadedInstaller = null;
            UpdaterEngine.DeleteDownloadedInstaller(downloaded);

            _installing = false;
            TitleCloseButton.IsEnabled = true;
            ShowResult(
                success: true,
                "PrismBolt was updated",
                $"PrismBolt {result.LatestVersion} is installed and opening now. Your profiles, history, and settings were kept.",
                canRetry: false);
        }
        catch (OperationCanceledException)
        {
            _installing = false;
            TitleCloseButton.IsEnabled = true;
            if (_downloadedInstaller is not null)
            {
                UpdaterEngine.DeleteDownloadedInstaller(_downloadedInstaller);
                _downloadedInstaller = null;
            }

            if (_lifetime.IsCancellationRequested)
            {
                return;
            }

            // The user cancelled the download: return to the update prompt so they can retry.
            _check = result;
            ShowAvailable(result);
        }
        catch (Exception ex)
        {
            var wasInstalling = _installing;
            _installing = false;
            TitleCloseButton.IsEnabled = true;
            if (_downloadedInstaller is not null)
            {
                UpdaterEngine.DeleteDownloadedInstaller(_downloadedInstaller);
                _downloadedInstaller = null;
            }

            if (_lifetime.IsCancellationRequested)
            {
                return;
            }

            ShowResult(
                success: false,
                wasInstalling ? "The update couldn't be installed" : "The update couldn't be downloaded",
                ex.Message,
                canRetry: true);
        }
    }

    private void OnDownloadProgress(UpdateDownloadProgress progress)
    {
        if (_installing || _lifetime.IsCancellationRequested)
        {
            return;
        }

        if (progress.Percent is double percent)
        {
            ProgressBar.Value = percent;
            var received = UpdaterEngine.FormatBytes(progress.BytesReceived);
            var total = progress.TotalBytes is > 0 ? UpdaterEngine.FormatBytes(progress.TotalBytes.Value) : null;
            ProgressDetailText.Text = total is null
                ? $"{Math.Round(percent):0}%"
                : $"{Math.Round(percent):0}% · {received} of {total}";
        }
        else
        {
            ProgressBar.Value = 0;
            ProgressDetailText.Text = UpdaterEngine.FormatBytes(progress.BytesReceived) + " downloaded";
        }
    }

    private void ShowProgress(string title, string subtitle, string icon)
    {
        ProgressTitleText.Text = title;
        ProgressSubtitleText.Text = subtitle;
        ProgressIcon.Text = icon;
        ProgressStatusText.Text = "Preparing update…";
        ProgressBar.Value = 0;
        ProgressDetailText.Text = "0%";
        ProgressCancelButton.Visibility = Visibility.Visible;
        ProgressCancelButton.IsEnabled = true;
        ProgressFootnote.Text =
            "Keep this window open while the update downloads. Your profiles, history, and settings are kept.";
        ShowPanel(ProgressPanel);
    }

    private void ShowResult(bool success, string title, string message, bool canRetry)
    {
        var successBrush = (Brush)FindResource("SuccessBrush");
        var dangerBrush = (Brush)FindResource("DangerBrush");
        var successSurface = (Brush)FindResource("SuccessSurfaceBrush");
        var dangerSurface = (Brush)FindResource("DangerSurfaceBrush");

        ResultIconBorder.Background = success ? successSurface : dangerSurface;
        ResultIcon.Foreground = success ? successBrush : dangerBrush;
        ResultIcon.Text = success ? LucideIcons.CircleCheck : LucideIcons.CircleAlert;
        ResultTitle.Text = title;
        ResultMessage.Text = message;
        ResultRetryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        ResultFinishButton.Content = success ? "Finish" : "Close";
        if (!success)
        {
            ExitCode = 1;
        }

        ShowPanel(ResultPanel);
    }

    private void LaunchAndClose()
    {
        if (_launching)
        {
            return;
        }

        _launching = true;
        try
        {
            UpdaterEngine.LaunchApp(_environment.AppDir);
            ExitCode = 0;
            Close();
        }
        catch (UpdateException ex)
        {
            _launching = false;
            ShowResult(false, "PrismBolt couldn't start", ex.Message, canRetry: false);
        }
    }

    private void ResetOperation()
    {
        _operation?.Cancel();
        _operation?.Dispose();
        _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
    }

    private void ShowPanel(UIElement panel)
    {
        CheckingPanel.Visibility = ReferenceEquals(panel, CheckingPanel) ? Visibility.Visible : Visibility.Collapsed;
        AvailablePanel.Visibility = ReferenceEquals(panel, AvailablePanel) ? Visibility.Visible : Visibility.Collapsed;
        CurrentPanel.Visibility = ReferenceEquals(panel, CurrentPanel) ? Visibility.Visible : Visibility.Collapsed;
        ProgressPanel.Visibility = ReferenceEquals(panel, ProgressPanel) ? Visibility.Visible : Visibility.Collapsed;
        ResultPanel.Visibility = ReferenceEquals(panel, ResultPanel) ? Visibility.Visible : Visibility.Collapsed;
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
            // The mouse may have been released between the press and this call.
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_installing)
        {
            return;
        }

        Close();
    }

    private void OnOpenAppClick(object sender, RoutedEventArgs e)
    {
        if (_installing || _launching)
        {
            return;
        }

        _operation?.Cancel();
        LaunchAndClose();
    }

    private void OnCancelOperationClick(object sender, RoutedEventArgs e)
    {
        if (_installing)
        {
            return;
        }

        _operation?.Cancel();
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        _ = StartCheckAsync();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_installing)
        {
            e.Cancel = true;
            return;
        }

        _operation?.Cancel();
        _lifetime.Cancel();

        if (_downloadedInstaller is not null)
        {
            var downloaded = _downloadedInstaller;
            _downloadedInstaller = null;
            UpdaterEngine.DeleteDownloadedInstaller(downloaded);
        }
    }
}

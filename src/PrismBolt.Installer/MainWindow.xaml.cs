using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PrismBolt.App.Icons;

namespace PrismBolt.Installer;

public partial class MainWindow : Window
{
    private readonly InstallerArguments _args;
    private readonly InstallerOptions _options;
    private readonly bool _isUninstall;
    private readonly bool _updating;

    private bool _busy;
    private InstallerResult? _result;

    public int ExitCode { get; private set; }

    public MainWindow(InstallerArguments args)
    {
        ArgumentNullException.ThrowIfNull(args);

        InitializeComponent();

        _args = args;
        _options = args.Options;
        _isUninstall = args.Mode == InstallerMode.Uninstall;
        var existingVersion = _isUninstall ? null : InstallerEngine.ReadInstalledVersion();
        _updating = !_isUninstall && (args.Update || !string.IsNullOrWhiteSpace(existingVersion));

        ConfigureForMode(existingVersion);
    }

    private void ConfigureForMode(string? existingVersion)
    {
        DesktopShortcutCheck.IsChecked = _options.CreateDesktopShortcut;
        StartMenuShortcutCheck.IsChecked = _options.CreateStartMenuShortcut;
        LaunchCheck.IsChecked = _options.LaunchApp;

        if (_isUninstall)
        {
            TitleBarTitle.Text = "Uninstall PrismBolt";
            TitleText.Text = "Uninstall PrismBolt";
            HeaderIcon.Text = LucideIcons.Trash2;
            SubtitleText.Text = "Remove PrismBolt's program files, shortcuts, and registry entries from this Windows account.";
            FolderLabel.Text = "Installed location";
            FolderHintText.Text = "Everything in this folder will be removed. Your PrismBolt data folder is left untouched.";
            FolderBox.Text = _options.InstallDir;
            FolderBox.IsEnabled = false;
            BrowseButton.Visibility = Visibility.Collapsed;
            UninstallNoticeCard.Visibility = Visibility.Visible;
            OptionsPanel.Visibility = Visibility.Collapsed;
            ExistingCard.Visibility = Visibility.Collapsed;
            PrimaryButton.Content = "Uninstall";
            return;
        }

        UninstallNoticeCard.Visibility = Visibility.Collapsed;
        FolderBox.Text = _options.InstallDir;

        var lockFolder = _updating && !_args.InstallDirSpecified;
        FolderBox.IsEnabled = !lockFolder;
        BrowseButton.Visibility = lockFolder ? Visibility.Collapsed : Visibility.Visible;

        if (_updating)
        {
            TitleBarTitle.Text = "Update PrismBolt";
            TitleText.Text = "Update PrismBolt";
            HeaderIcon.Text = LucideIcons.RotateCw;
            SubtitleText.Text = string.IsNullOrWhiteSpace(existingVersion)
                ? "Replace PrismBolt's program files in place. Your profiles, history, and settings are kept."
                : $"Version {existingVersion} is installed. Setup replaces the program files and keeps your data.";
            FolderHintText.Text = "Updating keeps the current install folder. Profiles, history, and settings stay in your PrismBolt data folder.";
            PrimaryButton.Content = "Update";
            LaunchCheck.IsChecked = _options.LaunchApp;
        }
        else
        {
            TitleBarTitle.Text = "Install PrismBolt";
            TitleText.Text = "Install PrismBolt";
            HeaderIcon.Text = LucideIcons.Download;
            SubtitleText.Text = "A fast, lightweight, private browser for Windows.";
            FolderHintText.Text = "Installs for your Windows account — no administrator rights needed. Profiles, history, and settings stay in your PrismBolt data folder.";
            PrimaryButton.Content = "Install";
        }

        if (!string.IsNullOrWhiteSpace(existingVersion))
        {
            ExistingCard.Visibility = Visibility.Visible;
            ExistingText.Text = $"Version {existingVersion} is already installed. Setup will update it in place.";
        }

        if (!InstallerEngine.IsPayloadAvailable(_options.PayloadPath))
        {
            PayloadWarningBorder.Visibility = Visibility.Visible;
            PayloadWarningText.Text =
                "No installer payload is embedded in this build. Build the installer with -p:PayloadZip=<zip>, or pass --payload <zip>.";
            PrimaryButton.IsEnabled = false;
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
            // The mouse may have been released between the press and this call.
        }
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose where to install PrismBolt",
            Multiselect = false,
        };

        var existing = FindExistingFolder(FolderBox.Text);
        if (existing is not null)
        {
            dialog.InitialDirectory = existing;
        }

        if (dialog.ShowDialog(this) == true)
        {
            FolderBox.Text = dialog.FolderName;
        }
    }

    private static string? FindExistingFolder(string? path)
    {
        var current = path?.Trim();
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (Directory.Exists(current))
            {
                return current;
            }

            try
            {
                current = Path.GetDirectoryName(current);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        return null;
    }

    private async void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var folder = FolderBox.Text?.Trim() ?? string.Empty;
        if (folder.Length == 0)
        {
            MessageBox.Show(
                this,
                _isUninstall ? "The install location is empty." : "Choose an install folder first.",
                "PrismBolt Setup",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _options.InstallDir = folder;

        if (_isUninstall)
        {
            ShowProgress("Uninstalling PrismBolt", "Removing program files, shortcuts, and registry entries.", LucideIcons.Trash2);
        }
        else
        {
            _options.CreateDesktopShortcut = DesktopShortcutCheck.IsChecked == true;
            _options.CreateStartMenuShortcut = StartMenuShortcutCheck.IsChecked == true;
            _options.LaunchApp = LaunchCheck.IsChecked == true;
            _options.Update = _updating;

            if (_updating)
            {
                ShowProgress("Updating PrismBolt", "Replacing program files. Your data stays untouched.", LucideIcons.RotateCw);
            }
            else
            {
                ShowProgress("Installing PrismBolt", "Setting up PrismBolt for your Windows account.", LucideIcons.Download);
            }
        }

        _busy = true;
        TitleCloseButton.IsEnabled = false;
        try
        {
            if (_isUninstall)
            {
                var result = await Task.Run(() => InstallerEngine.Uninstall(
                    _options,
                    status => Dispatcher.Invoke(() => ProgressStatusText.Text = status)));
                SetProgress(100);
                _result = result;
            }
            else
            {
                var result = await InstallerEngine.InstallAsync(
                    _options,
                    status => Dispatcher.Invoke(() => ProgressStatusText.Text = status),
                    percent => Dispatcher.Invoke(() => SetProgress(percent)));
                _result = result;
            }
        }
        catch (Exception ex)
        {
            _result = new InstallerResult(false, "Setup failed: " + ex.Message);
        }

        _busy = false;
        TitleCloseButton.IsEnabled = true;
        ShowResult(_result ?? new InstallerResult(false, "Setup did not complete."));
    }

    private void ShowProgress(string title, string subtitle, string icon)
    {
        ProgressTitleText.Text = title;
        ProgressSubtitleText.Text = subtitle;
        ProgressIcon.Text = icon;
        ProgressStatusText.Text = _isUninstall ? "Preparing uninstall…" : "Preparing files…";
        ProgressBar.Value = 0;
        ProgressPercentText.Text = _isUninstall ? string.Empty : "0%";
        ProgressFootnote.Text = _isUninstall
            ? "PrismBolt's program files are removed while your profiles, history, settings, and vault stay in your data folder."
            : "Keep this window open until setup finishes. PrismBolt installs only for your Windows account and never asks for administrator rights.";
        ShowPanel(ProgressPanel);
    }

    private void SetProgress(double percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        ProgressBar.Value = clamped;
        ProgressPercentText.Text = clamped >= 99.5 ? "100%" : $"{Math.Round(clamped):0}%";
    }

    private void ShowResult(InstallerResult result)
    {
        var success = result.Success;
        var successBrush = (Brush)FindResource("SuccessBrush");
        var dangerBrush = (Brush)FindResource("DangerBrush");
        var successSurface = (Brush)FindResource("SuccessSurfaceBrush");
        var dangerSurface = (Brush)FindResource("DangerSurfaceBrush");

        ResultIconBorder.Background = success ? successSurface : dangerSurface;
        ResultIcon.Foreground = success ? successBrush : dangerBrush;
        ResultIcon.Text = success ? LucideIcons.CircleCheck : LucideIcons.CircleAlert;
        ResultMessage.Text = result.Message;

        if (success)
        {
            ResultTitle.Text = _isUninstall
                ? "PrismBolt was uninstalled"
                : _updating ? "PrismBolt was updated" : "PrismBolt is installed";
            BackButton.Visibility = Visibility.Collapsed;
            FinishButton.Content = "Finish";

            if (!_isUninstall
                && !string.IsNullOrWhiteSpace(result.InstallDir)
                && Directory.Exists(result.InstallDir))
            {
                ResultFolderCard.Visibility = Visibility.Visible;
                ResultFolderText.Text = string.IsNullOrWhiteSpace(result.Version)
                    ? result.InstallDir
                    : $"{result.InstallDir}\nVersion {result.Version}";
                OpenFolderButton.Visibility = Visibility.Visible;
            }
            else
            {
                ResultFolderCard.Visibility = Visibility.Collapsed;
                OpenFolderButton.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            ResultTitle.Text = result.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase)
                ? "Setup was cancelled"
                : "Setup couldn't finish";
            ResultFolderCard.Visibility = Visibility.Collapsed;
            OpenFolderButton.Visibility = Visibility.Collapsed;
            BackButton.Visibility = Visibility.Visible;
            FinishButton.Content = "Close";
        }

        ShowPanel(ResultPanel);
    }

    private void ShowPanel(UIElement panel)
    {
        ConfigPanel.Visibility = ReferenceEquals(panel, ConfigPanel) ? Visibility.Visible : Visibility.Collapsed;
        ProgressPanel.Visibility = ReferenceEquals(panel, ProgressPanel) ? Visibility.Visible : Visibility.Collapsed;
        ResultPanel.Visibility = ReferenceEquals(panel, ResultPanel) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        _result = null;
        ShowPanel(ConfigPanel);
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        var folder = _result?.InstallDir;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private void OnFinishClick(object sender, RoutedEventArgs e)
    {
        ExitCode = _result?.Success == true ? 0 : 1;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        ExitCode = 0;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }
}

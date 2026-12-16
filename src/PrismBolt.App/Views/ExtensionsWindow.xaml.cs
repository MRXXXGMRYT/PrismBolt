using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Web.WebView2.Core;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;

namespace PrismBolt.App.Views;

public sealed partial class ChromeExtensionRow : ObservableObject
{
    public ChromeExtensionRow(CoreWebView2BrowserExtension extension)
    {
        Extension = extension;
        Name = string.IsNullOrWhiteSpace(extension.Name) ? extension.Id : extension.Name;
        Id = extension.Id;
        IsEnabled = extension.IsEnabled;
    }

    public CoreWebView2BrowserExtension Extension { get; }

    public string Name { get; }

    public string Id { get; }

    [ObservableProperty]
    private bool _isEnabled;
}

public partial class ExtensionsWindow : Window
{
    private readonly TabSession? _session;
    private readonly UserscriptService _userscripts;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;
    private readonly ObservableCollection<ChromeExtensionRow> _extensions = new();

    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private bool _sourceInitialized;
    private bool _busy;

    public ExtensionsWindow(
        MainViewModel main,
        TabSession? session,
        UserscriptService userscripts,
        ThemeService theme,
        SettingsService settings,
        FileLogger log)
    {
        InitializeComponent();

        _session = session;
        _userscripts = userscripts;
        _theme = theme;
        _settings = settings;
        _log = log;

        ExtensionsList.ItemsSource = _extensions;
        UserscriptsList.ItemsSource = _userscripts.Scripts;

        _userscripts.Changed += OnUserscriptsChanged;
        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
        Loaded += (_, _) => _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        await LoadExtensionsAsync();
        RefreshUserscripts();
    }

    private async Task LoadExtensionsAsync()
    {
        _extensions.Clear();
        var profile = _session is { IsPrivateTab: false } ? _session.BrowserProfile : null;
        if (profile is null)
        {
            ProfileNote.Text = "Chrome extensions are managed from a normal tab. Open one, then return here.";
            ProfileNote.Visibility = Visibility.Visible;
            AddExtensionButton.IsEnabled = false;
            ReloadExtensionsButton.IsEnabled = false;
            ExtensionsEmptyText.Visibility = Visibility.Visible;
            return;
        }

        ProfileNote.Visibility = Visibility.Collapsed;
        AddExtensionButton.IsEnabled = true;
        ReloadExtensionsButton.IsEnabled = true;

        try
        {
            var extensions = await profile.GetBrowserExtensionsAsync();
            foreach (var extension in extensions)
            {
                _extensions.Add(new ChromeExtensionRow(extension));
            }

            ExtensionsEmptyText.Visibility = _extensions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            _log.Warn($"Listing Chrome extensions failed: {ex.Message}");
            ShowStatus("Chrome extensions could not be listed. The WebView2 browser may not support extensions in this environment.");
            ExtensionsEmptyText.Visibility = Visibility.Visible;
        }
    }

    private void RefreshUserscripts()
    {
        UserscriptsList.ItemsSource = null;
        UserscriptsList.ItemsSource = _userscripts.Scripts;
        UserscriptsEmptyText.Visibility = _userscripts.Scripts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnUserscriptsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(new Action(RefreshUserscripts));

    private async void OnAddExtensionClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _session?.BrowserProfile is not { } profile)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose an unpacked Chrome extension folder",
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _busy = true;
        AddExtensionButton.IsEnabled = false;
        try
        {
            var extension = await profile.AddBrowserExtensionAsync(dialog.FolderName);
            ShowStatus($"Installed {extension.Name}. Reload pages to let it run.");
            await LoadExtensionsAsync();
        }
        catch (Exception ex)
        {
            _log.Warn($"Adding a Chrome extension failed: {ex.Message}");
            ShowStatus("That folder could not be installed. It must contain a valid manifest.json.");
        }
        finally
        {
            _busy = false;
            AddExtensionButton.IsEnabled = true;
        }
    }

    private async void OnToggleExtensionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || toggle.Tag is not ChromeExtensionRow row)
        {
            return;
        }

        var desired = toggle.IsChecked == true;
        try
        {
            await row.Extension.EnableAsync(desired);
            row.IsEnabled = row.Extension.IsEnabled;
            ShowStatus($"{row.Name} is {(row.IsEnabled ? "enabled" : "disabled")}.");
        }
        catch (Exception ex)
        {
            _log.Warn($"Changing extension state failed: {ex.Message}");
            row.IsEnabled = row.Extension.IsEnabled;
            ShowStatus("The extension state could not be changed.");
        }
    }

    private async void OnRemoveExtensionClick(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button button || button.Tag is not ChromeExtensionRow row)
        {
            return;
        }

        var result = SmallDialogWindow.Show(this, new SmallDialogOptions
        {
            Title = "Remove extension",
            Message = $"Remove {row.Name} from this profile?",
            ConfirmLabel = "Remove",
            IsDanger = true,
        });

        if (!result.Confirmed)
        {
            return;
        }

        _busy = true;
        try
        {
            await row.Extension.RemoveAsync();
            _extensions.Remove(row);
            ExtensionsEmptyText.Visibility = _extensions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowStatus($"{row.Name} was removed.");
        }
        catch (Exception ex)
        {
            _log.Warn($"Removing an extension failed: {ex.Message}");
            ShowStatus("The extension could not be removed.");
        }
        finally
        {
            _busy = false;
        }
    }

    private void OnReloadExtensionsClick(object sender, RoutedEventArgs e) => _ = LoadExtensionsAsync();

    private void OnImportUserscriptClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import userscript",
            Filter = "Userscripts (*.js)|*.js|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var imported = 0;
        foreach (var path in dialog.FileNames)
        {
            if (_userscripts.Import(path) is not null)
            {
                imported++;
            }
        }

        RefreshUserscripts();
        ShowStatus(imported == 0
            ? "No valid userscripts were imported. A ==UserScript== metadata block is required."
            : $"Imported {imported} userscript{(imported == 1 ? string.Empty : "s")}.");
    }

    private void OnDeleteUserscriptClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not PrismBolt.Core.Services.Userscript script)
        {
            return;
        }

        var result = SmallDialogWindow.Show(this, new SmallDialogOptions
        {
            Title = "Delete userscript",
            Message = $"Delete {script.Name}? The file is removed from the userscripts folder.",
            ConfirmLabel = "Delete",
            IsDanger = true,
        });

        if (result.Confirmed && !_userscripts.Delete(script))
        {
            ShowStatus("The userscript could not be deleted.");
        }
    }

    private void OnOpenUserscriptsFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_userscripts.UserscriptsDirectory);
            Process.Start(new ProcessStartInfo(_userscripts.UserscriptsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Warn($"Opening the userscripts folder failed: {ex.Message}");
            ShowStatus("The userscripts folder could not be opened.");
        }
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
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
        _userscripts.Changed -= OnUserscriptsChanged;
        SourceInitialized -= OnSourceInitialized;
        Closed -= OnClosed;
    }
}

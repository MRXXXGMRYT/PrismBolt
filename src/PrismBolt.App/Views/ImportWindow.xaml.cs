using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;

namespace PrismBolt.App.Views;

public partial class ImportWindow : Window
{
    private readonly MainViewModel _main;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private bool _sourceInitialized;
    private bool _busy;

    public ImportWindow(MainViewModel main, ThemeService theme, SettingsService settings)
    {
        InitializeComponent();

        _main = main;
        _theme = theme;
        _settings = settings;

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Import browser data",
            Filter = "Bookmarks or history (*.html;*.htm;*.json;*.db;*.sqlite;*.sqlite3)|*.html;*.htm;*.json;*.db;*.sqlite;*.sqlite3|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true)
        {
            PathBox.Text = dialog.FileName;
            ErrorText.Visibility = Visibility.Collapsed;
            SummaryText.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var path = PathBox.Text?.Trim() ?? string.Empty;
        if (path.Length == 0)
        {
            ShowError("Choose a file to import.");
            return;
        }

        if (!File.Exists(path))
        {
            ShowError("The selected file no longer exists.");
            return;
        }

        SetBusy(true);
        ErrorText.Visibility = Visibility.Collapsed;
        SummaryText.Visibility = Visibility.Collapsed;
        ImportButton.Content = "Importing…";

        try
        {
            var summary = await _main.ImportFromFileAsync(path);
            SummaryText.Text = summary.Description;
            SummaryText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            ShowError(string.IsNullOrWhiteSpace(ex.Message)
                ? "The selected file could not be imported."
                : ex.Message);
        }
        finally
        {
            ImportButton.Content = "Import";
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BrowseButton.IsEnabled = !busy;
        ImportButton.IsEnabled = !busy;
        CloseButton.IsEnabled = !busy;
        TitleCloseButton.IsEnabled = !busy;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (!_busy)
        {
            Close();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_busy)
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
        SourceInitialized -= OnSourceInitialized;
        Closed -= OnClosed;
    }
}

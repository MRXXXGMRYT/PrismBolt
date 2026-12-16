using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;

namespace PrismBolt.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly MainViewModel _main;

    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private bool _sourceInitialized;
    private bool _closing;

    public SettingsWindow(
        SettingsViewModel vm,
        ThemeService theme,
        SettingsService settings,
        MainViewModel main)
    {
        InitializeComponent();

        _vm = vm;
        _theme = theme;
        _settings = settings;
        _main = main;

        DataContext = _vm;

        _vm.Saved += OnSaved;
        _vm.Cancelled += OnCancelled;

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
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

    private void OnSaved(object? sender, EventArgs e) => CloseWith(true);

    private void OnCancelled(object? sender, EventArgs e) => CloseWith(false);

    private void CloseWith(bool saved)
    {
        if (_closing)
        {
            return;
        }

        _closing = true;

        try
        {
            DialogResult = saved;
        }
        catch (InvalidOperationException)
        {
            // Window was not opened with ShowDialog; still close it.
        }

        Close();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _vm.CancelCommand.Execute(null);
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

    private void OnCloseClick(object sender, RoutedEventArgs e) => _vm.CancelCommand.Execute(null);

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        var window = new ImportWindow(_main, _theme, _settings)
        {
            Owner = IsVisible ? this : null,
        };
        window.ShowDialog();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.Saved -= OnSaved;
        _vm.Cancelled -= OnCancelled;
    }
}

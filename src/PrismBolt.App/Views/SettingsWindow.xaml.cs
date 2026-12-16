using System.Windows;
using System.Windows.Input;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;

namespace PrismBolt.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;
    private readonly MainViewModel _main;

    private bool _closing;

    public SettingsWindow(
        SettingsViewModel vm,
        MainViewModel main)
    {
        InitializeComponent();

        _vm = vm;
        _main = main;

        DataContext = _vm;

        _vm.Saved += OnSaved;
        _vm.Cancelled += OnCancelled;
        _vm.PassphraseConsumed += OnPassphraseConsumed;

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
    }

    private void OnSyncPassphraseChanged(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.PasswordBox box)
        {
            _vm.SyncPassphrase = box.Password;
        }
    }

    private void OnPassphraseConsumed(object? sender, EventArgs e)
    {
        if (SyncPassphraseBox.Password.Length > 0)
        {
            SyncPassphraseBox.Clear();
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowSizing.ClampToWorkArea(this, margin: 24, owner: Owner);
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
        var window = new ImportWindow(_main)
        {
            Owner = IsVisible ? this : null,
        };
        window.ShowDialog();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.Saved -= OnSaved;
        _vm.Cancelled -= OnCancelled;
        _vm.PassphraseConsumed -= OnPassphraseConsumed;
        _vm.Detach();
    }
}

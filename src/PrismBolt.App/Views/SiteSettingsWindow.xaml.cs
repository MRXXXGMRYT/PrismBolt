using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;
using PrismBolt.Core.Models;

namespace PrismBolt.App.Views;

public partial class SiteSettingsWindow : Window
{
    private readonly MainViewModel _main;
    private readonly TabSession _session;
    private readonly SiteSettingsViewModel _vm;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;

    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private bool _sourceInitialized;
    private bool _busy;

    public SiteSettingsWindow(
        MainViewModel main,
        TabSession session,
        SiteSettings settings,
        ThemeService theme,
        SettingsService appSettings,
        FileLogger log)
    {
        InitializeComponent();

        _main = main;
        _session = session;
        _theme = theme;
        _settings = appSettings;
        _log = log;
        _vm = new SiteSettingsViewModel(settings, appSettings.Current.AdBlock.Enabled, session.IsPrivateTab);
        DataContext = _vm;

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            await _session.SaveSiteSettingsAsync(_vm.ToModel());
            Close();
        }
        catch (Exception ex)
        {
            _log.Warn($"Applying site settings failed: {ex.Message}");
            _vm.StatusMessage = "The site settings could not be applied.";
            _vm.IsStatusVisible = true;
        }
        finally
        {
            _busy = false;
        }
    }

    private async void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var result = SmallDialogWindow.Show(this, new SmallDialogOptions
        {
            Title = "Clear site settings",
            Message = $"Remove the zoom, darkening, CSS, hidden selectors, ad-block override, and translation choice for {_vm.HostLabel}?",
            ConfirmLabel = "Clear",
            IsDanger = true,
        });

        if (!result.Confirmed)
        {
            return;
        }

        _busy = true;
        try
        {
            await _session.ClearSiteSettingsAsync();
            Close();
        }
        catch (Exception ex)
        {
            _log.Warn($"Clearing site settings failed: {ex.Message}");
            _vm.StatusMessage = "The site settings could not be cleared.";
            _vm.IsStatusVisible = true;
        }
        finally
        {
            _busy = false;
        }
    }

    private async void OnHideElementClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        HideElementButton.IsEnabled = false;
        Hide();
        try
        {
            var selector = await _session.PickElementAsync();
            if (string.IsNullOrWhiteSpace(selector))
            {
                _vm.StatusMessage = "Nothing was selected.";
                _vm.IsStatusVisible = true;
                return;
            }

            var existing = _vm.HiddenSelectors
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (!existing.Contains(selector, StringComparer.Ordinal))
            {
                existing.Add(selector);
            }

            _vm.HiddenSelectors = string.Join(", ", existing);
            await _session.SaveSiteSettingsAsync(_vm.ToModel());
            _vm.StatusMessage = $"Hidden: {selector}";
            _vm.IsStatusVisible = true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Hiding an element failed: {ex.Message}");
            _vm.StatusMessage = "The element could not be hidden.";
            _vm.IsStatusVisible = true;
        }
        finally
        {
            _busy = false;
            HideElementButton.IsEnabled = true;
            Show();
            Activate();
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
        SourceInitialized -= OnSourceInitialized;
        Closed -= OnClosed;

        if (_main.ActiveTab is { IsHomeVisible: false } tab)
        {
            tab.Session?.Focus();
        }
    }
}

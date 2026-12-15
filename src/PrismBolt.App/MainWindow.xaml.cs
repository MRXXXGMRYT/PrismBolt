using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;
using PrismBolt.App.Views;

namespace PrismBolt.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly IServiceProvider _services;
    private readonly FileLogger _log;

    private SettingsWindow? _settingsWindow;
    private bool _sourceInitialized;
    private AppliedBackdrop _backdrop = AppliedBackdrop.None;

    public MainWindow(
        MainViewModel vm,
        ThemeService theme,
        SettingsService settings,
        IServiceProvider services,
        FileLogger log)
    {
        InitializeComponent();

        _vm = vm;
        _theme = theme;
        _settings = settings;
        _services = services;
        _log = log;

        DataContext = _vm;

        WindowControls.MinimizeRequested += OnMinimizeRequested;
        WindowControls.MaximizeRequested += OnMaximizeRequested;
        WindowControls.CloseRequested += OnCloseRequested;

        _vm.FocusAddressRequested += OnFocusAddressRequested;
        _vm.SettingsRequested += OnSettingsRequested;
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        _theme.ThemeChanged += OnThemeChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        Closed += OnClosed;

        _vm.Initialize();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _sourceInitialized = true;
        WindowSizing.ClampToWorkArea(this);
        ApplyBackdrop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateSidebarColumn();
        WindowControls.SetMaximized(WindowState == WindowState.Maximized);

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusAddressBar));
    }

    private void OnMinimizeRequested(object? sender, EventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRequested(object? sender, EventArgs e) => ToggleMaximize();

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnStateChanged(object? sender, EventArgs e) =>
        WindowControls.SetMaximized(WindowState == WindowState.Maximized);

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

        _log.Info($"Window backdrop applied: {_backdrop}");
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyBackdrop();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsSidebarVisible):
            case nameof(MainViewModel.SidebarWidth):
                UpdateSidebarColumn();
                break;
            case nameof(MainViewModel.ActiveTab):
                Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(ScrollActiveTopTabIntoView));
                break;
        }
    }

    private void UpdateSidebarColumn()
    {
        if (SidebarColumn is null)
        {
            return;
        }

        SidebarColumn.Width = _vm.IsSidebarVisible
            ? new GridLength(Math.Clamp(_vm.SidebarWidth, 220, 420))
            : new GridLength(0);
    }

    private void ScrollActiveTopTabIntoView()
    {
        if (!_vm.IsTopPlacement || _vm.ActiveTab is null)
        {
            return;
        }

        if (TopTabsControl.ItemContainerGenerator.ContainerFromItem(_vm.ActiveTab) is FrameworkElement container)
        {
            container.BringIntoView();
        }
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject original && FindAncestor<Button>(original) is not null)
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

    private void OnTopTabScrollMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (TopTabScroll.ScrollableWidth <= 0)
        {
            return;
        }

        TopTabScroll.ScrollToHorizontalOffset(TopTabScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm.NavigateAddress();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.ResetAddressText();
            AddressBox.SelectAll();
            e.Handled = true;
        }
    }

    private void OnAddressGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_vm.IsAddressBarFocused)
        {
            _vm.IsAddressBarFocused = true;
        }
    }

    private void OnAddressLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _vm.IsAddressBarFocused = false;
    }

    private void FocusAddressBar()
    {
        _vm.IsAddressBarFocused = true;
        AddressBox.Focus();
        Keyboard.Focus(AddressBox);
        AddressBox.SelectAll();
    }

    private void OnFocusAddressRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusAddressBar));

    private void OnSettingsRequested(object? sender, EventArgs e) => ShowSettingsWindow();

    private void ShowSettingsWindow()
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        var window = _services.GetRequiredService<SettingsWindow>();
        window.Owner = this;
        _settingsWindow = window;

        try
        {
            window.ShowDialog();
        }
        finally
        {
            _settingsWindow = null;
        }

        if (_vm.ActiveTab is { IsHomeVisible: false } tab)
        {
            tab.Session?.Focus();
        }
        else
        {
            FocusAddressBar();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_settingsWindow is { IsVisible: true })
        {
            return;
        }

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

        var isEditing = Keyboard.FocusedElement is TextBoxBase;
        string? action = null;

        if (ctrl && alt && !shift)
        {
            if (key == Key.S)
            {
                action = "toggle-placement";
            }
        }
        else if (ctrl && !alt)
        {
            if (key == Key.T)
            {
                action = shift ? "reopen-tab" : "new-tab";
            }
            else if (key == Key.W && !shift)
            {
                action = "close-tab";
            }
            else if (key == Key.L && !shift)
            {
                action = "focus-address";
            }
            else if (key == Key.R)
            {
                action = shift ? "hard-reload" : "reload";
            }
            else if (key == Key.F5)
            {
                action = shift ? "hard-reload" : "reload";
            }
            else if (key == Key.I && shift)
            {
                action = "devtools";
            }
            else if (key == Key.Z && !shift && !isEditing && _settings.Current.Behavior.ReopenClosedTabWithCtrlZ)
            {
                action = "reopen-tab";
            }
            else if (key == Key.Tab)
            {
                action = shift ? "prev-tab" : "next-tab";
            }
            else if (key == Key.OemComma && !shift)
            {
                action = "settings";
            }
            else if (!shift && key >= Key.D1 && key <= Key.D9)
            {
                action = "select-tab:" + ((int)key - (int)Key.D0);
            }
            else if (!shift && key >= Key.NumPad1 && key <= Key.NumPad9)
            {
                action = "select-tab:" + ((int)key - (int)Key.NumPad0);
            }
        }
        else if (alt && !ctrl && !shift)
        {
            if (key == Key.Left)
            {
                action = "back";
            }
            else if (key == Key.Right)
            {
                action = "forward";
            }
        }
        else if (!ctrl && !alt && !shift)
        {
            if (key == Key.F5)
            {
                action = "reload";
            }
            else if (key == Key.F12)
            {
                action = "devtools";
            }
        }
        else if (!ctrl && !alt && shift && key == Key.F5)
        {
            action = "hard-reload";
        }

        if (action is null)
        {
            return;
        }

        _vm.HandleAccelerator(action);
        e.Handled = true;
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

    private void OnClosed(object? sender, EventArgs e)
    {
        WindowControls.MinimizeRequested -= OnMinimizeRequested;
        WindowControls.MaximizeRequested -= OnMaximizeRequested;
        WindowControls.CloseRequested -= OnCloseRequested;

        _vm.FocusAddressRequested -= OnFocusAddressRequested;
        _vm.SettingsRequested -= OnSettingsRequested;
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _theme.ThemeChanged -= OnThemeChanged;

        _vm.Dispose();
    }
}

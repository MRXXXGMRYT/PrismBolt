using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PrismBolt.App.Controls;
using PrismBolt.App.Icons;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;
using PrismBolt.App.Views;
using PrismBolt.Core.Models;

namespace PrismBolt.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly IServiceProvider _services;
    private readonly FileLogger _log;
    private readonly List<CompactWindow> _compactWindows = new();

    private SettingsWindow? _settingsWindow;
    private SiteSettingsWindow? _siteSettingsWindow;
    private ExtensionsWindow? _extensionsWindow;
    private VaultWindow? _vaultWindow;
    private SaveLoginWindow? _saveLoginWindow;
    private PeekWindow? _peekWindow;
    private bool _sourceInitialized;
    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private string _lastProfileId = string.Empty;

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
        _lastProfileId = _vm.ActiveProfileId;

        DataContext = _vm;

        WindowControls.MinimizeRequested += OnMinimizeRequested;
        WindowControls.MaximizeRequested += OnMaximizeRequested;
        WindowControls.CloseRequested += OnCloseRequested;

        _vm.FocusAddressRequested += OnFocusAddressRequested;
        _vm.SettingsRequested += OnSettingsRequested;
        _vm.FindRequested += OnFindRequested;
        _vm.ProfileChanged += OnProfileChanged;
        _vm.CompactWindowRequested += OnCompactWindowRequested;
        _vm.SiteSettingsRequested += OnSiteSettingsRequested;
        _vm.ExtensionsRequested += OnExtensionsRequested;
        _vm.VaultRequested += OnVaultRequested;
        _vm.SaveLoginRequested += OnSaveLoginRequested;
        _vm.PeekRequested += OnPeekRequested;
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        _theme.ThemeChanged += OnThemeChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        SizeChanged += OnWindowSizeChanged;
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
        UpdateToolbarDensity();
        WindowControls.SetMaximized(WindowState == WindowState.Maximized);

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusAddressBar));
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => UpdateToolbarDensity();

    /// <summary>
    /// Keeps the address bar usable when the sidebar and side panel squeeze the toolbar.
    /// Secondary actions drop out first; every hidden action stays reachable from the
    /// More menu or the tab context menu.
    /// </summary>
    private void UpdateToolbarDensity()
    {
        if (ToolbarGrid is null)
        {
            return;
        }

        var sidebar = _vm.IsSidebarVisible ? Math.Clamp(_vm.SidebarWidth, 220, 420) : 0;
        var panel = _vm.IsSidePanelOpen ? 340 : 0;
        var toolbarWidth = ActualWidth - sidebar - panel - 20;

        var compact = toolbarWidth < 780;
        var ultraCompact = toolbarWidth < 600;

        SetToolbarVisibility(ToolbarSpaceChip, !compact);
        SetToolbarVisibility(BookmarkButton, !compact);
        SetToolbarVisibility(KeepAwakeButton, !compact);
        SetToolbarVisibility(SplitButton, !compact);
        SetToolbarVisibility(FindButton, !ultraCompact);
        SetToolbarVisibility(PanelsButton, !ultraCompact);
    }

    private static void SetToolbarVisibility(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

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
            case nameof(MainViewModel.TabLayout):
                UpdateSidebarColumn();
                UpdateToolbarDensity();
                break;
            case nameof(MainViewModel.IsSidePanelOpen):
            case nameof(MainViewModel.ActiveSidePanel):
                UpdateToolbarDensity();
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

    // ----- Address bar -----

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (_vm.IsAddressSuggestionsOpen && _vm.SelectedAddressSuggestionIndex >= 0)
            {
                _vm.AcceptSelectedAddressSuggestion();
            }
            else
            {
                _vm.NavigateAddress();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Down && _vm.IsAddressSuggestionsOpen)
        {
            _vm.MoveAddressSuggestionSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && _vm.IsAddressSuggestionsOpen)
        {
            _vm.MoveAddressSuggestionSelection(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_vm.IsAddressSuggestionsOpen)
            {
                _vm.HideAddressSuggestions();
                AddressBox.SelectAll();
            }
            else
            {
                _vm.ResetAddressText();
                AddressBox.SelectAll();
            }

            e.Handled = true;
        }
    }

    private void OnAddressSuggestionClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is AddressSuggestion suggestion)
        {
            _vm.AcceptAddressSuggestion(suggestion);
            e.Handled = true;
        }
    }

    private void OnAddressSuggestionsPopupOpened(object? sender, EventArgs e)
    {
        if (AddressSuggestionsPopup.Child is FrameworkElement child)
        {
            child.Width = Math.Max(340, AddressShell.ActualWidth);
        }
    }

    private void OnStatusPopupOpened(object? sender, EventArgs e)
    {
        if (StatusPopup.Child is not FrameworkElement child)
        {
            return;
        }

        child.Measure(new Size(560, double.PositiveInfinity));
        var size = child.DesiredSize;
        StatusPopup.HorizontalOffset = Math.Max(12, (RootGrid.ActualWidth - size.Width) / 2);
        StatusPopup.VerticalOffset = -(size.Height + 24);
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
        // Mouse clicks inside the suggestions Popup must not clear the list before the
        // click is delivered. Re-check focus and hover after the current input event.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (AddressSuggestionsPopup.IsOpen
                && (AddressSuggestionsPopup.IsKeyboardFocusWithin || AddressSuggestionsPopup.IsMouseOver))
            {
                return;
            }

            _vm.IsAddressBarFocused = false;
        }));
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

    // ----- Find bar -----

    private void OnFindRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            FindBox.Focus();
            Keyboard.Focus(FindBox);
            FindBox.SelectAll();
        }));

    private void OnFindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                _vm.FindPrev();
            }
            else
            {
                _vm.FindNext();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.F3)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                _vm.FindPrev();
            }
            else
            {
                _vm.FindNext();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CloseFind();
            if (_vm.ActiveTab is { IsHomeVisible: false } tab)
            {
                tab.Session?.Focus();
            }

            e.Handled = true;
        }
    }

    // ----- Settings -----

    private void OnSettingsRequested(object? sender, EventArgs e) =>
        // Menu/automation callbacks must finish before a modal loop starts; otherwise the
        // popup that owns the command can be torn down while it is still dispatching.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ShowSettingsWindow));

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

    // ----- M3 page tools / vault / peeks -----

    private void OnSiteSettingsRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _ = ShowSiteSettingsAsync()));

    private async Task ShowSiteSettingsAsync()
    {
        if (_siteSettingsWindow is { IsVisible: true })
        {
            _siteSettingsWindow.Activate();
            return;
        }

        var tab = _vm.ActiveTab;
        if (tab?.Session is null || !tab.CanUsePageTools)
        {
            _vm.ShowStatus("Site settings are available on a web page.", LucideIcons.SlidersHorizontal);
            return;
        }

        try
        {
            var settings = await tab.Session.LoadSiteSettingsAsync().ConfigureAwait(true);
            if (settings is null)
            {
                _vm.ShowStatus("Site settings aren't available on this page.", LucideIcons.SlidersHorizontal);
                return;
            }

            var window = new SiteSettingsWindow(_vm, tab.Session, settings, _theme, _settings, _log)
            {
                Owner = this,
            };
            _siteSettingsWindow = window;
            try
            {
                window.ShowDialog();
            }
            finally
            {
                _siteSettingsWindow = null;
            }
        }
        catch (Exception ex)
        {
            _log.Exception("Opening site settings failed", ex);
            _vm.ShowStatus("Site settings could not be opened.", LucideIcons.CircleAlert);
        }
    }

    private void OnExtensionsRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ShowExtensionsWindow));

    private void ShowExtensionsWindow()
    {
        if (_extensionsWindow is { IsVisible: true })
        {
            _extensionsWindow.Activate();
            return;
        }

        try
        {
            var window = new ExtensionsWindow(
                _vm,
                _vm.ActiveTab?.Session,
                _services.GetRequiredService<UserscriptService>(),
                _theme,
                _settings,
                _log)
            {
                Owner = this,
            };

            _extensionsWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_extensionsWindow, window))
                {
                    _extensionsWindow = null;
                }
            };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            _log.Exception("Opening extensions failed", ex);
            _vm.ShowStatus("Extensions could not be opened.", LucideIcons.Layers);
        }
    }

    private void OnVaultRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ShowVaultWindow));

    private void ShowVaultWindow()
    {
        if (_vaultWindow is { IsVisible: true })
        {
            _vaultWindow.Activate();
            return;
        }

        try
        {
            var window = new VaultWindow(
                _vm,
                _services.GetRequiredService<VaultService>(),
                _theme,
                _settings,
                _log)
            {
                Owner = this,
            };

            _vaultWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_vaultWindow, window))
                {
                    _vaultWindow = null;
                }
            };
            window.Show();
        }
        catch (Exception ex)
        {
            _log.Exception("Opening passwords failed", ex);
            _vm.ShowStatus("Passwords could not be opened.", LucideIcons.Lock);
        }
    }

    private void OnSaveLoginRequested(object? sender, LoginPromptRequest request) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _ = ShowSaveLoginAsync(request)));

    private async Task ShowSaveLoginAsync(LoginPromptRequest request)
    {
        if (_saveLoginWindow is { IsVisible: true } || !_settings.Current.Vault.SaveLoginPrompts)
        {
            return;
        }

        try
        {
            var window = new SaveLoginWindow(request, _theme, _settings)
            {
                Owner = IsVisible ? this : null,
            };

            _saveLoginWindow = window;
            var confirmed = false;
            try
            {
                confirmed = window.ShowDialog() == true && window.Confirmed;
            }
            finally
            {
                _saveLoginWindow = null;
            }

            if (confirmed)
            {
                await _vm
                    .SaveLoginAsync(new LoginPromptRequest(request.Origin, request.Url, window.Username, window.Password))
                    .ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _log.Exception("Showing the save-password prompt failed", ex);
        }
    }

    private void OnPeekRequested(object? sender, string url) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => ShowPeekWindow(url)));

    private void ShowPeekWindow(string url)
    {
        try
        {
            if (_peekWindow is { IsVisible: true })
            {
                _peekWindow.Close();
            }

            var window = new PeekWindow(
                _vm,
                url,
                _services.GetRequiredService<WebViewEnvironmentService>(),
                _services.GetRequiredService<ProfileService>(),
                _theme,
                _settings,
                _log)
            {
                Owner = IsVisible ? this : null,
            };

            _peekWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_peekWindow, window))
                {
                    _peekWindow = null;
                }
            };
            window.Show();
        }
        catch (Exception ex)
        {
            _log.Exception("Showing a link preview failed", ex);
            _vm.ShowStatus("The link could not be previewed.", LucideIcons.Eye);
        }
    }

    // ----- Compact windows / profiles -----

    private void OnCompactWindowRequested(object? sender, string url)
    {
        try
        {
            var window = _services.GetRequiredService<CompactWindow>();
            window.Owner = IsVisible ? this : null;
            window.Closed += (_, _) => _compactWindows.Remove(window);
            _compactWindows.Add(window);
            window.OpenUrl(url);
            window.Show();
        }
        catch (Exception ex)
        {
            _log.Exception("Opening compact window failed", ex);
        }
    }

    private void OnProfileChanged(object? sender, EventArgs e)
    {
        var profileId = _vm.ActiveProfileId;
        if (string.Equals(profileId, _lastProfileId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastProfileId = profileId;
        CloseCompactWindows();
    }

    private void CloseCompactWindows()
    {
        foreach (var window in _compactWindows.ToList())
        {
            try
            {
                window.Close();
            }
            catch (Exception ex)
            {
                _log.Warn($"Closing compact window failed: {ex.Message}");
            }
        }

        _compactWindows.Clear();
    }

    // ----- Menus -----

    private void OnSpaceMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = UiMenu.Create();
        foreach (var space in _vm.Spaces)
        {
            var id = space.Id;
            var isActive = string.Equals(id, _vm.ActiveSpaceId, StringComparison.OrdinalIgnoreCase);
            menu.Items.Add(UiMenu.Item(
                space.Name,
                LucideIcons.Layers,
                () => _ = _vm.SwitchSpaceAsync(id),
                isChecked: isActive));
        }

        if (_vm.Spaces.Count == 0)
        {
            menu.Items.Add(UiMenu.Item("No spaces yet", LucideIcons.Layers, enabled: false));
        }

        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item("New space…", LucideIcons.Plus, () => _ = CreateSpaceAsync()));

        var active = _vm.ActiveSpace;
        if (active is not null)
        {
            var index = _vm.Spaces.IndexOf(active);
            menu.Items.Add(UiMenu.Separator());
            menu.Items.Add(UiMenu.Item("Rename space…", LucideIcons.SquarePen, () => _ = RenameSpaceAsync(active)));
            menu.Items.Add(UiMenu.Item(
                "Move space up",
                LucideIcons.MoveUp,
                () => _ = _vm.MoveSpaceAsync(active, -1),
                enabled: index > 0));
            menu.Items.Add(UiMenu.Item(
                "Move space down",
                LucideIcons.MoveDown,
                () => _ = _vm.MoveSpaceAsync(active, 1),
                enabled: index >= 0 && index < _vm.Spaces.Count - 1));
            menu.Items.Add(UiMenu.Item(
                "Delete space…",
                LucideIcons.Trash2,
                () => _ = DeleteSpaceAsync(active),
                enabled: !string.Equals(active.Id, "default", StringComparison.OrdinalIgnoreCase)));
        }

        ShowMenu(menu, sender);
    }

    private void OnProfileMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = UiMenu.Create();
        foreach (var profile in _vm.Profiles)
        {
            var id = profile.Id;
            var isActive = string.Equals(id, _vm.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
            menu.Items.Add(UiMenu.Item(
                profile.Name,
                LucideIcons.UserRound,
                () => _ = _vm.SwitchProfileAsync(id),
                isChecked: isActive));
        }

        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item("New profile…", LucideIcons.UserPlus, () => _ = CreateProfileAsync()));
        menu.Items.Add(UiMenu.Item("Rename profile…", LucideIcons.SquarePen, () => _ = RenameCurrentProfileAsync()));
        menu.Items.Add(UiMenu.Item(
            "Delete profile…",
            LucideIcons.Trash2,
            () => _ = DeleteCurrentProfileAsync(),
            enabled: _vm.CanDeleteProfile));

        ShowMenu(menu, sender);
    }

    private void OnSplitMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = UiMenu.Create();
        if (_vm.IsSplitActive)
        {
            menu.Items.Add(UiMenu.Item("Swap panes", LucideIcons.ArrowLeftRight, () => _vm.SwapSplitPanesInternal()));
            menu.Items.Add(UiMenu.Item("Exit split view", LucideIcons.Columns2, () => _vm.ExitSplit()));
            menu.Items.Add(UiMenu.Separator());
        }

        var candidates = _vm.GetSplitCandidates();
        if (candidates.Count == 0)
        {
            menu.Items.Add(UiMenu.Item("No other tabs to show", LucideIcons.AppWindow, enabled: false));
        }
        else
        {
            foreach (var tab in candidates)
            {
                if (_vm.SplitTab == tab)
                {
                    continue;
                }

                var candidate = tab;
                menu.Items.Add(UiMenu.Item(
                    candidate.DisplayTitle,
                    LucideIcons.AppWindow,
                    () => _vm.SetSplitTab(candidate)));
            }
        }

        ShowMenu(menu, sender);
    }

    private void OnPanelsMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = UiMenu.Create();
        menu.Items.Add(UiMenu.Item(
            "Bookmarks",
            LucideIcons.Bookmark,
            () => _vm.ToggleSidePanel(SidePanelKind.Bookmarks),
            isChecked: _vm.ActiveSidePanel == SidePanelKind.Bookmarks));
        menu.Items.Add(UiMenu.Item(
            "Pinned",
            LucideIcons.Pin,
            () => _vm.ToggleSidePanel(SidePanelKind.Pinned),
            isChecked: _vm.ActiveSidePanel == SidePanelKind.Pinned));
        menu.Items.Add(UiMenu.Item(
            "History",
            LucideIcons.History,
            () => _vm.ToggleSidePanel(SidePanelKind.History),
            isChecked: _vm.ActiveSidePanel == SidePanelKind.History));
        menu.Items.Add(UiMenu.Item(
            "Downloads",
            LucideIcons.Download,
            () => _vm.ToggleSidePanel(SidePanelKind.Downloads),
            isChecked: _vm.ActiveSidePanel == SidePanelKind.Downloads));
        menu.Items.Add(UiMenu.Item(
            "What's playing",
            LucideIcons.AudioLines,
            () => _vm.ToggleSidePanel(SidePanelKind.Playing),
            isChecked: _vm.ActiveSidePanel == SidePanelKind.Playing));

        ShowMenu(menu, sender);
    }

    private void OnMoreMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = UiMenu.Create();
        menu.Items.Add(UiMenu.Item("New tab", LucideIcons.Plus, _vm.CreateNewTab, gesture: "Ctrl+T"));
        menu.Items.Add(UiMenu.Item("New private tab", LucideIcons.VenetianMask, _vm.CreateNewPrivateTab, gesture: "Ctrl+Shift+N"));
        menu.Items.Add(UiMenu.Item("Reopen closed tab", LucideIcons.RotateCcw, () => _vm.ReopenClosedTabCommand.Execute(null), gesture: "Ctrl+Shift+T"));
        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item(
            _vm.IsActiveBookmarked ? "Remove bookmark" : "Bookmark this page",
            LucideIcons.Star,
            () => _vm.ToggleBookmarkCommand.Execute(null),
            gesture: "Ctrl+D",
            enabled: _vm.CanBookmark));
        menu.Items.Add(UiMenu.Item(
            _vm.IsActiveKeepAwake ? "Stop keeping awake" : "Keep this tab awake",
            LucideIcons.Zap,
            () => _vm.ToggleKeepAwakeCommand.Execute(null),
            enabled: _vm.CanKeepAwake));
        menu.Items.Add(UiMenu.Item(
            "Find on page",
            LucideIcons.Search,
            () => _vm.OpenFindCommand.Execute(null),
            gesture: "Ctrl+F",
            enabled: !_vm.IsActiveTabOnHome));

        var splitItems = new List<object>();
        if (_vm.IsSplitActive)
        {
            splitItems.Add(UiMenu.Item("Swap panes", LucideIcons.ArrowLeftRight, () => _vm.SwapSplitPanesInternal()));
            splitItems.Add(UiMenu.Item("Exit split view", LucideIcons.Columns2, () => _vm.ExitSplit()));
            splitItems.Add(UiMenu.Separator());
        }

        foreach (var candidate in _vm.GetSplitCandidates())
        {
            if (ReferenceEquals(candidate, _vm.SplitTab))
            {
                continue;
            }

            var tab = candidate;
            splitItems.Add(UiMenu.Item(
                tab.DisplayTitle,
                LucideIcons.AppWindow,
                () => _vm.SetSplitTab(tab)));
        }

        if (splitItems.Count == 0)
        {
            splitItems.Add(UiMenu.Item("No other tabs to show", LucideIcons.AppWindow, enabled: false));
        }

        menu.Items.Add(UiMenu.Submenu("Split view", LucideIcons.Columns2, splitItems));
        menu.Items.Add(UiMenu.Separator());

        var panelItems = new List<object>
        {
            UiMenu.Item("Bookmarks", LucideIcons.Bookmark, () => _vm.ToggleSidePanel(SidePanelKind.Bookmarks), isChecked: _vm.ActiveSidePanel == SidePanelKind.Bookmarks),
            UiMenu.Item("Pinned", LucideIcons.Pin, () => _vm.ToggleSidePanel(SidePanelKind.Pinned), isChecked: _vm.ActiveSidePanel == SidePanelKind.Pinned),
            UiMenu.Item("History", LucideIcons.History, () => _vm.ToggleSidePanel(SidePanelKind.History), isChecked: _vm.ActiveSidePanel == SidePanelKind.History),
            UiMenu.Item("Downloads", LucideIcons.Download, () => _vm.ToggleSidePanel(SidePanelKind.Downloads), isChecked: _vm.ActiveSidePanel == SidePanelKind.Downloads),
            UiMenu.Item("What's playing", LucideIcons.AudioLines, () => _vm.ToggleSidePanel(SidePanelKind.Playing), isChecked: _vm.ActiveSidePanel == SidePanelKind.Playing),
        };
        menu.Items.Add(UiMenu.Submenu("Panels", LucideIcons.PanelRight, panelItems));

        var spaceItems = new List<object>();
        foreach (var space in _vm.Spaces)
        {
            var id = space.Id;
            spaceItems.Add(UiMenu.Item(
                space.Name,
                LucideIcons.Layers,
                () => _ = _vm.SwitchSpaceAsync(id),
                isChecked: string.Equals(id, _vm.ActiveSpaceId, StringComparison.OrdinalIgnoreCase)));
        }

        spaceItems.Add(UiMenu.Separator());
        spaceItems.Add(UiMenu.Item("New space…", LucideIcons.Plus, () => _ = CreateSpaceAsync()));
        menu.Items.Add(UiMenu.Submenu("Spaces", LucideIcons.Layers, spaceItems));

        var profileItems = new List<object>();
        foreach (var profile in _vm.Profiles)
        {
            var id = profile.Id;
            profileItems.Add(UiMenu.Item(
                profile.Name,
                LucideIcons.UserRound,
                () => _ = _vm.SwitchProfileAsync(id),
                isChecked: string.Equals(id, _vm.ActiveProfileId, StringComparison.OrdinalIgnoreCase)));
        }

        profileItems.Add(UiMenu.Separator());
        profileItems.Add(UiMenu.Item("New profile…", LucideIcons.UserPlus, () => _ = CreateProfileAsync()));
        profileItems.Add(UiMenu.Item("Rename profile…", LucideIcons.SquarePen, () => _ = RenameCurrentProfileAsync()));
        profileItems.Add(UiMenu.Item("Delete profile…", LucideIcons.Trash2, () => _ = DeleteCurrentProfileAsync(), enabled: _vm.CanDeleteProfile));
        menu.Items.Add(UiMenu.Submenu("Profile", LucideIcons.UserRound, profileItems));

        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item(_vm.TabPlacementLabel, LucideIcons.Layout, () => _vm.ToggleTabPlacementCommand.Execute(null), gesture: "Ctrl+Alt+S"));
        menu.Items.Add(UiMenu.Item(
            _vm.IsSidebarCollapsed ? "Expand sidebar" : "Collapse sidebar",
            _vm.IsSidebarCollapsed ? LucideIcons.PanelLeftOpen : LucideIcons.PanelLeftClose,
            () => _vm.ToggleSidebarCommand.Execute(null),
            enabled: _vm.IsSidePlacement));
        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item(
            _vm.IsReaderModeOn ? "Close reading mode" : "Reading mode",
            LucideIcons.BookOpen,
            () => _vm.ToggleReaderModeCommand.Execute(null),
            isChecked: _vm.IsReaderModeOn,
            enabled: _vm.CanUsePageTools));
        menu.Items.Add(UiMenu.Submenu(
            "Capture page",
            LucideIcons.Image,
            [
                UiMenu.Item("Visible area", LucideIcons.Image, () => _vm.CaptureViewportCommand.Execute(null), enabled: _vm.CanUsePageTools),
                UiMenu.Item("Full page", LucideIcons.Maximize, () => _vm.CaptureFullPageCommand.Execute(null), enabled: _vm.CanUsePageTools),
            ]));
        menu.Items.Add(UiMenu.Item(
            _vm.IsPageTranslated ? "Show original" : "Translate with Google",
            LucideIcons.Globe,
            () =>
            {
                if (_vm.IsPageTranslated)
                {
                    _vm.ShowOriginalPageCommand.Execute(null);
                }
                else
                {
                    _vm.TranslatePageCommand.Execute(null);
                }
            },
            isChecked: _vm.IsPageTranslated,
            enabled: _vm.CanUsePageTools && (_vm.TranslateEnabled || _vm.IsPageTranslated)));
        menu.Items.Add(UiMenu.Item(
            "Hide anything",
            LucideIcons.EyeOff,
            () => _vm.HideAnythingCommand.Execute(null),
            enabled: _vm.CanUsePageTools));
        menu.Items.Add(UiMenu.Item(
            "Site settings",
            LucideIcons.SlidersHorizontal,
            () => _vm.OpenSiteSettingsCommand.Execute(null),
            enabled: _vm.CanUsePageTools));
        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item("Extensions", LucideIcons.Layers, () => _vm.OpenExtensionsCommand.Execute(null)));
        menu.Items.Add(UiMenu.Item("Passwords", LucideIcons.Lock, () => _vm.OpenVaultCommand.Execute(null)));
        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item("Settings", LucideIcons.Settings, () => _vm.OpenSettingsCommand.Execute(null), gesture: "Ctrl+,"));

        ShowMenu(menu, sender);
    }

    private static void ShowMenu(ContextMenu menu, object sender)
    {
        menu.PlacementTarget = sender as UIElement;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    // ----- Tab context menus -----

    private void OnTabContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement element || element.ContextMenu is not { } menu
            || element.DataContext is not TabViewModel tab)
        {
            return;
        }

        menu.Items.Clear();
        menu.Items.Add(UiMenu.Item("New tab", LucideIcons.Plus, () => _vm.CreateNewTab()));
        menu.Items.Add(UiMenu.Item("New private tab", LucideIcons.VenetianMask, () => _vm.CreateNewPrivateTab()));
        menu.Items.Add(UiMenu.Separator());

        menu.Items.Add(UiMenu.Item(
            tab.IsPinned ? "Unpin tab" : "Pin tab",
            tab.IsPinned ? LucideIcons.PinOff : LucideIcons.Pin,
            () => _vm.TogglePinTab(tab)));
        menu.Items.Add(UiMenu.Item(
            tab.IsKeepAwake ? "Stop keeping awake" : "Keep tab awake",
            LucideIcons.Zap,
            () => _ = _vm.ToggleKeepAwakeForTabAsync(tab),
            enabled: !tab.IsHomeVisible));
        menu.Items.Add(UiMenu.Item(
            "Bookmark page",
            LucideIcons.Star,
            () => _ = _vm.AddBookmarkAsync(null, tab.Title, tab.Url),
            enabled: tab.CanBookmark && !tab.IsBookmarked));

        if (tab.GroupId is long)
        {
            menu.Items.Add(UiMenu.Item("Remove from group", LucideIcons.MinusCircle, () => _vm.RemoveTabFromGroup(tab)));
        }
        else
        {
            var groupItems = new List<object>();
            foreach (var group in _vm.CurrentGroups)
            {
                var current = group;
                groupItems.Add(UiMenu.Item(group.Name, LucideIcons.FolderClosed, () => _ = _vm.AddTabToGroupAsync(tab, current)));
            }

            groupItems.Add(UiMenu.Item("New group…", LucideIcons.FolderPlus, () => _ = CreateGroupAsync(tab)));
            menu.Items.Add(UiMenu.Submenu("Add to group", LucideIcons.FolderTree, groupItems));
        }

        var moveItems = new List<object>();
        foreach (var space in _vm.Spaces)
        {
            if (string.Equals(space.Id, tab.SpaceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var id = space.Id;
            moveItems.Add(UiMenu.Item(space.Name, LucideIcons.Layers, () => _vm.MoveTabToSpace(tab, id)));
        }

        menu.Items.Add(UiMenu.Submenu(
            "Move to space",
            LucideIcons.FolderInput,
            moveItems,
            enabled: moveItems.Count > 0));

        menu.Items.Add(UiMenu.Separator());
        if (_vm.SplitTab == tab)
        {
            menu.Items.Add(UiMenu.Item("Exit split view", LucideIcons.Columns2, () => _vm.ExitSplit()));
        }
        else if (!tab.IsHomeVisible && !ReferenceEquals(tab, _vm.ActiveTab))
        {
            menu.Items.Add(UiMenu.Item("Open in split view", LucideIcons.Columns2, () => _vm.SetSplitTab(tab)));
        }

        menu.Items.Add(UiMenu.Item(
            "Copy link",
            LucideIcons.Link,
            () => CopyLink(tab.Url),
            enabled: !string.IsNullOrWhiteSpace(tab.Url)));
        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item("Close tab", LucideIcons.Close, () => _vm.CloseTab(tab), gesture: "Ctrl+W"));
    }

    private void OnGroupContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement element || element.ContextMenu is not { } menu
            || element.DataContext is not TabGroupViewModel group)
        {
            return;
        }

        menu.Items.Clear();
        menu.Items.Add(UiMenu.Item(
            group.Collapsed ? "Expand group" : "Collapse group",
            group.Collapsed ? LucideIcons.ChevronDown : LucideIcons.ChevronUp,
            () => _ = _vm.ToggleGroupAsync(group)));
        menu.Items.Add(UiMenu.Item("Rename group…", LucideIcons.SquarePen, () => _ = RenameGroupAsync(group)));
        menu.Items.Add(UiMenu.Item("New group…", LucideIcons.FolderPlus, () => _ = CreateGroupAsync(null)));
        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item("Delete group…", LucideIcons.Trash2, () => _ = DeleteGroupAsync(group)));
    }

    private void CopyLink(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Clipboard.SetText(url);
        }
        catch (Exception ex)
        {
            _log.Warn($"Copying link failed: {ex.Message}");
        }
    }

    // ----- Space / profile / group dialogs -----

    private async Task CreateSpaceAsync()
    {
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "New space",
            Message = "Spaces keep their own tabs, pinned items, and tab groups.",
            PrimaryLabel = "Name",
            PrimaryInitial = "Space",
            ConfirmLabel = "Create space",
            ShowColorSwatches = true,
            Color = _vm.ActiveSpaceColor,
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.CreateSpaceAsync(result.Primary, result.Color);
        }
        catch (Exception ex)
        {
            _log.Exception("Creating space failed", ex);
        }
    }

    private async Task RenameSpaceAsync(SpaceInfo space)
    {
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Rename space",
            PrimaryLabel = "Name",
            PrimaryInitial = space.Name,
            ConfirmLabel = "Rename",
            ShowColorSwatches = true,
            Color = space.Color,
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.RenameSpaceAsync(space, result.Primary, result.Color);
        }
        catch (Exception ex)
        {
            _log.Exception("Renaming space failed", ex);
        }
    }

    private async Task DeleteSpaceAsync(SpaceInfo space)
    {
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Delete space",
            Message = $"Tabs, pinned items, and groups in \"{space.Name}\" will be closed. This cannot be undone.",
            ConfirmLabel = "Delete space",
            CancelLabel = "Keep space",
            IsDanger = true,
            ShowColorSwatches = false,
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.DeleteSpaceAsync(space);
        }
        catch (Exception ex)
        {
            _log.Exception("Deleting space failed", ex);
        }
    }

    private async Task CreateProfileAsync()
    {
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "New profile",
            Message = "Each profile keeps its own tabs, history, bookmarks, and settings.",
            PrimaryLabel = "Name",
            PrimaryInitial = "Profile",
            ConfirmLabel = "Create profile",
            ShowColorSwatches = true,
            Color = "#FFB49CFF",
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.CreateProfileAsync(result.Primary, result.Color);
        }
        catch (Exception ex)
        {
            _log.Exception("Creating profile failed", ex);
        }
    }

    private async Task RenameCurrentProfileAsync()
    {
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Rename profile",
            PrimaryLabel = "Name",
            PrimaryInitial = _vm.ActiveProfileName,
            ConfirmLabel = "Rename",
            ShowColorSwatches = true,
            Color = _vm.ActiveProfileColor,
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.RenameCurrentProfileAsync(result.Primary, result.Color);
        }
        catch (Exception ex)
        {
            _log.Exception("Renaming profile failed", ex);
        }
    }

    private async Task DeleteCurrentProfileAsync()
    {
        if (!_vm.CanDeleteProfile)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Delete profile",
            Message = $"Delete \"{_vm.ActiveProfileName}\" and all of its data? This cannot be undone.",
            ConfirmLabel = "Delete profile",
            CancelLabel = "Keep profile",
            IsDanger = true,
            ShowColorSwatches = false,
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.DeleteCurrentProfileAsync();
        }
        catch (Exception ex)
        {
            _log.Exception("Deleting profile failed", ex);
        }
    }

    private async Task CreateGroupAsync(TabViewModel? tab)
    {
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "New tab group",
            PrimaryLabel = "Name",
            PrimaryInitial = "Group",
            ConfirmLabel = "Create group",
            ShowColorSwatches = true,
            Color = "#FF9BD7FF",
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.CreateGroupAsync(tab, result.Primary, result.Color);
        }
        catch (Exception ex)
        {
            _log.Exception("Creating tab group failed", ex);
        }
    }

    private async Task RenameGroupAsync(TabGroupViewModel group)
    {
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Rename group",
            PrimaryLabel = "Name",
            PrimaryInitial = group.Name,
            ConfirmLabel = "Rename",
            ShowColorSwatches = false,
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.RenameGroupAsync(group, result.Primary);
        }
        catch (Exception ex)
        {
            _log.Exception("Renaming tab group failed", ex);
        }
    }

    private async Task DeleteGroupAsync(TabGroupViewModel group)
    {
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Delete group",
            Message = $"Delete \"{group.Name}\"? Its tabs stay open and leave the group.",
            ConfirmLabel = "Delete group",
            IsDanger = true,
            ShowColorSwatches = false,
        });

        if (result is not { Confirmed: true })
        {
            return;
        }

        try
        {
            await _vm.DeleteGroupAsync(group);
        }
        catch (Exception ex)
        {
            _log.Exception("Deleting tab group failed", ex);
        }
    }

    /// <summary>
    /// Shows a modal small dialog after the current menu/automation callback has returned.
    /// Deferring avoids tearing down the owning popup while it is still dispatching the click.
    /// </summary>
    private async Task<SmallDialogResult?> ShowSmallDialogAsync(SmallDialogOptions options)
    {
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Input);
            return SmallDialogWindow.Show(IsVisible ? this : null, options);
        }
        catch (Exception ex)
        {
            _log.Exception($"Showing dialog \"{options.Title}\" failed", ex);
            return null;
        }
    }

    // ----- Argument forwarding -----

    /// <summary>Opens URLs forwarded by a second process or passed on the command line.</summary>
    public async Task HandleForwardedArguments(IReadOnlyList<string> args)
    {
        var urls = args
            .Where(arg => !string.IsNullOrWhiteSpace(arg) && !arg.StartsWith("-", StringComparison.Ordinal))
            .ToList();
        if (urls.Count == 0)
        {
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Show();
        Activate();

        try
        {
            await _vm.EnsureReadyAsync();
            foreach (var url in urls)
            {
                // Single-instance URLs follow the same external-link routing as in-page
                // new-window requests, so the compact-window setting applies here too.
                _vm.OpenUrlInCompactOrMain(url);
            }
        }
        catch (Exception ex)
        {
            _log.Exception("Handling forwarded arguments failed", ex);
        }
    }

    // ----- Keyboard -----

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
            if (key == Key.T && !shift)
            {
                action = "new-tab";
            }
            else if (key == Key.T && shift)
            {
                action = "reopen-tab";
            }
            else if (key == Key.N && shift)
            {
                action = "new-private-tab";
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
            else if (key == Key.F && !shift)
            {
                action = "find";
            }
            else if (key == Key.J && !shift)
            {
                action = "downloads";
            }
            else if (key == Key.H && !shift)
            {
                action = "history";
            }
            else if (key == Key.D && !shift)
            {
                action = "bookmark-toggle";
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
        else if (!ctrl && !alt)
        {
            if (key == Key.F5)
            {
                action = shift ? "hard-reload" : "reload";
            }
            else if (key == Key.F12)
            {
                action = "devtools";
            }
            else if (key == Key.F3)
            {
                action = shift ? "find-prev" : "find-next";
            }
            else if (key == Key.Escape && _vm.IsFindVisible && !AddressBox.IsKeyboardFocusWithin)
            {
                action = "find-close";
            }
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
        _vm.FindRequested -= OnFindRequested;
        _vm.ProfileChanged -= OnProfileChanged;
        _vm.CompactWindowRequested -= OnCompactWindowRequested;
        _vm.SiteSettingsRequested -= OnSiteSettingsRequested;
        _vm.ExtensionsRequested -= OnExtensionsRequested;
        _vm.VaultRequested -= OnVaultRequested;
        _vm.SaveLoginRequested -= OnSaveLoginRequested;
        _vm.PeekRequested -= OnPeekRequested;
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _theme.ThemeChanged -= OnThemeChanged;

        CloseCompactWindows();
        _vm.Dispose();
    }
}

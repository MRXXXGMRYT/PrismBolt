using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismBolt.App.Icons;
using PrismBolt.App.Services;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly ProfileService _profiles;
    private readonly ProfileDataService _data;
    private readonly WebViewEnvironmentService _environments;
    private readonly FaviconCacheService _favicons;
    private readonly LiveFeedService _liveFeeds;
    private readonly PowerKeepAwakeService _power;
    private readonly FileLogger _log;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _maintenanceTimer;
    private readonly ObservableCollection<TabViewModel> _fallbackTabs = new();
    private readonly ObservableCollection<object> _fallbackStrip = new();

    private CancellationTokenSource? _homeRefreshCts;
    private Task _readyTask = Task.CompletedTask;
    private bool _initialized;
    private bool _disposed;
    private bool _lastTrackingEnabled;
    private bool _swappingSplit;
    private string _profileId = string.Empty;

    public ObservableCollection<TabViewModel> AllTabs { get; } = new();
    public ObservableCollection<TabViewModel> Tabs => _current?.Tabs ?? _fallbackTabs;
    public ObservableCollection<object> TabStripItems => _current?.StripItems ?? _fallbackStrip;
    public ObservableCollection<HomeSiteViewModel> RecentSites { get; } = new();
    public ObservableCollection<HomeSiteViewModel> FrequentSites { get; } = new();

    public event EventHandler? FocusAddressRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? FindRequested;
    public event EventHandler? ProfileChanged;

    [ObservableProperty]
    private TabViewModel? _activeTab;

    [ObservableProperty]
    private TabViewModel? _splitTab;

    [ObservableProperty]
    private SidePanelKind _activeSidePanel;

    [ObservableProperty]
    private string _addressText = string.Empty;

    [ObservableProperty]
    private bool _isAddressBarFocused;

    [ObservableProperty]
    private string _addressIcon = LucideIcons.Search;

    [ObservableProperty]
    private bool _hasActiveTab;

    [ObservableProperty]
    private bool _canGoBack;

    [ObservableProperty]
    private bool _canGoForward;

    [ObservableProperty]
    private bool _isActiveTabLoading;

    [ObservableProperty]
    private bool _isActiveTabOnHome = true;

    [ObservableProperty]
    private double _sidebarWidth = 280;

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private TabPlacement _tabLayout = TabPlacement.Side;

    [ObservableProperty]
    private string _clockTime = string.Empty;

    [ObservableProperty]
    private string _clockDate = string.Empty;

    [ObservableProperty]
    private string _homeQuery = string.Empty;

    [ObservableProperty]
    private bool _showHomeSearch = true;

    [ObservableProperty]
    private bool _showHomeClock = true;

    [ObservableProperty]
    private bool _showRecentlyVisited = true;

    [ObservableProperty]
    private bool _showFrequentlyVisited = true;

    [ObservableProperty]
    private Brush _homeWallpaperBrush = Brushes.Black;

    [ObservableProperty]
    private string _searchPlaceholder = "Search Google or type a URL";

    [ObservableProperty]
    private bool _isFindVisible;

    [ObservableProperty]
    private string _findQuery = string.Empty;

    [ObservableProperty]
    private string _findMatchText = string.Empty;

    [ObservableProperty]
    private bool _findCaseSensitive;

    public bool IsSidePlacement => TabLayout == TabPlacement.Side;
    public bool IsTopPlacement => TabLayout == TabPlacement.Top;
    public bool IsSidebarVisible => IsSidePlacement && !IsSidebarCollapsed;
    public bool ShowSidebarExpandButton => IsSidePlacement && IsSidebarCollapsed;
    public string TabPlacementLabel => IsSidePlacement ? "Move tabs to top" : "Move tabs to side";
    public bool ShowRecentSection => ShowRecentlyVisited && RecentSites.Count > 0 && ActiveTab?.IsPrivate != true;
    public bool ShowFrequentSection => ShowFrequentlyVisited && FrequentSites.Count > 0 && ActiveTab?.IsPrivate != true;
    public bool CanBookmark => ActiveTab?.CanBookmark == true;
    public bool IsActiveBookmarked => ActiveTab?.IsBookmarked == true;
    public bool IsActiveKeepAwake => ActiveTab?.IsKeepAwake == true;
    public bool IsActivePrivate => ActiveTab?.IsPrivate == true;
    public bool IsActivePlayingMedia => ActiveTab?.IsPlayingMedia == true;
    public bool IsActiveSleeping => ActiveTab?.IsSleeping == true;
    public bool IsSplitActive => SplitTab is not null;
    public bool IsSidePanelOpen => ActiveSidePanel != SidePanelKind.None;
    public bool IsBookmarksPanelActive => ActiveSidePanel == SidePanelKind.Bookmarks;
    public bool IsPinnedPanelActive => ActiveSidePanel == SidePanelKind.Pinned;
    public bool IsHistoryPanelActive => ActiveSidePanel == SidePanelKind.History;
    public bool IsDownloadsPanelActive => ActiveSidePanel == SidePanelKind.Downloads;
    public bool IsPlayingPanelActive => ActiveSidePanel == SidePanelKind.Playing;
    public bool CanSplit => ActiveTab is { IsHomeVisible: false } && GetSplitCandidates().Count > 0;

    public MainViewModel(
        SettingsService settings,
        ThemeService theme,
        ProfileService profiles,
        ProfileDataService data,
        WebViewEnvironmentService environments,
        FaviconCacheService favicons,
        LiveFeedService liveFeeds,
        PowerKeepAwakeService power,
        AdBlockService adBlock,
        VaultService vault,
        FileLogger log)
    {
        _settings = settings;
        _theme = theme;
        _profiles = profiles;
        _data = data;
        _environments = environments;
        _favicons = favicons;
        _liveFeeds = liveFeeds;
        _power = power;
        _log = log;
        _adBlock = adBlock;
        _vault = vault;

        _clockTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _maintenanceTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        _maintenanceTimer.Tick += (_, _) => _ = RunMaintenanceAsync();
        InitializeTools();
    }

    public void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        UpdateClock();
        _clockTimer.Start();
        _maintenanceTimer.Start();
        _lastTrackingEnabled = _settings.Current.Privacy.PreventCrossSiteTracking;
        _profileId = _profiles.ActiveProfileId;
        ApplySettingsToState(_settings.Current);
        _settings.Changed += OnSettingsChanged;
        _data.ProfileSwitched += OnProfileSwitched;
        _data.DataImported += OnDataImported;
        _readyTask = InitializeProfileDataAsync();
    }

    public Task EnsureReadyAsync() => _readyTask;

    partial void OnActiveSidePanelChanged(SidePanelKind value)
    {
        OnPropertyChanged(nameof(IsSidePanelOpen));
        OnPropertyChanged(nameof(IsBookmarksPanelActive));
        OnPropertyChanged(nameof(IsPinnedPanelActive));
        OnPropertyChanged(nameof(IsHistoryPanelActive));
        OnPropertyChanged(nameof(IsDownloadsPanelActive));
        OnPropertyChanged(nameof(IsPlayingPanelActive));
    }

    partial void OnActiveTabChanged(TabViewModel? oldValue, TabViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnActiveTabPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnActiveTabPropertyChanged;
        }

        if (_swappingSplit)
        {
            return;
        }

        if (_current is not null)
        {
            _current.ActiveTab = newValue;
        }

        if (oldValue is not null && IsFindVisible)
        {
            _ = oldValue.Session?.ClearFindAsync();
        }

        // The sleep timer measures inactivity, which starts when the tab loses
        // activation, not when it was last activated. Without this, a tab that
        // stayed active for a long time could sleep on the next maintenance tick.
        if (oldValue is not null)
        {
            oldValue.LastActiveAt = DateTimeOffset.UtcNow;
        }

        if (newValue is not null)
        {
            newValue.LastActiveAt = DateTimeOffset.UtcNow;
            if (newValue.IsSleeping)
            {
                newValue.Session?.Resume();
            }
        }

        if (newValue is null || newValue.IsHomeVisible)
        {
            ExitSplitInternal();
            if (IsFindVisible)
            {
                CloseFindCore(clearSelection: true);
            }
        }

        if (newValue is null)
        {
            // The address bar is focused after closing the last tab, so the
            // focused-state guard in UpdateActiveDerived would keep the closed
            // tab's URL visible. Clear it explicitly before the refocus.
            IsAddressBarFocused = false;
        }

        UpdatePaneVisibility();
        UpdateActiveDerived();
        OnPropertyChanged(nameof(ShowRecentSection));
        OnPropertyChanged(nameof(ShowFrequentSection));

        if (newValue is not null)
        {
            _ = SyncTabStateAsync(newValue);
            if (IsFindVisible && !newValue.IsHomeVisible)
            {
                _ = RunFindAsync();
            }
        }
    }

    partial void OnIsAddressBarFocusedChanged(bool value)
    {
        if (!value)
        {
            HideAddressSuggestions();
            AddressText = ActiveTab?.Url ?? string.Empty;
        }
    }

    partial void OnIsSidebarCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSidebarVisible));
        OnPropertyChanged(nameof(ShowSidebarExpandButton));
    }

    partial void OnShowRecentlyVisitedChanged(bool value) => OnPropertyChanged(nameof(ShowRecentSection));

    partial void OnShowFrequentlyVisitedChanged(bool value) => OnPropertyChanged(nameof(ShowFrequentSection));

    partial void OnTabLayoutChanged(TabPlacement value)
    {
        OnPropertyChanged(nameof(IsSidePlacement));
        OnPropertyChanged(nameof(IsTopPlacement));
        OnPropertyChanged(nameof(IsSidebarVisible));
        OnPropertyChanged(nameof(ShowSidebarExpandButton));
        OnPropertyChanged(nameof(TabPlacementLabel));
    }

    private void OnActiveTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.Url):
            case nameof(TabViewModel.IsHomeVisible):
            case nameof(TabViewModel.CanGoBack):
            case nameof(TabViewModel.CanGoForward):
            case nameof(TabViewModel.IsLoading):
                UpdateActiveDerived();
                if (e.PropertyName == nameof(TabViewModel.IsHomeVisible) && ActiveTab?.IsHomeVisible == true)
                {
                    ExitSplitInternal();
                    if (IsFindVisible)
                    {
                        CloseFindCore(clearSelection: true);
                    }

                    OnPropertyChanged(nameof(ShowRecentSection));
                    OnPropertyChanged(nameof(ShowFrequentSection));
                }

                break;
            case nameof(TabViewModel.IsBookmarked):
            case nameof(TabViewModel.IsKeepAwake):
            case nameof(TabViewModel.IsSleeping):
            case nameof(TabViewModel.HasMedia):
            case nameof(TabViewModel.IsMediaPlaying):
            case nameof(TabViewModel.Title):
            case nameof(TabViewModel.ErrorMessage):
                RaiseActiveFlags();
                break;
            case nameof(TabViewModel.BlockedCount):
            case nameof(TabViewModel.IsReaderMode):
            case nameof(TabViewModel.IsTranslated):
            case nameof(TabViewModel.IsAdBlockActive):
            case nameof(TabViewModel.SiteOrigin):
                RaisePageToolFlags();
                break;
        }
    }

    private void RaiseActiveFlags()
    {
        OnPropertyChanged(nameof(CanBookmark));
        OnPropertyChanged(nameof(IsActiveBookmarked));
        OnPropertyChanged(nameof(IsActiveKeepAwake));
        OnPropertyChanged(nameof(IsActivePrivate));
        OnPropertyChanged(nameof(IsActivePlayingMedia));
        OnPropertyChanged(nameof(IsActiveSleeping));
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(CanKeepAwake));
        OnPropertyChanged(nameof(ShowRecentSection));
        OnPropertyChanged(nameof(ShowFrequentSection));
        RaisePageToolFlags();
    }

    private void UpdateActiveDerived()
    {
        var tab = ActiveTab;
        HasActiveTab = tab is not null;
        CanGoBack = tab?.CanGoBack == true;
        CanGoForward = tab?.CanGoForward == true;
        IsActiveTabLoading = tab?.IsLoading == true;
        IsActiveTabOnHome = tab is null || tab.IsHomeVisible;

        var url = tab?.Url ?? string.Empty;
        if (!IsAddressBarFocused)
        {
            AddressText = url;
        }

        AddressIcon = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? LucideIcons.Lock
            : tab is null || tab.IsHomeVisible ? LucideIcons.Search : LucideIcons.Globe;
        RaiseActiveFlags();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockTime = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        ClockDate = now.ToString("dddd, MMMM d", CultureInfo.CurrentCulture);
    }

    private void ApplySettingsToState(AppSettings settings)
    {
        TabLayout = settings.Layout.TabPlacement;
        SidebarWidth = settings.Layout.SidebarWidth;
        IsSidebarCollapsed = settings.Layout.SidebarCollapsed;
        ShowHomeSearch = settings.Home.ShowSearch;
        ShowHomeClock = settings.Home.ShowClock;
        ShowRecentlyVisited = settings.Home.ShowRecentlyVisited;
        ShowFrequentlyVisited = settings.Home.ShowFrequentlyVisited;
        HomeWallpaperBrush = CreateWallpaperBrush(settings.Home);
        var engine = SearchEngineCatalog.Resolve(settings.Search);
        SearchPlaceholder = $"Search {engine.Name} or type a URL";
        OnPropertyChanged(nameof(ShowRecentSection));
        OnPropertyChanged(nameof(ShowFrequentSection));
    }

    private Brush CreateWallpaperBrush(HomeSettings home)
    {
        if (home.Wallpaper == WallpaperKind.Image && !string.IsNullOrWhiteSpace(home.WallpaperImagePath))
        {
            try
            {
                if (File.Exists(home.WallpaperImagePath))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.UriSource = new Uri(home.WallpaperImagePath, UriKind.Absolute);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    var imageBrush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
                    imageBrush.Freeze();
                    return imageBrush;
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"Wallpaper image could not be loaded: {ex.Message}");
            }
        }

        var color = ThemeService.ParseColor(home.WallpaperColor, Color.FromRgb(0x0B, 0x0B, 0x0C));
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        try
        {
            _theme.Apply(settings);
            ApplySettingsToState(settings);
            foreach (var tab in AllTabs.ToList())
            {
                if (tab.Session is not null)
                {
                    _ = tab.Session.ApplySettingsAsync();
                }
            }

            if (_lastTrackingEnabled != settings.Privacy.PreventCrossSiteTracking)
            {
                _lastTrackingEnabled = settings.Privacy.PreventCrossSiteTracking;
                _environments.InvalidateEnvironments();
            }

            ScheduleHomeRefresh();
        }
        catch (Exception ex)
        {
            _log.Exception("Applying updated settings failed", ex);
        }
    }

    // ----- Tabs -----

    public TabViewModel CreateTab(
        NavigationTarget? target = null,
        int? insertIndex = null,
        bool activate = true,
        bool isPrivate = false,
        string? spaceId = null)
    {
        var runtime = ResolveRuntime(spaceId) ?? _current;
        if (runtime is null)
        {
            return new TabViewModel(this, isPrivate);
        }

        var tab = new TabViewModel(this, isPrivate)
        {
            SpaceId = runtime.SpaceId,
            InitialTarget = target,
            LastActiveAt = DateTimeOffset.UtcNow,
        };

        var index = insertIndex.HasValue
            ? TabNumbering.ReinsertIndex(insertIndex.Value, runtime.Tabs.Count)
            : runtime.Tabs.Count;
        runtime.Tabs.Insert(index, tab);
        AllTabs.Add(tab);

        if (activate && ReferenceEquals(runtime, _current))
        {
            runtime.ActiveTab = tab;
            BuildStrip(runtime);
            RenumberTabs(runtime);
            ActivateTab(tab);
        }
        else
        {
            if (activate)
            {
                runtime.ActiveTab = tab;
            }

            if (ReferenceEquals(runtime, _current))
            {
                BuildStrip(runtime);
                RenumberTabs(runtime);
                UpdatePaneVisibility();
                OnPropertyChanged(nameof(CanSplit));
            }
        }

        return tab;
    }

    public void CreateNewTab()
    {
        CreateTab();
        FocusAddressRequested?.Invoke(this, EventArgs.Empty);
    }

    public void CreateNewPrivateTab()
    {
        CreateTab(activate: true, isPrivate: true);
        FocusAddressRequested?.Invoke(this, EventArgs.Empty);
    }

    public void ActivateTab(TabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        var runtime = FindRuntime(tab);
        if (runtime is null)
        {
            return;
        }

        if (!ReferenceEquals(runtime, _current))
        {
            return;
        }

        if (tab.GroupId is long groupId)
        {
            var group = runtime.Groups.FirstOrDefault(g => g.Id == groupId);
            if (group is { Collapsed: true })
            {
                group.Collapsed = false;
                group.Info.Collapsed = false;
                _ = _data.Groups.UpdateAsync(group.Info);
                BuildStrip(runtime);
                RenumberTabs(runtime);
            }
        }

        if (ReferenceEquals(tab, runtime.SplitTab))
        {
            SwapSplitPanesInternal();
            return;
        }

        runtime.ActiveTab = tab;
        ActiveTab = tab;
        tab.LastActiveAt = DateTimeOffset.UtcNow;
        if (tab.IsSleeping)
        {
            tab.Session?.Resume();
        }

        if (tab.IsHomeVisible && tab.InitialTarget is null)
        {
            FocusAddressRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            tab.Session?.Focus();
        }
    }

    public void RequestCloseTab(TabViewModel tab) => CloseTab(tab);

    public void CloseTab(TabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null)
        {
            return;
        }

        var runtime = FindRuntime(tab);
        if (runtime is null)
        {
            return;
        }

        var index = runtime.Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        var wasActive = ReferenceEquals(runtime.ActiveTab, tab);
        var wasSplit = ReferenceEquals(runtime.SplitTab, tab);

        if (!tab.IsPrivate && !string.IsNullOrWhiteSpace(tab.Url) && !tab.IsHomeVisible)
        {
            _ = PersistClosedTabAsync(tab, index);
        }

        tab.Session?.Dispose();
        tab.Session = null;
        runtime.Tabs.Remove(tab);
        AllTabs.Remove(tab);

        if (wasSplit || (wasActive && runtime.SplitTab is not null))
        {
            runtime.SplitTab = null;
            if (ReferenceEquals(runtime, _current))
            {
                SplitTab = null;
            }
        }

        if (wasActive)
        {
            var next = TabNumbering.NextActiveIndexAfterClose(index, runtime.Tabs.Count);
            var nextTab = next.HasValue && next.Value < runtime.Tabs.Count ? runtime.Tabs[next.Value] : null;
            runtime.ActiveTab = nextTab;
            if (ReferenceEquals(runtime, _current))
            {
                ActiveTab = nextTab;
            }
        }

        BuildStrip(runtime);
        RenumberTabs(runtime);
        if (ReferenceEquals(runtime, _current))
        {
            UpdatePaneVisibility();
            UpdateActiveDerived();
            RefreshPlayingItems();
            OnPropertyChanged(nameof(CanSplit));
            if (ActiveTab is null)
            {
                FocusAddressRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        CleanupPrivateDownloadsIfNeeded();
    }

    private async Task PersistClosedTabAsync(TabViewModel tab, int index)
    {
        try
        {
            var title = string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayTitle : tab.Title;
            await _data.ClosedTabs.PushAsync(tab.Url, title, index);
        }
        catch (Exception ex)
        {
            _log.Exception("Failed to persist closed tab", ex);
        }
    }

    private async Task ReopenClosedTabAsync()
    {
        try
        {
            var entry = await _data.ClosedTabs.PopLatestAsync();
            if (entry is null || _disposed)
            {
                return;
            }

            var target = AddressParser.Parse(entry.Url, ResolveEngine());
            if (target is null)
            {
                return;
            }

            CreateTab(target, entry.Position, activate: true);
        }
        catch (Exception ex)
        {
            _log.Exception("Failed to reopen closed tab", ex);
        }
    }

    [RelayCommand]
    private void NewTab() => CreateNewTab();

    [RelayCommand]
    private void NewPrivateTab() => CreateNewPrivateTab();

    [RelayCommand]
    private void SelectTab(TabViewModel? tab) => ActivateTab(tab);

    [RelayCommand]
    private void CloseTabItem(TabViewModel? tab) => CloseTab(tab);

    [RelayCommand]
    private void ReopenClosedTab() => _ = ReopenClosedTabAsync();

    // ----- Navigation -----

    private SearchEngineDefinition ResolveEngine() => SearchEngineCatalog.Resolve(_settings.Current.Search);

    public void ResetAddressText()
    {
        AddressText = ActiveTab?.Url ?? string.Empty;
        IsAddressBarFocused = false;
        ActiveTab?.Session?.Focus();
    }

    public void NavigateAddress() => NavigateInput(AddressText);

    public void NavigateToUrl(string url) => NavigateInput(url);

    private void NavigateInput(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return;
        }

        if (AddressCommands.TryParse(input, out var command, out var argument))
        {
            ExecuteAddressCommand(command.Id, argument);
            return;
        }

        if (SiteShortcutMatcher.TryResolve(input, _settings.Current.Search.Shortcuts, out var shortcutUrl))
        {
            input = shortcutUrl;
        }

        var target = AddressParser.Parse(input, ResolveEngine());
        if (target is null)
        {
            return;
        }

        if (Uri.TryCreate(target.Url, UriKind.Absolute, out var uri)
            && uri.Scheme.Equals("prismbolt", StringComparison.OrdinalIgnoreCase))
        {
            HandleInternalUri(uri);
            return;
        }

        if (ActiveTab is null)
        {
            CreateTab(target, null, activate: true);
        }
        else
        {
            ActiveTab.RequestNavigation(target);
        }

        AddressText = target.Url;
    }

    private void HandleInternalUri(Uri uri)
    {
        var route = $"{uri.Host}{uri.AbsolutePath}".Trim('/').ToLowerInvariant();
        switch (route)
        {
            case "settings":
                SettingsRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "home":
            case "newtab":
                NavigateHome();
                break;
            default:
                _log.Warn($"Unknown internal route: {uri}");
                break;
        }
    }

    [RelayCommand]
    private void SubmitHomeSearch()
    {
        var query = HomeQuery;
        if (string.IsNullOrWhiteSpace(query))
        {
            return;
        }

        NavigateInput(query);
        HomeQuery = string.Empty;
    }

    [RelayCommand]
    private void OpenSite(HomeSiteViewModel? site)
    {
        if (site is not null)
        {
            NavigateInput(site.Url);
        }
    }

    [RelayCommand]
    private void GoBack() => ActiveTab?.Session?.GoBack();

    [RelayCommand]
    private void GoForward() => ActiveTab?.Session?.GoForward();

    [RelayCommand]
    private void Reload() => ActiveTab?.Session?.Reload();

    [RelayCommand]
    private void NavigateHome()
    {
        if (ActiveTab is { } tab)
        {
            tab.Session?.GoHome();
            AddressText = string.Empty;
        }

        FocusAddressRequested?.Invoke(this, EventArgs.Empty);
    }

    public void OpenUrlInNewTab(string url)
    {
        var target = AddressParser.Parse(url, ResolveEngine());
        if (target is not null)
        {
            CreateTab(target, null, activate: true);
        }
    }

    public void OpenUrlInCurrentOrNewTab(string url)
    {
        var target = AddressParser.Parse(url, ResolveEngine());
        if (target is null || Uri.TryCreate(target.Url, UriKind.Absolute, out var uri)
            && uri.Scheme.Equals("prismbolt", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (ActiveTab is { } tab)
        {
            tab.RequestNavigation(target);
        }
        else
        {
            CreateTab(target, null, activate: true);
        }
    }

    public void OpenUrlInCompactOrMain(string url)
    {
        if (_settings.Current.Behavior.OpenExternalLinksInCompactWindow)
        {
            CompactWindowRequested?.Invoke(this, url);
        }
        else
        {
            OpenUrlInNewTab(url);
        }
    }

    public event EventHandler<string>? CompactWindowRequested;

    // ----- Layout -----

    [RelayCommand]
    private void ToggleSidebar()
    {
        if (!IsSidePlacement)
        {
            return;
        }

        UpdateSettings(settings => settings.Layout.SidebarCollapsed = !settings.Layout.SidebarCollapsed);
    }

    [RelayCommand]
    private void ToggleTabPlacement()
    {
        UpdateSettings(settings =>
            settings.Layout.TabPlacement = settings.Layout.TabPlacement == TabPlacement.Side
                ? TabPlacement.Top
                : TabPlacement.Side);
    }

    private void UpdateSettings(Action<AppSettings> mutate)
    {
        var settings = _settings.Current;
        mutate(settings);
        if (!_settings.Save(settings))
        {
            ApplySettingsToState(settings);
        }
    }

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    // ----- Accelerators -----

    public void HandleAccelerator(string? action)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            return;
        }

        switch (action)
        {
            case "new-tab": NewTab(); break;
            case "new-private-tab": NewPrivateTab(); break;
            case "close-tab": CloseTab(ActiveTab); break;
            case "focus-address": FocusAddressRequested?.Invoke(this, EventArgs.Empty); break;
            case "reopen-tab": ReopenClosedTab(); break;
            case "reload": Reload(); break;
            case "hard-reload": ActiveTab?.Session?.HardReload(); break;
            case "back": GoBack(); break;
            case "forward": GoForward(); break;
            case "next-tab": CycleTab(1); break;
            case "prev-tab": CycleTab(-1); break;
            case "settings": OpenSettings(); break;
            case "toggle-sidebar":
            case "toggle-placement": ToggleTabPlacement(); break;
            case "devtools": ActiveTab?.Session?.OpenDevTools(); break;
            case "find": OpenFind(); break;
            case "find-next": FindNext(); break;
            case "find-prev": FindPrev(); break;
            case "find-close": CloseFind(); break;
            case "downloads": OpenDownloadsPanel(); break;
            case "history": OpenHistoryPanel(); break;
            case "bookmark-toggle": ToggleBookmark(); break;
            default:
                if (action.StartsWith("select-tab:", StringComparison.Ordinal)
                    && int.TryParse(action.AsSpan("select-tab:".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var position))
                {
                    SelectTabByShortcut(position);
                }

                break;
        }
    }

    private void SelectTabByShortcut(int position)
    {
        var visible = GetVisibleTabs();
        if (visible.Count == 0)
        {
            return;
        }

        if (position == 9)
        {
            ActivateTab(visible[^1]);
            return;
        }

        if (position >= 1 && position <= 8 && position <= visible.Count)
        {
            ActivateTab(visible[position - 1]);
        }
    }

    private void CycleTab(int delta)
    {
        var visible = GetVisibleTabs();
        if (visible.Count == 0)
        {
            return;
        }

        var current = ActiveTab is null ? -1 : visible.IndexOf(ActiveTab);
        int next;
        if (current < 0)
        {
            next = delta >= 0 ? 0 : visible.Count - 1;
        }
        else
        {
            next = ((current + delta) % visible.Count + visible.Count) % visible.Count;
        }

        ActivateTab(visible[next]);
    }

    // ----- Home surface data -----

    public void ScheduleHomeRefresh()
    {
        if (_disposed)
        {
            return;
        }

        _homeRefreshCts?.Cancel();
        var cts = new CancellationTokenSource();
        _homeRefreshCts = cts;
        _ = RefreshHomeAfterDelayAsync(cts.Token);
    }

    private async Task RefreshHomeAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(350, cancellationToken);
            await RefreshHomeAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Exception("Home surface refresh failed", ex);
        }
    }

    private async Task RefreshHomeAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        var home = _settings.Current.Home;
        var history = _data.History;
        var recent = await history.GetRecentAsync(home.RecentMaxItems, cancellationToken);
        var frequent = await history.GetFrequentAsync(home.FrequentMaxItems, cancellationToken);
        if (cancellationToken.IsCancellationRequested || _disposed)
        {
            return;
        }

        RecentSites.Clear();
        foreach (var site in recent)
        {
            RecentSites.Add(HomeSiteViewModel.Create(site.Url, site.Title, _favicons.TryGetCached(site.Url)));
        }

        FrequentSites.Clear();
        foreach (var site in frequent)
        {
            FrequentSites.Add(HomeSiteViewModel.Create(site.Url, site.Title, _favicons.TryGetCached(site.Url)));
        }

        OnPropertyChanged(nameof(ShowRecentSection));
        OnPropertyChanged(nameof(ShowFrequentSection));
    }

    // ----- Maintenance (sleep / idle / keep awake) -----

    private async Task RunMaintenanceAsync()
    {
        if (_disposed)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var behavior = _settings.Current.Behavior;
        var idleMinutes = behavior.AutoCloseIdleMinutes;
        var sleepEnabled = behavior.SleepInactiveTabs;

        foreach (var runtime in _spaceRuntimes.Values.ToList())
        {
            foreach (var tab in runtime.Tabs.ToList())
            {
                if (_disposed || !runtime.Tabs.Contains(tab))
                {
                    continue;
                }

                var isActive = ReferenceEquals(runtime.ActiveTab, tab);
                var isSplit = ReferenceEquals(runtime.SplitTab, tab);

                if (idleMinutes > 0)
                {
                    var idle = now - tab.LastActiveAt;
                    if (!isActive && !isSplit && !tab.IsKeepAwake && !tab.IsPinned && !tab.IsPlayingMedia
                        && idle >= TimeSpan.FromMinutes(idleMinutes))
                    {
                        CloseTab(tab);
                        continue;
                    }
                }

                if (sleepEnabled && !isActive && !isSplit && !tab.IsKeepAwake && !tab.IsPlayingMedia
                    && !tab.IsHomeVisible && !tab.HasError && !tab.IsSleeping && tab.Session is not null
                    && now - tab.LastActiveAt >= TimeSpan.FromMinutes(5))
                {
                    await tab.Session.TrySuspendAsync();
                }
            }
        }
    }

    public void OnTabKeepAwakeChanged()
    {
        UpdatePowerKeepAwake();
        OnPropertyChanged(nameof(IsActiveKeepAwake));
    }

    public void OnTabSleepChanged(TabViewModel tab)
    {
        OnPropertyChanged(nameof(IsActiveSleeping));
    }

    public void NotifyTabMediaChanged()
    {
        UpdatePowerKeepAwake();
        RefreshPlayingItems();
        OnPropertyChanged(nameof(IsActivePlayingMedia));
    }

    private void UpdatePowerKeepAwake()
    {
        var anyPlaying = AllTabs.Any(t => t.IsKeepAwake && t.IsPlayingMedia);
        _power.SetKeepAwake(anyPlaying);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeTools();
        _clockTimer.Stop();
        _maintenanceTimer.Stop();
        _settings.Changed -= OnSettingsChanged;
        _data.ProfileSwitched -= OnProfileSwitched;
        _data.DataImported -= OnDataImported;

        if (ActiveTab is not null)
        {
            ActiveTab.PropertyChanged -= OnActiveTabPropertyChanged;
        }

        _homeRefreshCts?.Cancel();
        _homeRefreshCts?.Dispose();
        _homeRefreshCts = null;
        CancelPanelDebounces();

        foreach (var tab in AllTabs.ToList())
        {
            tab.Session?.Dispose();
            tab.Session = null;
        }

        AllTabs.Clear();
        _spaceRuntimes.Clear();
        _power.SetKeepAwake(false);
    }
}

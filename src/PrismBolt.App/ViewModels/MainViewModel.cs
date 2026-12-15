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
using PrismBolt.Data;

namespace PrismBolt.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly HistoryRepository _history;
    private readonly ClosedTabRepository _closedTabs;
    private readonly WebViewEnvironmentService _environments;
    private readonly FaviconCacheService _favicons;
    private readonly FileLogger _log;
    private readonly DispatcherTimer _clockTimer;

    private CancellationTokenSource? _homeRefreshCts;
    private bool _initialized;
    private bool _disposed;
    private bool _lastTrackingEnabled;

    public ObservableCollection<TabViewModel> Tabs { get; } = new();

    public ObservableCollection<HomeSiteViewModel> RecentSites { get; } = new();

    public ObservableCollection<HomeSiteViewModel> FrequentSites { get; } = new();

    public event EventHandler? FocusAddressRequested;

    public event EventHandler? SettingsRequested;

    [ObservableProperty]
    private TabViewModel? _activeTab;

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

    public bool IsSidePlacement => TabLayout == TabPlacement.Side;

    public bool ShowRecentSection => ShowRecentlyVisited && RecentSites.Count > 0;

    public bool ShowFrequentSection => ShowFrequentlyVisited && FrequentSites.Count > 0;

    public bool IsTopPlacement => TabLayout == TabPlacement.Top;

    public string TabPlacementLabel => IsSidePlacement ? "Move tabs to top" : "Move tabs to side";

    public bool IsSidebarVisible => IsSidePlacement && !IsSidebarCollapsed;

    public bool ShowSidebarExpandButton => IsSidePlacement && IsSidebarCollapsed;

    public MainViewModel(
        SettingsService settings,
        ThemeService theme,
        HistoryRepository history,
        ClosedTabRepository closedTabs,
        WebViewEnvironmentService environments,
        FaviconCacheService favicons,
        FileLogger log)
    {
        _settings = settings;
        _theme = theme;
        _history = history;
        _closedTabs = closedTabs;
        _environments = environments;
        _favicons = favicons;
        _log = log;

        _clockTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(10),
        };
        _clockTimer.Tick += (_, _) => UpdateClock();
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
        _lastTrackingEnabled = _settings.Current.Privacy.PreventCrossSiteTracking;
        ApplySettingsToState(_settings.Current);
        _settings.Changed += OnSettingsChanged;

        ScheduleHomeRefresh();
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

        foreach (var tab in Tabs)
        {
            tab.IsActive = ReferenceEquals(tab, newValue);
        }

        UpdateActiveDerived();
    }

    partial void OnIsAddressBarFocusedChanged(bool value)
    {
        if (!value)
        {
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
                break;
        }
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

            foreach (var tab in Tabs)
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

    public TabViewModel CreateTab(NavigationTarget? target = null, int? insertIndex = null, bool activate = true)
    {
        var tab = new TabViewModel(this)
        {
            InitialTarget = target,
        };

        var index = insertIndex.HasValue ? TabNumbering.ReinsertIndex(insertIndex.Value, Tabs.Count) : Tabs.Count;
        Tabs.Insert(index, tab);
        RenumberTabs();

        if (activate)
        {
            ActivateTab(tab);
        }

        return tab;
    }

    private void RenumberTabs()
    {
        var numbers = TabNumbering.Compute(Tabs.Select(t => t.Id).ToList());
        foreach (var tab in Tabs)
        {
            tab.Number = numbers[tab.Id];
        }
    }

    public void ActivateTab(TabViewModel? tab)
    {
        if (tab is null || !Tabs.Contains(tab))
        {
            return;
        }

        ActiveTab = tab;

        if (tab.IsHomeVisible && tab.InitialTarget is null)
        {
            FocusAddressRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            tab.Session?.Focus();
        }
    }

    private void CloseTab(TabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null)
        {
            return;
        }

        var index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        var wasActive = ReferenceEquals(tab, ActiveTab);

        if (!tab.IsPrivate && !string.IsNullOrWhiteSpace(tab.Url) && !tab.IsHomeVisible)
        {
            _ = PersistClosedTabAsync(tab, index);
        }

        tab.Session?.Dispose();
        tab.Session = null;
        Tabs.RemoveAt(index);
        RenumberTabs();

        if (wasActive)
        {
            var next = TabNumbering.NextActiveIndexAfterClose(index, Tabs.Count);
            if (next.HasValue)
            {
                ActivateTab(Tabs[next.Value]);
            }
            else
            {
                ActiveTab = null;
                UpdateActiveDerived();
                FocusAddressRequested?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private async Task PersistClosedTabAsync(TabViewModel tab, int index)
    {
        try
        {
            var title = string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayTitle : tab.Title;
            await _closedTabs.PushAsync(tab.Url, title, index);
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
            var entry = await _closedTabs.PopLatestAsync();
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

    public void RequestCloseTab(TabViewModel tab) => CloseTab(tab);

    public void CreateNewTab()
    {
        CreateTab();
        FocusAddressRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void NewTab() => CreateNewTab();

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
        if (site is null)
        {
            return;
        }

        NavigateInput(site.Url);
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
        if (target is null)
        {
            return;
        }

        CreateTab(target, null, activate: true);
    }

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
            case "new-tab":
                NewTab();
                break;
            case "close-tab":
                CloseTab(ActiveTab);
                break;
            case "focus-address":
                FocusAddressRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "reopen-tab":
                ReopenClosedTab();
                break;
            case "reload":
                Reload();
                break;
            case "hard-reload":
                ActiveTab?.Session?.HardReload();
                break;
            case "back":
                GoBack();
                break;
            case "forward":
                GoForward();
                break;
            case "next-tab":
                CycleTab(1);
                break;
            case "prev-tab":
                CycleTab(-1);
                break;
            case "settings":
                OpenSettings();
                break;
            case "toggle-sidebar":
            case "toggle-placement":
                ToggleTabPlacement();
                break;
            case "devtools":
                ActiveTab?.Session?.OpenDevTools();
                break;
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
        if (Tabs.Count == 0)
        {
            return;
        }

        if (position == 9)
        {
            ActivateTab(Tabs[^1]);
            return;
        }

        if (position >= 1 && position <= 8 && position <= Tabs.Count)
        {
            ActivateTab(Tabs[position - 1]);
        }
    }

    private void CycleTab(int delta)
    {
        if (Tabs.Count == 0)
        {
            return;
        }

        var current = ActiveTab is null ? -1 : Tabs.IndexOf(ActiveTab);
        int next;
        if (current < 0)
        {
            next = delta >= 0 ? 0 : Tabs.Count - 1;
        }
        else
        {
            next = ((current + delta) % Tabs.Count + Tabs.Count) % Tabs.Count;
        }

        ActivateTab(Tabs[next]);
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
        var recent = await _history.GetRecentAsync(home.RecentMaxItems, cancellationToken);
        var frequent = await _history.GetFrequentAsync(home.FrequentMaxItems, cancellationToken);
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _clockTimer.Stop();
        _settings.Changed -= OnSettingsChanged;

        if (ActiveTab is not null)
        {
            ActiveTab.PropertyChanged -= OnActiveTabPropertyChanged;
        }

        _homeRefreshCts?.Cancel();
        _homeRefreshCts?.Dispose();
        _homeRefreshCts = null;

        foreach (var tab in Tabs.ToList())
        {
            tab.Session?.Dispose();
            tab.Session = null;
        }

        Tabs.Clear();
    }
}

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismBolt.App.Services;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.ViewModels;

public sealed record SettingOption<T>(T Value, string Label)
{
    // ComboBoxItem automation peers and other fallback text use ToString(); expose the
    // user-facing label instead of the record dump (LOG7).
    public override string ToString() => Label;
}

public sealed record AccentPreset(string Name, string Hex);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly AppPaths _paths;
    private readonly FileLogger _log;
    private readonly AppSettings _draft;

    public IReadOnlyList<SettingOption<ThemeMode>> ThemeOptions { get; } =
    [
        new(ThemeMode.Dark, "Dark"),
        new(ThemeMode.Light, "Light"),
        new(ThemeMode.System, "Follow system"),
    ];

    public IReadOnlyList<SettingOption<WindowBackdropMode>> BackdropOptions { get; } =
    [
        new(WindowBackdropMode.Auto, "Automatic"),
        new(WindowBackdropMode.Mica, "Mica (Windows 11)"),
        new(WindowBackdropMode.Acrylic, "Acrylic"),
        new(WindowBackdropMode.Solid, "Solid"),
    ];

    public IReadOnlyList<SettingOption<TabPlacement>> TabPlacementOptions { get; } =
    [
        new(TabPlacement.Side, "Sidebar"),
        new(TabPlacement.Top, "Top bar"),
    ];

    public IReadOnlyList<SettingOption<SearchEngineKind>> EngineOptions { get; } =
    [
        new(SearchEngineKind.Google, "Google"),
        new(SearchEngineKind.DuckDuckGo, "DuckDuckGo"),
        new(SearchEngineKind.Bing, "Bing"),
        new(SearchEngineKind.Custom, "Custom"),
    ];

    public IReadOnlyList<SettingOption<PrivateTabIsolationMode>> IsolationOptions { get; } =
    [
        new(PrivateTabIsolationMode.SharedProfile, "Shared private profile"),
        new(PrivateTabIsolationMode.PerTabProfile, "Isolated profile per private tab"),
    ];

    public IReadOnlyList<SettingOption<WallpaperKind>> WallpaperKindOptions { get; } =
    [
        new(WallpaperKind.Solid, "Solid color"),
        new(WallpaperKind.Image, "Image"),
    ];

    public IReadOnlyList<SettingOption<int>> IdleCloseOptions { get; } =
    [
        new(0, "Off"),
        new(5, "5 minutes"),
        new(15, "15 minutes"),
        new(30, "30 minutes"),
        new(60, "1 hour"),
        new(120, "2 hours"),
    ];

    private static readonly int[] IdleCloseValues = [0, 5, 15, 30, 60, 120];

    public IReadOnlyList<string> FontOptions { get; }

    public IReadOnlyList<AccentPreset> AccentPresets { get; } =
    [
        new("White", "#FFFFFFFF"),
        new("Silver", "#FFC7C7CC"),
        new("Ice", "#FF9BD7FF"),
        new("Mint", "#FF8EE3C0"),
        new("Amber", "#FFF5C26B"),
        new("Rose", "#FFFF8FA3"),
        new("Violet", "#FFB49CFF"),
        new("Ember", "#FFFF8A5B"),
    ];

    public IReadOnlyList<AccentPreset> WallpaperPresets { get; } =
    [
        new("Rich black", "#FF0B0B0C"),
        new("Graphite", "#FF16161A"),
        new("Midnight", "#FF0D1424"),
        new("Forest", "#FF0C1A15"),
        new("Plum", "#FF1A0F1F"),
        new("Warm", "#FF1F1712"),
        new("Paper", "#FFF4F1EA"),
        new("Fog", "#FFE9EBEE"),
    ];

    [ObservableProperty]
    private ThemeMode _theme;

    [ObservableProperty]
    private WindowBackdropMode _backdrop;

    [ObservableProperty]
    private string _accentColor = "#FFFFFFFF";

    [ObservableProperty]
    private string _uiFont = "Geist";

    [ObservableProperty]
    private TabPlacement _tabPlacement;

    [ObservableProperty]
    private double _sidebarWidth;

    [ObservableProperty]
    private bool _sidebarCollapsed;

    [ObservableProperty]
    private WallpaperKind _wallpaperMode;

    [ObservableProperty]
    private string _wallpaperImagePath = string.Empty;

    [ObservableProperty]
    private string _wallpaperColor = "#FF0B0B0C";

    [ObservableProperty]
    private bool _showSearch;

    [ObservableProperty]
    private bool _showClock;

    [ObservableProperty]
    private bool _showRecentlyVisited;

    [ObservableProperty]
    private bool _showFrequentlyVisited;

    [ObservableProperty]
    private int _recentMaxItems;

    [ObservableProperty]
    private int _frequentMaxItems;

    [ObservableProperty]
    private SearchEngineKind _engine;

    [ObservableProperty]
    private string _customName = string.Empty;

    [ObservableProperty]
    private string _customUrlTemplate = string.Empty;

    [ObservableProperty]
    private string _customSuggestionsUrl = string.Empty;

    [ObservableProperty]
    private bool _suggestionsEnabled;

    [ObservableProperty]
    private bool _saveHistory;

    [ObservableProperty]
    private bool _preventCrossSiteTracking;

    [ObservableProperty]
    private PrivateTabIsolationMode _privateIsolation;

    [ObservableProperty]
    private bool _reopenClosedTabWithCtrlZ;

    [ObservableProperty]
    private bool _sleepInactiveTabs;

    [ObservableProperty]
    private int _autoCloseIdleMinutes;

    [ObservableProperty]
    private bool _openExternalLinksInCompactWindow;

    [ObservableProperty]
    private string? _validationError;

    public bool IsCustomEngine => Engine == SearchEngineKind.Custom;

    public bool IsImageWallpaper => WallpaperMode == WallpaperKind.Image;

    public bool HasWallpaperImage => !string.IsNullOrWhiteSpace(WallpaperImagePath);

    public string VersionText
    {
        get
        {
            var assembly = Assembly.GetExecutingAssembly();
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                var plus = informational.IndexOf('+');
                return "PrismBolt " + (plus > 0 ? informational[..plus] : informational);
            }

            return "PrismBolt " + (assembly.GetName().Version?.ToString(3) ?? "1.0.0");
        }
    }

    public string DataPath => _paths.DataRoot;

    public event EventHandler? Saved;

    public event EventHandler? Cancelled;

    public SettingsViewModel(SettingsService settings, ThemeService theme, AppPaths paths, FileLogger log)
    {
        _settings = settings;
        _paths = paths;
        _log = log;
        _draft = SettingsStore.Clone(settings.Current);
        FontOptions = theme.AvailableFonts;
        LoadFrom(_draft);
    }

    partial void OnEngineChanged(SearchEngineKind value) => OnPropertyChanged(nameof(IsCustomEngine));

    partial void OnWallpaperModeChanged(WallpaperKind value) => OnPropertyChanged(nameof(IsImageWallpaper));

    partial void OnWallpaperImagePathChanged(string value) => OnPropertyChanged(nameof(HasWallpaperImage));

    private void LoadFrom(AppSettings s)
    {
        Theme = s.Appearance.Theme;
        Backdrop = s.Appearance.Backdrop;
        AccentColor = s.Appearance.AccentColor;
        UiFont = s.Fonts.UiFont;

        TabPlacement = s.Layout.TabPlacement;
        SidebarWidth = s.Layout.SidebarWidth;
        SidebarCollapsed = s.Layout.SidebarCollapsed;

        WallpaperMode = s.Home.Wallpaper;
        WallpaperImagePath = s.Home.WallpaperImagePath;
        WallpaperColor = s.Home.WallpaperColor;
        ShowSearch = s.Home.ShowSearch;
        ShowClock = s.Home.ShowClock;
        ShowRecentlyVisited = s.Home.ShowRecentlyVisited;
        ShowFrequentlyVisited = s.Home.ShowFrequentlyVisited;
        RecentMaxItems = s.Home.RecentMaxItems;
        FrequentMaxItems = s.Home.FrequentMaxItems;

        Engine = s.Search.Engine;
        CustomName = s.Search.CustomName;
        CustomUrlTemplate = s.Search.CustomUrlTemplate;
        CustomSuggestionsUrl = s.Search.CustomSuggestionsUrl;
        SuggestionsEnabled = s.Search.SuggestionsEnabled;

        SaveHistory = s.Privacy.SaveHistory;
        PreventCrossSiteTracking = s.Privacy.PreventCrossSiteTracking;
        PrivateIsolation = s.Privacy.PrivateTabIsolation;

        ReopenClosedTabWithCtrlZ = s.Behavior.ReopenClosedTabWithCtrlZ;
        SleepInactiveTabs = s.Behavior.SleepInactiveTabs;
        AutoCloseIdleMinutes = MapIdleCloseMinutes(s.Behavior.AutoCloseIdleMinutes);
        OpenExternalLinksInCompactWindow = s.Behavior.OpenExternalLinksInCompactWindow;
    }

    private static int MapIdleCloseMinutes(int minutes)
    {
        if (minutes <= 0)
        {
            return 0;
        }

        var best = 0;
        var bestDelta = int.MaxValue;
        foreach (var value in IdleCloseValues)
        {
            var delta = Math.Abs(minutes - value);
            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = value;
            }
        }

        return best;
    }

    [RelayCommand]
    private void PickAccent(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            AccentColor = hex;
        }
    }

    [RelayCommand]
    private void PickWallpaperColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            WallpaperColor = hex;
        }
    }

    [RelayCommand]
    private void BrowseWallpaper()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a home wallpaper",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (!string.IsNullOrWhiteSpace(WallpaperImagePath) && File.Exists(WallpaperImagePath))
        {
            try
            {
                dialog.InitialDirectory = Path.GetDirectoryName(WallpaperImagePath);
            }
            catch
            {
            }
        }

        if (dialog.ShowDialog() == true)
        {
            WallpaperImagePath = dialog.FileName;
            WallpaperMode = WallpaperKind.Image;
            ValidationError = null;
        }
    }

    [RelayCommand]
    private void ClearWallpaperImage()
    {
        WallpaperImagePath = string.Empty;
        WallpaperMode = WallpaperKind.Solid;
    }

    [RelayCommand]
    private void ResetToDefaults()
    {
        ValidationError = null;
        var defaults = new AppSettings();
        defaults.Normalize();
        defaults.Fonts.UiFont = _draft.Fonts.UiFont;
        defaults.Appearance.Theme = ThemeMode.Dark;
        LoadFrom(defaults);
    }

    [RelayCommand]
    private void Save()
    {
        ValidationError = null;

        if (!TryNormalizeColor(AccentColor, out var accent))
        {
            ValidationError = "Accent color must be a hex value such as #FFFFFFFF.";
            return;
        }

        if (!TryNormalizeColor(WallpaperColor, out var wallpaper))
        {
            ValidationError = "Home background color must be a hex value such as #FF0B0B0C.";
            return;
        }

        if (WallpaperMode == WallpaperKind.Image
            && (string.IsNullOrWhiteSpace(WallpaperImagePath) || !File.Exists(WallpaperImagePath)))
        {
            ValidationError = "Choose an existing image file for the home wallpaper, or switch back to a solid color.";
            return;
        }

        var urlTemplate = CustomUrlTemplate?.Trim() ?? string.Empty;
        var suggestionsUrl = CustomSuggestionsUrl?.Trim() ?? string.Empty;
        if (Engine == SearchEngineKind.Custom)
        {
            if (!IsHttpUrlTemplate(urlTemplate))
            {
                ValidationError = "Custom search URL must start with http:// or https:// and include {query} or accept a query parameter.";
                return;
            }
        }

        if (!string.IsNullOrEmpty(suggestionsUrl) && !IsHttpUrlTemplate(suggestionsUrl))
        {
            ValidationError = "Suggestions URL must start with http:// or https://.";
            return;
        }

        var result = SettingsStore.Clone(_draft);

        result.Appearance.Theme = Theme;
        result.Appearance.Backdrop = Backdrop;
        result.Appearance.AccentColor = accent;

        result.Fonts.UiFont = string.IsNullOrWhiteSpace(UiFont) ? "Geist" : UiFont;

        result.Layout.TabPlacement = TabPlacement;
        result.Layout.SidebarWidth = SidebarWidth;
        result.Layout.SidebarCollapsed = SidebarCollapsed;

        result.Home.Wallpaper = WallpaperMode;
        result.Home.WallpaperImagePath = WallpaperImagePath?.Trim() ?? string.Empty;
        result.Home.WallpaperColor = wallpaper;
        result.Home.ShowSearch = ShowSearch;
        result.Home.ShowClock = ShowClock;
        result.Home.ShowRecentlyVisited = ShowRecentlyVisited;
        result.Home.ShowFrequentlyVisited = ShowFrequentlyVisited;
        result.Home.RecentMaxItems = RecentMaxItems;
        result.Home.FrequentMaxItems = FrequentMaxItems;

        result.Search.Engine = Engine;
        result.Search.CustomName = CustomName?.Trim() ?? string.Empty;
        result.Search.CustomUrlTemplate = urlTemplate;
        result.Search.CustomSuggestionsUrl = suggestionsUrl;
        result.Search.SuggestionsEnabled = SuggestionsEnabled;

        result.Privacy.SaveHistory = SaveHistory;
        result.Privacy.PreventCrossSiteTracking = PreventCrossSiteTracking;
        result.Privacy.PrivateTabIsolation = PrivateIsolation;

        result.Behavior.ReopenClosedTabWithCtrlZ = ReopenClosedTabWithCtrlZ;
        result.Behavior.SleepInactiveTabs = SleepInactiveTabs;
        result.Behavior.AutoCloseIdleMinutes = AutoCloseIdleMinutes;
        result.Behavior.OpenExternalLinksInCompactWindow = OpenExternalLinksInCompactWindow;

        result.Normalize();

        if (!_settings.Save(result))
        {
            ValidationError = "Settings could not be saved. Details are in the local log file.";
            return;
        }

        Saved?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel() => Cancelled?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(_paths.DataRoot);
            Process.Start(new ProcessStartInfo(_paths.DataRoot) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not open data folder: {ex.Message}");
        }
    }

    private static bool TryNormalizeColor(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        try
        {
            if (ColorConverter.ConvertFromString(input.Trim()) is Color color)
            {
                normalized = color.ToString(CultureInfo.InvariantCulture);
                return true;
            }
        }
        catch (FormatException)
        {
        }
        catch (NotSupportedException)
        {
        }

        return false;
    }

    private static bool IsHttpUrlTemplate(string template)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return false;
        }

        var probe = template.Replace("{query}", "test", StringComparison.Ordinal);
        return Uri.TryCreate(probe, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}

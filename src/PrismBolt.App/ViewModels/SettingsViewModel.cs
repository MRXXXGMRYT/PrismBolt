using System.Collections.ObjectModel;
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

public sealed partial class SiteShortcutRow : ObservableObject
{
    [ObservableProperty]
    private string _keyword = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _urlTemplate = string.Empty;

    public static SiteShortcutRow From(SiteShortcut shortcut) => new()
    {
        Keyword = shortcut.Keyword,
        Name = shortcut.Name,
        UrlTemplate = shortcut.UrlTemplate,
    };

    public SiteShortcut ToModel() => new()
    {
        Keyword = Keyword.Trim().TrimStart('!'),
        Name = Name.Trim(),
        UrlTemplate = UrlTemplate.Trim(),
    };
}

public sealed record AccentPreset(string Name, string Hex);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly AdBlockService _adBlock;
    private readonly ThemeService _themeService;
    private readonly AppPaths _paths;
    private readonly FileLogger _log;
    private readonly SyncService _sync;
    private readonly McpBridgeService _mcp;
    private readonly AppSettings _draft;

    private static readonly int[] VaultAutoLockValues = [1, 5, 15, 30, 60, 120, 240];
    private static readonly int[] SyncIntervalValues = [5, 15, 30, 60];

    public IReadOnlyList<SettingOption<int>> SyncIntervalOptions { get; } =
    [
        new(5, "Every 5 minutes"),
        new(15, "Every 15 minutes"),
        new(30, "Every 30 minutes"),
        new(60, "Every hour"),
    ];

    public IReadOnlyList<SettingOption<int>> VaultAutoLockOptions { get; } =
    [
        new(1, "1 minute"),
        new(5, "5 minutes"),
        new(15, "15 minutes"),
        new(30, "30 minutes"),
        new(60, "1 hour"),
        new(120, "2 hours"),
        new(240, "4 hours"),
    ];

    public IReadOnlyList<SettingOption<string>> TranslateLanguageOptions { get; } =
        TranslateUrl.Languages.Select(l => new SettingOption<string>(l.Code, l.Label)).ToList();

    public ObservableCollection<SiteShortcutRow> Shortcuts { get; } = new();

    public IReadOnlyList<SettingOption<ThemeMode>> ThemeOptions { get; } =
    [
        new(ThemeMode.Dark, "Dark"),
        new(ThemeMode.Light, "Light"),
        new(ThemeMode.System, "Follow system"),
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

    public ObservableCollection<string> FontOptions { get; }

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

    [ObservableProperty]
    private bool _adBlockEnabled;

    [ObservableProperty]
    private bool _isUpdatingAdBlock;

    [ObservableProperty]
    private string _adBlockUpdateMessage = string.Empty;

    [ObservableProperty]
    private bool _translateEnabled;

    [ObservableProperty]
    private string _translateLanguage = "en";

    [ObservableProperty]
    private bool _vaultRequireHelloOnUnlock;

    [ObservableProperty]
    private bool _vaultRequireHelloBeforeFill;

    [ObservableProperty]
    private bool _vaultSaveLoginPrompts;

    [ObservableProperty]
    private bool _vaultClearClipboardAfterCopy;

    [ObservableProperty]
    private int _vaultAutoLockMinutes = 15;

    [ObservableProperty]
    private string _syncFolderPath = string.Empty;

    [ObservableProperty]
    private bool _syncAutoSync;

    [ObservableProperty]
    private int _syncIntervalMinutes = 15;

    [ObservableProperty]
    private bool _syncOpenTabs = true;

    [ObservableProperty]
    private string _syncPassphrase = string.Empty;

    [ObservableProperty]
    private string _syncStatusText = string.Empty;

    [ObservableProperty]
    private string _syncMessage = string.Empty;

    [ObservableProperty]
    private bool _isSyncUnlocked;

    [ObservableProperty]
    private bool _isSyncing;

    [ObservableProperty]
    private bool _mcpEnabled = true;

    [ObservableProperty]
    private bool _mcpAllowWriteTools;

    [ObservableProperty]
    private string _mcpStatusText = string.Empty;

    [ObservableProperty]
    private string _mcpToolPolicyText = string.Empty;

    [ObservableProperty]
    private string _mcpConfigJson = string.Empty;

    [ObservableProperty]
    private string _mcpCopyMessage = string.Empty;

    public bool IsSyncLocked => !IsSyncUnlocked;

    public string AdBlockRuleSummary =>
        $"{_adBlock.NetworkRuleCount:N0} network and {_adBlock.CosmeticRuleCount:N0} cosmetic rules";

    public string AdBlockUpdatedLabel => _adBlock.LastUpdatedLabel;

    public string AdBlockStateLabel => _adBlock.IsReady ? "Lists loaded" : "Lists are still loading";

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

    /// <summary>Raised after a passphrase has been handed to the sync service so the view can clear it.</summary>
    public event EventHandler? PassphraseConsumed;

    public SettingsViewModel(
        SettingsService settings,
        AdBlockService adBlock,
        ThemeService theme,
        AppPaths paths,
        FileLogger log,
        SyncService sync,
        McpBridgeService mcp)
    {
        _settings = settings;
        _adBlock = adBlock;
        _themeService = theme;
        _paths = paths;
        _log = log;
        _sync = sync;
        _mcp = mcp;
        _draft = SettingsStore.Clone(settings.Current);
        FontOptions = new ObservableCollection<string>(theme.AvailableFonts);
        LoadFrom(_draft);

        _sync.StatusChanged += OnSyncStatusChanged;
        _mcp.StatusChanged += OnMcpStatusChanged;
        RefreshSyncStatus();
        RefreshMcpStatus();
    }

    /// <summary>Detaches from singleton services when the settings window closes.</summary>
    public void Detach()
    {
        _sync.StatusChanged -= OnSyncStatusChanged;
        _mcp.StatusChanged -= OnMcpStatusChanged;
    }

    partial void OnEngineChanged(SearchEngineKind value) => OnPropertyChanged(nameof(IsCustomEngine));

    partial void OnWallpaperModeChanged(WallpaperKind value) => OnPropertyChanged(nameof(IsImageWallpaper));

    partial void OnWallpaperImagePathChanged(string value) => OnPropertyChanged(nameof(HasWallpaperImage));

    partial void OnIsSyncingChanged(bool value) => SyncNowCommand.NotifyCanExecuteChanged();

    partial void OnIsSyncUnlockedChanged(bool value) => OnPropertyChanged(nameof(IsSyncLocked));

    private void LoadFrom(AppSettings s)
    {
        Theme = s.Appearance.Theme;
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

        AdBlockEnabled = s.AdBlock.Enabled;
        TranslateEnabled = s.Translate.Enabled;
        TranslateLanguage = string.IsNullOrWhiteSpace(s.Translate.PreferredLanguage)
            ? "en"
            : s.Translate.PreferredLanguage;

        VaultRequireHelloOnUnlock = s.Vault.RequireHelloOnUnlock;
        VaultRequireHelloBeforeFill = s.Vault.RequireHelloBeforeFill;
        VaultSaveLoginPrompts = s.Vault.SaveLoginPrompts;
        VaultClearClipboardAfterCopy = s.Vault.ClearClipboardAfterCopy;
        VaultAutoLockMinutes = MapVaultAutoLock(s.Vault.AutoLockMinutes);

        SyncFolderPath = s.Sync.FolderPath ?? string.Empty;
        SyncAutoSync = s.Sync.AutoSync;
        SyncIntervalMinutes = MapSyncInterval(s.Sync.IntervalMinutes);
        SyncOpenTabs = s.Sync.SyncOpenTabs;

        McpEnabled = s.Mcp.Enabled;
        McpAllowWriteTools = s.Mcp.AllowWriteTools;

        Shortcuts.Clear();
        foreach (var shortcut in s.Search.Shortcuts)
        {
            Shortcuts.Add(SiteShortcutRow.From(shortcut));
        }
    }

    private static int MapSyncInterval(int minutes)
    {
        var best = SyncIntervalValues[0];
        var bestDelta = int.MaxValue;
        foreach (var value in SyncIntervalValues)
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

    private static int MapVaultAutoLock(int minutes)
    {
        var best = VaultAutoLockValues[0];
        var bestDelta = int.MaxValue;
        foreach (var value in VaultAutoLockValues)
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

        result.AdBlock.Enabled = AdBlockEnabled;
        result.Translate.Enabled = TranslateEnabled;
        result.Translate.PreferredLanguage = TranslateUrl.TryNormalizeLanguage(TranslateLanguage, out var translateLanguage)
            ? translateLanguage
            : "en";

        result.Vault.RequireHelloOnUnlock = VaultRequireHelloOnUnlock;
        result.Vault.RequireHelloBeforeFill = VaultRequireHelloBeforeFill;
        result.Vault.SaveLoginPrompts = VaultSaveLoginPrompts;
        result.Vault.ClearClipboardAfterCopy = VaultClearClipboardAfterCopy;
        result.Vault.AutoLockMinutes = VaultAutoLockMinutes;

        var syncFolder = SyncFolderPath?.Trim() ?? string.Empty;
        if (SyncAutoSync && syncFolder.Length == 0)
        {
            ValidationError = "Choose a sync folder before turning on automatic sync.";
            return;
        }

        result.Sync.FolderPath = syncFolder;
        result.Sync.AutoSync = SyncAutoSync;
        result.Sync.IntervalMinutes = SyncIntervalMinutes;
        result.Sync.SyncOpenTabs = SyncOpenTabs;
        // SyncNow persists LastSyncUtc while this dialog is open; never clobber it.
        result.Sync.LastSyncUtc = _settings.Current.Sync.LastSyncUtc;

        result.Mcp.Enabled = McpEnabled;
        result.Mcp.AllowWriteTools = McpAllowWriteTools;

        var shortcuts = new List<SiteShortcut>();
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Shortcuts)
        {
            var shortcut = row.ToModel();
            if (shortcut.Keyword.Length == 0 && shortcut.UrlTemplate.Length == 0)
            {
                continue;
            }

            if (shortcut.Keyword.Length == 0)
            {
                ValidationError = "Every site shortcut needs a keyword.";
                return;
            }

            if (shortcut.Keyword.Contains(' ') || shortcut.Keyword.Contains('.') || shortcut.Keyword.Contains('/'))
            {
                ValidationError = $"The shortcut keyword \"{shortcut.Keyword}\" cannot contain spaces, dots, or slashes.";
                return;
            }

            if (!keywords.Add(shortcut.Keyword))
            {
                ValidationError = $"The shortcut keyword \"{shortcut.Keyword}\" is used more than once.";
                return;
            }

            if (!IsHttpUrlTemplate(shortcut.UrlTemplate))
            {
                ValidationError = $"The shortcut \"{shortcut.Keyword}\" needs an http:// or https:// URL template with {{query}}.";
                return;
            }

            if (!shortcut.UrlTemplate.Contains("{query}", StringComparison.Ordinal))
            {
                ValidationError = $"The shortcut \"{shortcut.Keyword}\" URL template must include {{query}}.";
                return;
            }

            shortcuts.Add(shortcut);
        }

        result.Search.Shortcuts = shortcuts;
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

    [RelayCommand]
    private void AddShortcut() => Shortcuts.Add(new SiteShortcutRow
    {
        Keyword = string.Empty,
        Name = string.Empty,
        UrlTemplate = "https://example.com/search?q={query}",
    });

    [RelayCommand]
    private void RemoveShortcut(SiteShortcutRow? row)
    {
        if (row is not null)
        {
            Shortcuts.Remove(row);
        }
    }

    [RelayCommand]
    private void ResetShortcuts()
    {
        Shortcuts.Clear();
        foreach (var shortcut in SiteShortcutDefaults.Create())
        {
            Shortcuts.Add(SiteShortcutRow.From(shortcut));
        }
    }

    [RelayCommand]
    private async Task UpdateAdBlockListsAsync()
    {
        if (IsUpdatingAdBlock)
        {
            return;
        }

        IsUpdatingAdBlock = true;
        ValidationError = null;
        AdBlockUpdateMessage = "Updating filter lists…";
        try
        {
            var result = await _adBlock.UpdateListsAsync().ConfigureAwait(true);
            AdBlockUpdateMessage = result.Message;
            if (!result.Success)
            {
                ValidationError = result.Message;
            }
        }
        finally
        {
            IsUpdatingAdBlock = false;
            OnPropertyChanged(nameof(AdBlockRuleSummary));
            OnPropertyChanged(nameof(AdBlockUpdatedLabel));
            OnPropertyChanged(nameof(AdBlockStateLabel));
        }
    }

    [RelayCommand]
    private void RefreshAdBlockStatus()
    {
        OnPropertyChanged(nameof(AdBlockRuleSummary));
        OnPropertyChanged(nameof(AdBlockUpdatedLabel));
        OnPropertyChanged(nameof(AdBlockStateLabel));
        AdBlockUpdateMessage = _adBlock.LastError.Length > 0
            ? _adBlock.LastError
            : AdBlockStateLabel;
    }

    // ----- Sync & MCP -----

    private bool CanSyncNow() => !IsSyncing;

    [RelayCommand]
    private void BrowseSyncFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose a sync folder",
            Multiselect = false,
        };

        if (!string.IsNullOrWhiteSpace(SyncFolderPath) && Directory.Exists(SyncFolderPath))
        {
            dialog.InitialDirectory = SyncFolderPath;
        }

        if (dialog.ShowDialog() == true)
        {
            SyncFolderPath = dialog.FolderName;
            SyncMessage = string.Empty;
        }
    }

    [RelayCommand]
    private void OpenSyncFolder()
    {
        var folder = SyncFolderPath?.Trim() ?? string.Empty;
        if (folder.Length == 0)
        {
            SyncMessage = "Choose a sync folder first.";
            return;
        }

        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SyncMessage = "The sync folder could not be opened: " + ex.Message;
        }
    }

    [RelayCommand]
    private void UnlockSync()
    {
        SyncMessage = string.Empty;
        var passphrase = SyncPassphrase;
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            SyncMessage = "Enter the sync passphrase first.";
            return;
        }

        try
        {
            _sync.Unlock(passphrase);
        }
        catch (ArgumentException ex)
        {
            SyncMessage = ex.Message;
            return;
        }

        SyncPassphrase = string.Empty;
        PassphraseConsumed?.Invoke(this, EventArgs.Empty);
        RefreshSyncStatus();
    }

    [RelayCommand]
    private void LockSync()
    {
        _sync.Lock();
        SyncPassphrase = string.Empty;
        SyncMessage = string.Empty;
        PassphraseConsumed?.Invoke(this, EventArgs.Empty);
        RefreshSyncStatus();
    }

    [RelayCommand(CanExecute = nameof(CanSyncNow))]
    private async Task SyncNowAsync()
    {
        SyncMessage = string.Empty;
        var passphrase = SyncPassphrase;
        if (!string.IsNullOrWhiteSpace(passphrase))
        {
            // Always honor a newly typed passphrase, even if the service previously believed it
            // was unlocked with another passphrase.
            try
            {
                _sync.Unlock(passphrase);
            }
            catch (ArgumentException ex)
            {
                SyncMessage = ex.Message;
                return;
            }

            SyncPassphrase = string.Empty;
            PassphraseConsumed?.Invoke(this, EventArgs.Empty);
        }

        if (!_sync.IsUnlocked)
        {
            SyncMessage = "Enter the sync passphrase and unlock first.";
            return;
        }

        if (string.IsNullOrWhiteSpace(SyncFolderPath))
        {
            SyncMessage = "Choose a sync folder first.";
            return;
        }

        // Persist the folder and sync options right away so a manual sync uses them even
        // if the dialog has not been saved yet. Other sections remain untouched.
        if (!PersistSyncSection())
        {
            SyncMessage = "Sync settings could not be saved.";
            return;
        }

        var outcome = await _sync.SyncNowAsync().ConfigureAwait(true);
        // Failures recorded in SyncService.LastMessage are already shown through SyncStatusText;
        // only surface SyncMessage for failures that the status line does not carry.
        SyncMessage = !outcome.Success
            && !string.Equals(outcome.Message, _sync.LastMessage, StringComparison.Ordinal)
                ? outcome.Message
                : string.Empty;
        RefreshSyncStatus();
    }

    [RelayCommand]
    private void CopyMcpConfig()
    {
        McpCopyMessage = string.Empty;
        var json = string.IsNullOrWhiteSpace(McpConfigJson) ? _mcp.BuildClientConfigJson() : McpConfigJson;
        try
        {
            System.Windows.Clipboard.SetText(json);
            McpCopyMessage = "Copied the MCP client configuration.";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            McpCopyMessage = "The clipboard is busy. Try copying again.";
        }
    }

    private bool PersistSyncSection()
    {
        var updated = _settings.CreateWorkingCopy();
        updated.Sync.FolderPath = SyncFolderPath?.Trim() ?? string.Empty;
        updated.Sync.AutoSync = SyncAutoSync;
        updated.Sync.IntervalMinutes = SyncIntervalMinutes;
        updated.Sync.SyncOpenTabs = SyncOpenTabs;
        return _settings.Save(updated);
    }

    private void OnSyncStatusChanged(object? sender, EventArgs e) => RunOnUiThread(RefreshSyncStatus);

    private void OnMcpStatusChanged(object? sender, EventArgs e) => RunOnUiThread(RefreshMcpStatus);

    private void RefreshSyncStatus()
    {
        SyncStatusText = _sync.StatusText;
        IsSyncing = _sync.IsSyncing;
        IsSyncUnlocked = _sync.IsUnlocked;
        OnPropertyChanged(nameof(IsSyncLocked));
        SyncNowCommand.NotifyCanExecuteChanged();
    }

    private void RefreshMcpStatus()
    {
        McpStatusText = _mcp.StatusText;
        McpToolPolicyText = _mcp.ToolPolicyText;
        McpConfigJson = _mcp.BuildClientConfigJson();
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _ = dispatcher.BeginInvoke(action);
    }

    [RelayCommand]
    private void AddCustomFont()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Install a font",
            Filter = "Font files (*.ttf;*.otf;*.ttc)|*.ttf;*.otf;*.ttc|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_paths.FontsDirectory);
            foreach (var path in dialog.FileNames)
            {
                var name = Path.GetFileName(path);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var target = Path.Combine(_paths.FontsDirectory, name);
                var index = 2;
                while (File.Exists(target)
                       && !string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    target = Path.Combine(
                        _paths.FontsDirectory,
                        $"{Path.GetFileNameWithoutExtension(name)} ({index}){Path.GetExtension(name)}");
                    index++;
                }

                if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(path, target, overwrite: true);
                }
            }

            RefreshFontOptions();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ValidationError = "The font could not be installed: " + ex.Message;
        }
    }

    [RelayCommand]
    private void RescanCustomFonts() => RefreshFontOptions();

    [RelayCommand]
    private void OpenFontsFolder()
    {
        try
        {
            Directory.CreateDirectory(_paths.FontsDirectory);
            Process.Start(new ProcessStartInfo(_paths.FontsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not open the fonts folder: {ex.Message}");
        }
    }

    private void RefreshFontOptions()
    {
        _themeService.RescanCustomFonts();
        var current = UiFont;
        FontOptions.Clear();
        foreach (var font in _themeService.AvailableFonts)
        {
            FontOptions.Add(font);
        }

        if (!string.IsNullOrWhiteSpace(current) && !FontOptions.Contains(current))
        {
            FontOptions.Add(current);
        }

        UiFont = current;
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

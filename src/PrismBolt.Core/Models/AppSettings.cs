namespace PrismBolt.Core.Models;

public enum ThemeMode
{
    Dark,
    Light,
    System,
}

public enum TabPlacement
{
    Side,
    Top,
}

public enum WindowBackdropMode
{
    Auto,
    Mica,
    Acrylic,
    Solid,
}

public enum WallpaperKind
{
    Solid,
    Image,
}

public enum SearchEngineKind
{
    Google,
    DuckDuckGo,
    Bing,
    Custom,
}

public enum PrivateTabIsolationMode
{
    SharedProfile,
    PerTabProfile,
}

/// <summary>
/// Root settings object persisted per profile as JSON.
/// </summary>
public sealed class AppSettings
{
    public AppearanceSettings Appearance { get; set; } = new();
    public LayoutSettings Layout { get; set; } = new();
    public HomeSettings Home { get; set; } = new();
    public SearchSettings Search { get; set; } = new();
    public PrivacySettings Privacy { get; set; } = new();
    public BehaviorSettings Behavior { get; set; } = new();
    public FontSettings Fonts { get; set; } = new();
    public SyncSettings Sync { get; set; } = new();
    public McpSettings Mcp { get; set; } = new();
    public VaultSettings Vault { get; set; } = new();

    public void Normalize()
    {
        Appearance ??= new AppearanceSettings();
        Layout ??= new LayoutSettings();
        Home ??= new HomeSettings();
        Search ??= new SearchSettings();
        Privacy ??= new PrivacySettings();
        Behavior ??= new BehaviorSettings();
        Fonts ??= new FontSettings();
        Sync ??= new SyncSettings();
        Mcp ??= new McpSettings();
        Vault ??= new VaultSettings();

        if (string.IsNullOrWhiteSpace(Appearance.AccentColor))
        {
            Appearance.AccentColor = "#FFFFFFFF";
        }

        Layout.SidebarWidth = Math.Clamp(Layout.SidebarWidth, 220, 420);
        Layout.ActiveSpaceId = string.IsNullOrWhiteSpace(Layout.ActiveSpaceId) ? "default" : Layout.ActiveSpaceId;
        Home.RecentMaxItems = Math.Clamp(Home.RecentMaxItems, 1, 24);
        Home.FrequentMaxItems = Math.Clamp(Home.FrequentMaxItems, 1, 24);
        Home.WallpaperImagePath ??= string.Empty;
        Home.WallpaperColor = string.IsNullOrWhiteSpace(Home.WallpaperColor) ? "#FF0B0B0C" : Home.WallpaperColor;

        Search.CustomName ??= string.Empty;
        Search.CustomUrlTemplate ??= string.Empty;
        Search.CustomSuggestionsUrl ??= string.Empty;

        Fonts.UiFont = string.IsNullOrWhiteSpace(Fonts.UiFont) ? "Geist" : Fonts.UiFont;

        Sync.FolderPath ??= string.Empty;
        Sync.IntervalMinutes = Math.Clamp(Sync.IntervalMinutes, 1, 1440);
        Behavior.AutoCloseIdleMinutes = Math.Max(0, Behavior.AutoCloseIdleMinutes);
        Vault.AutoLockMinutes = Math.Clamp(Vault.AutoLockMinutes, 1, 240);
    }
}

public sealed class AppearanceSettings
{
    public ThemeMode Theme { get; set; } = ThemeMode.Dark;
    public string AccentColor { get; set; } = "#FFFFFFFF";
    public WindowBackdropMode Backdrop { get; set; } = WindowBackdropMode.Auto;
}

public sealed class LayoutSettings
{
    public TabPlacement TabPlacement { get; set; } = TabPlacement.Side;
    public bool SidebarCollapsed { get; set; }
    public double SidebarWidth { get; set; } = 280;
    public string ActiveSpaceId { get; set; } = "default";
}

public sealed class HomeSettings
{
    public WallpaperKind Wallpaper { get; set; } = WallpaperKind.Solid;
    public string WallpaperColor { get; set; } = "#FF0B0B0C";
    public string WallpaperImagePath { get; set; } = string.Empty;
    public bool ShowSearch { get; set; } = true;
    public bool ShowClock { get; set; } = true;
    public bool ShowRecentlyVisited { get; set; } = true;
    public bool ShowFrequentlyVisited { get; set; } = true;
    public int RecentMaxItems { get; set; } = 6;
    public int FrequentMaxItems { get; set; } = 6;
}

public sealed class SearchSettings
{
    public SearchEngineKind Engine { get; set; } = SearchEngineKind.Google;
    public string CustomName { get; set; } = string.Empty;
    public string CustomUrlTemplate { get; set; } = string.Empty;
    public string CustomSuggestionsUrl { get; set; } = string.Empty;
    public bool SuggestionsEnabled { get; set; } = true;
}

public sealed class PrivacySettings
{
    public bool SaveHistory { get; set; } = true;
    public bool PreventCrossSiteTracking { get; set; } = true;

    /// <summary>
    /// Default: all private tabs share one ephemeral profile, which is wiped when the
    /// last private tab closes. PerTabProfile gives every private tab its own InPrivate profile.
    /// </summary>
    public PrivateTabIsolationMode PrivateTabIsolation { get; set; } = PrivateTabIsolationMode.SharedProfile;
}

public sealed class BehaviorSettings
{
    public bool ReopenClosedTabWithCtrlZ { get; set; } = true;

    /// <summary>0 disables automatic closing of idle tabs.</summary>
    public int AutoCloseIdleMinutes { get; set; }

    /// <summary>Lets background tabs be suspended by WebView2 after the sleep delay.</summary>
    public bool SleepInactiveTabs { get; set; } = true;

    public bool OpenExternalLinksInCompactWindow { get; set; } = true;
}

public sealed class FontSettings
{
    public string UiFont { get; set; } = "Geist";
    public List<string> CustomFonts { get; set; } = new();
}

public sealed class SyncSettings
{
    public string FolderPath { get; set; } = string.Empty;
    public bool AutoSync { get; set; }
    public int IntervalMinutes { get; set; } = 15;
    public string? LastSyncUtc { get; set; }
}

public sealed class McpSettings
{
    public bool Enabled { get; set; } = true;
    public bool AllowWriteTools { get; set; }
}

public sealed class VaultSettings
{
    public bool RequireHelloOnUnlock { get; set; } = true;
    public bool RequireHelloBeforeFill { get; set; } = true;
    public int AutoLockMinutes { get; set; } = 15;
}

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
    public AdBlockSettings AdBlock { get; set; } = new();
    public TranslateSettings Translate { get; set; } = new();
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
        AdBlock ??= new AdBlockSettings();
        Translate ??= new TranslateSettings();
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
        Search.Shortcuts ??= new List<SiteShortcut>();
        foreach (var shortcut in Search.Shortcuts)
        {
            shortcut.Keyword = shortcut.Keyword?.Trim().TrimStart('!') ?? string.Empty;
            shortcut.UrlTemplate = shortcut.UrlTemplate?.Trim() ?? string.Empty;
            shortcut.Name = shortcut.Name?.Trim() ?? string.Empty;
        }

        Search.Shortcuts.RemoveAll(s => string.IsNullOrWhiteSpace(s.Keyword) || string.IsNullOrWhiteSpace(s.UrlTemplate));

        Fonts.UiFont = string.IsNullOrWhiteSpace(Fonts.UiFont) ? "Geist" : Fonts.UiFont;
        Fonts.CustomFonts ??= new List<string>();

        AdBlock.LastUpdateUtc ??= string.Empty;

        Translate.PreferredLanguage = string.IsNullOrWhiteSpace(Translate.PreferredLanguage)
            ? "en"
            : Translate.PreferredLanguage.Trim();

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

    /// <summary>
    /// Keyword shortcuts, e.g. <c>w cats</c>. Templates use {query}; a leading ! on a
    /// keyword is optional in the address bar.
    /// </summary>
    public List<SiteShortcut> Shortcuts { get; set; } = SiteShortcutDefaults.Create();
}

public sealed class SiteShortcut
{
    public string Keyword { get; set; } = string.Empty;
    public string UrlTemplate { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public static class SiteShortcutDefaults
{
    public static List<SiteShortcut> Create() =>
    [
        new() { Keyword = "w", Name = "Wikipedia", UrlTemplate = "https://en.wikipedia.org/w/index.php?search={query}" },
        new() { Keyword = "gh", Name = "GitHub", UrlTemplate = "https://github.com/search?q={query}" },
        new() { Keyword = "yt", Name = "YouTube", UrlTemplate = "https://www.youtube.com/results?search_query={query}" },
        new() { Keyword = "mdn", Name = "MDN", UrlTemplate = "https://developer.mozilla.org/en-US/search?q={query}" },
        new() { Keyword = "so", Name = "Stack Overflow", UrlTemplate = "https://stackoverflow.com/search?q={query}" },
    ];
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

public sealed class AdBlockSettings
{
    /// <summary>Global ad-blocking switch; can be overridden per site.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>ISO 8601 timestamp of the last successful filter-list download.</summary>
    public string LastUpdateUtc { get; set; } = string.Empty;
}

public sealed class TranslateSettings
{
    /// <summary>
    /// Translation is opt-in because the page URL is sent to Google when enabled.
    /// </summary>
    public bool Enabled { get; set; }

    public string PreferredLanguage { get; set; } = "en";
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
    public bool SaveLoginPrompts { get; set; } = true;
    public bool ClearClipboardAfterCopy { get; set; } = true;
}

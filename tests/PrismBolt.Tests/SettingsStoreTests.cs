using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _directory;

    public SettingsStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PrismBoltSettingsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    private string SettingsPath => Path.Combine(_directory, "settings.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void Load_MissingFile_ReturnsNormalizedDefaults()
    {
        var settings = SettingsStore.Load(SettingsPath);

        Assert.Equal(ThemeMode.Dark, settings.Appearance.Theme);
        Assert.Equal("#FFFFFFFF", settings.Appearance.AccentColor);
        Assert.Equal(TabPlacement.Side, settings.Layout.TabPlacement);
        Assert.Equal(280d, settings.Layout.SidebarWidth);
        Assert.Equal("Geist", settings.Fonts.UiFont);
        Assert.True(settings.Privacy.SaveHistory);
        Assert.True(settings.Privacy.PreventCrossSiteTracking);
        Assert.True(settings.Mcp.Enabled);
        Assert.False(settings.Mcp.AllowWriteTools);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsAllSections()
    {
        var settings = new AppSettings();
        settings.Appearance.Theme = ThemeMode.Light;
        settings.Appearance.AccentColor = "#FF3366FF";
        settings.Appearance.Backdrop = WindowBackdropMode.Solid;
        settings.Layout.TabPlacement = TabPlacement.Top;
        settings.Layout.SidebarCollapsed = true;
        settings.Layout.SidebarWidth = 320;
        settings.Home.Wallpaper = WallpaperKind.Image;
        settings.Home.WallpaperColor = "#FF123456";
        settings.Home.WallpaperImagePath = @"C:\wallpapers\hero.png";
        settings.Home.ShowSearch = false;
        settings.Home.ShowClock = false;
        settings.Home.ShowRecentlyVisited = false;
        settings.Home.ShowFrequentlyVisited = false;
        settings.Home.RecentMaxItems = 12;
        settings.Home.FrequentMaxItems = 8;
        settings.Search.Engine = SearchEngineKind.DuckDuckGo;
        settings.Search.CustomName = "Test";
        settings.Search.CustomUrlTemplate = "https://example.com/search?q={query}";
        settings.Search.CustomSuggestionsUrl = "https://example.com/suggest?q={query}";
        settings.Search.SuggestionsEnabled = false;
        settings.Privacy.SaveHistory = false;
        settings.Privacy.PreventCrossSiteTracking = false;
        settings.Privacy.PrivateTabIsolation = PrivateTabIsolationMode.PerTabProfile;
        settings.Behavior.ReopenClosedTabWithCtrlZ = false;
        settings.Behavior.AutoCloseIdleMinutes = 45;
        settings.Behavior.OpenExternalLinksInCompactWindow = false;
        settings.Fonts.UiFont = "Inter";
        settings.Fonts.CustomFonts.Add("Minecraft");
        settings.Sync.FolderPath = @"C:\sync";
        settings.Sync.AutoSync = true;
        settings.Sync.IntervalMinutes = 60;
        settings.Sync.LastSyncUtc = "2026-12-15T00:00:00Z";
        settings.Mcp.AllowWriteTools = true;
        settings.Vault.RequireHelloOnUnlock = false;
        settings.Vault.RequireHelloBeforeFill = false;
        settings.Vault.AutoLockMinutes = 30;

        SettingsStore.Save(SettingsPath, settings);
        var loaded = SettingsStore.Load(SettingsPath);

        Assert.Equal(ThemeMode.Light, loaded.Appearance.Theme);
        Assert.Equal("#FF3366FF", loaded.Appearance.AccentColor);
        Assert.Equal(WindowBackdropMode.Solid, loaded.Appearance.Backdrop);
        Assert.Equal(TabPlacement.Top, loaded.Layout.TabPlacement);
        Assert.True(loaded.Layout.SidebarCollapsed);
        Assert.Equal(320d, loaded.Layout.SidebarWidth);
        Assert.Equal(WallpaperKind.Image, loaded.Home.Wallpaper);
        Assert.Equal("#FF123456", loaded.Home.WallpaperColor);
        Assert.Equal(@"C:\wallpapers\hero.png", loaded.Home.WallpaperImagePath);
        Assert.False(loaded.Home.ShowSearch);
        Assert.False(loaded.Home.ShowClock);
        Assert.False(loaded.Home.ShowRecentlyVisited);
        Assert.False(loaded.Home.ShowFrequentlyVisited);
        Assert.Equal(12, loaded.Home.RecentMaxItems);
        Assert.Equal(8, loaded.Home.FrequentMaxItems);
        Assert.Equal(SearchEngineKind.DuckDuckGo, loaded.Search.Engine);
        Assert.Equal("Test", loaded.Search.CustomName);
        Assert.Equal("https://example.com/search?q={query}", loaded.Search.CustomUrlTemplate);
        Assert.Equal("https://example.com/suggest?q={query}", loaded.Search.CustomSuggestionsUrl);
        Assert.False(loaded.Search.SuggestionsEnabled);
        Assert.False(loaded.Privacy.SaveHistory);
        Assert.False(loaded.Privacy.PreventCrossSiteTracking);
        Assert.Equal(PrivateTabIsolationMode.PerTabProfile, loaded.Privacy.PrivateTabIsolation);
        Assert.False(loaded.Behavior.ReopenClosedTabWithCtrlZ);
        Assert.Equal(45, loaded.Behavior.AutoCloseIdleMinutes);
        Assert.False(loaded.Behavior.OpenExternalLinksInCompactWindow);
        Assert.Equal("Inter", loaded.Fonts.UiFont);
        Assert.Equal("Minecraft", Assert.Single(loaded.Fonts.CustomFonts));
        Assert.Equal(@"C:\sync", loaded.Sync.FolderPath);
        Assert.True(loaded.Sync.AutoSync);
        Assert.Equal(60, loaded.Sync.IntervalMinutes);
        Assert.Equal("2026-12-15T00:00:00Z", loaded.Sync.LastSyncUtc);
        Assert.True(loaded.Mcp.AllowWriteTools);
        Assert.False(loaded.Vault.RequireHelloOnUnlock);
        Assert.False(loaded.Vault.RequireHelloBeforeFill);
        Assert.Equal(30, loaded.Vault.AutoLockMinutes);
    }

    [Fact]
    public void Save_CreatesMissingDirectories_AndRemovesTempFile()
    {
        var nested = Path.Combine(_directory, "a", "b", "settings.json");

        SettingsStore.Save(nested, new AppSettings());

        Assert.True(File.Exists(nested));
        Assert.False(File.Exists(nested + ".tmp"));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{ \"appearance\": { \"theme\": \"Banana\" } }")]
    public void Load_InvalidJsonOrEnum_ReturnsDefaults(string json)
    {
        File.WriteAllText(SettingsPath, json);

        var settings = SettingsStore.Load(SettingsPath);

        Assert.Equal(ThemeMode.Dark, settings.Appearance.Theme);
        Assert.Equal(280d, settings.Layout.SidebarWidth);
    }

    [Fact]
    public void Deserialize_AllowsCommentsAndTrailingCommas()
    {
        var settings = SettingsStore.Deserialize("""
            {
              // layout width
              "layout": { "sidebarWidth": 300, },
            }
            """);

        Assert.Equal(300d, settings.Layout.SidebarWidth);
    }

    [Fact]
    public void Deserialize_NullSections_AreRepaired()
    {
        var settings = SettingsStore.Deserialize(
            """{"appearance":null,"layout":null,"home":null,"search":null,"privacy":null,"behavior":null,"fonts":null,"sync":null,"mcp":null,"vault":null}""");

        Assert.NotNull(settings.Appearance);
        Assert.NotNull(settings.Layout);
        Assert.NotNull(settings.Home);
        Assert.NotNull(settings.Search);
        Assert.NotNull(settings.Privacy);
        Assert.NotNull(settings.Behavior);
        Assert.NotNull(settings.Fonts);
        Assert.NotNull(settings.Sync);
        Assert.NotNull(settings.Mcp);
        Assert.NotNull(settings.Vault);
        Assert.Equal(280d, settings.Layout.SidebarWidth);
        Assert.Equal("#FFFFFFFF", settings.Appearance.AccentColor);
        Assert.Equal("Geist", settings.Fonts.UiFont);
    }

    [Fact]
    public void Deserialize_ClampsOutOfRangeValues()
    {
        var settings = SettingsStore.Deserialize("""
            {
              "layout": { "sidebarWidth": 100 },
              "home": { "recentMaxItems": 0, "frequentMaxItems": 100 },
              "sync": { "intervalMinutes": 0 },
              "behavior": { "autoCloseIdleMinutes": -5 },
              "vault": { "autoLockMinutes": 500 },
              "fonts": { "uiFont": "" },
              "appearance": { "accentColor": "" }
            }
            """);

        Assert.Equal(220d, settings.Layout.SidebarWidth);
        Assert.Equal(1, settings.Home.RecentMaxItems);
        Assert.Equal(24, settings.Home.FrequentMaxItems);
        Assert.Equal(1, settings.Sync.IntervalMinutes);
        Assert.Equal(0, settings.Behavior.AutoCloseIdleMinutes);
        Assert.Equal(240, settings.Vault.AutoLockMinutes);
        Assert.Equal("Geist", settings.Fonts.UiFont);
        Assert.Equal("#FFFFFFFF", settings.Appearance.AccentColor);

        var high = SettingsStore.Deserialize("""{"layout":{"sidebarWidth":999},"sync":{"intervalMinutes":9999}}""");
        Assert.Equal(420d, high.Layout.SidebarWidth);
        Assert.Equal(1440, high.Sync.IntervalMinutes);
    }

    [Fact]
    public void Clone_IsDeepCopy()
    {
        var original = new AppSettings();
        original.Appearance.Theme = ThemeMode.Dark;
        original.Home.WallpaperColor = "#FF0B0B0C";
        original.Fonts.CustomFonts.Add("Alpha");

        var clone = SettingsStore.Clone(original);
        clone.Appearance.Theme = ThemeMode.Light;
        clone.Home.WallpaperColor = "#FF00FF00";
        clone.Fonts.CustomFonts.Add("Beta");

        Assert.Equal(ThemeMode.Dark, original.Appearance.Theme);
        Assert.Equal("#FF0B0B0C", original.Home.WallpaperColor);
        Assert.Equal("Alpha", Assert.Single(original.Fonts.CustomFonts));
        Assert.Equal(2, clone.Fonts.CustomFonts.Count);
        Assert.NotSame(original.Home, clone.Home);
    }
}

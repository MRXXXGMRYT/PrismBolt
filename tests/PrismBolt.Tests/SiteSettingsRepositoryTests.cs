using PrismBolt.Core.Models;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class SiteSettingsRepositoryTests
{
    [Fact]
    public async Task KeepAwake_UpsertAndListOrigins()
    {
        using var db = new TestDatabase();
        var repo = new SiteSettingsRepository(db.Database);

        Assert.Null(await repo.GetAsync("https://example.com"));
        Assert.False(await repo.GetKeepAwakeAsync("https://example.com"));
        Assert.Empty(await repo.ListKeepAwakeOriginsAsync());

        await repo.SetKeepAwakeAsync("HTTPS://Example.com", true);
        Assert.True(await repo.GetKeepAwakeAsync("https://example.com"));
        var settings = await repo.GetAsync("https://example.com");
        Assert.NotNull(settings);
        Assert.True(settings!.KeepAwake);
        Assert.Equal(1.0, settings.ZoomFactor);
        Assert.Equal("https://example.com", settings.Origin);

        await repo.SetKeepAwakeAsync("https://other.test", true);
        Assert.Equal(["https://example.com", "https://other.test"], await repo.ListKeepAwakeOriginsAsync());

        await repo.SetKeepAwakeAsync("https://example.com", false);
        Assert.False(await repo.GetKeepAwakeAsync("https://example.com"));
        Assert.Equal(["https://other.test"], await repo.ListKeepAwakeOriginsAsync());
    }

    [Fact]
    public async Task SetKeepAwake_BlankOriginThrows()
    {
        using var db = new TestDatabase();
        var repo = new SiteSettingsRepository(db.Database);

        await Assert.ThrowsAsync<ArgumentException>(() => repo.SetKeepAwakeAsync(" ", true));
    }

    [Fact]
    public async Task Save_RoundTripsEveryField()
    {
        using var db = new TestDatabase();
        var repo = new SiteSettingsRepository(db.Database);

        await repo.SaveAsync(new SiteSettings
        {
            Origin = "HTTPS://Example.com",
            ZoomFactor = 1.25,
            CustomCss = "body { background: black; }",
            DarkMode = true,
            KeepAwake = true,
            TranslateLanguage = "es",
            HiddenSelectors = ".ads, #promo",
            AdBlockEnabled = false,
        });

        var stored = await repo.GetAsync("https://example.com");
        Assert.NotNull(stored);
        Assert.Equal("https://example.com", stored!.Origin);
        Assert.Equal(1.25, stored.ZoomFactor);
        Assert.Equal("body { background: black; }", stored.CustomCss);
        Assert.True(stored.DarkMode);
        Assert.True(stored.KeepAwake);
        Assert.Equal("es", stored.TranslateLanguage);
        Assert.Equal(".ads, #promo", stored.HiddenSelectors);
        Assert.False(stored.AdBlockEnabled);
    }

    [Fact]
    public async Task Save_UpsertsAndClampsZoom()
    {
        using var db = new TestDatabase();
        var repo = new SiteSettingsRepository(db.Database);

        await repo.SaveAsync(new SiteSettings { Origin = "https://example.com", ZoomFactor = 99 });
        var stored = await repo.GetAsync("https://example.com");
        Assert.Equal(5.0, stored!.ZoomFactor);

        await repo.SaveAsync(new SiteSettings
        {
            Origin = "https://example.com",
            ZoomFactor = 0.1,
            AdBlockEnabled = false,
            TranslateLanguage = "fr",
        });

        stored = await repo.GetAsync("https://example.com");
        Assert.Equal(0.25, stored!.ZoomFactor);
        Assert.False(stored.AdBlockEnabled);
        Assert.Equal("fr", stored.TranslateLanguage);

        Assert.Single(await repo.ListAsync());
    }

    [Fact]
    public async Task Save_DefaultAdBlockEnabledIsTrue()
    {
        using var db = new TestDatabase();
        var repo = new SiteSettingsRepository(db.Database);

        await repo.SaveAsync(new SiteSettings { Origin = "https://example.com" });

        var stored = await repo.GetAsync("https://example.com");
        Assert.True(stored!.AdBlockEnabled);
    }

    [Fact]
    public async Task Save_BlankOriginThrows()
    {
        using var db = new TestDatabase();
        var repo = new SiteSettingsRepository(db.Database);

        await Assert.ThrowsAsync<ArgumentException>(() => repo.SaveAsync(new SiteSettings { Origin = " " }));
    }

    [Fact]
    public async Task Delete_RemovesOnlyTargetOrigin()
    {
        using var db = new TestDatabase();
        var repo = new SiteSettingsRepository(db.Database);

        await repo.SaveAsync(new SiteSettings { Origin = "https://a.test" });
        await repo.SaveAsync(new SiteSettings { Origin = "https://b.test" });

        await repo.DeleteAsync("HTTPS://A.TEST");
        await repo.DeleteAsync(" ");

        Assert.Null(await repo.GetAsync("https://a.test"));
        Assert.NotNull(await repo.GetAsync("https://b.test"));
        Assert.Single(await repo.ListAsync());
    }

    [Fact]
    public async Task List_IsOrderedByOrigin()
    {
        using var db = new TestDatabase();
        var repo = new SiteSettingsRepository(db.Database);

        await repo.SaveAsync(new SiteSettings { Origin = "https://z.test" });
        await repo.SaveAsync(new SiteSettings { Origin = "https://a.test" });

        Assert.Equal(["https://a.test", "https://z.test"], (await repo.ListAsync()).Select(s => s.Origin));
    }
}

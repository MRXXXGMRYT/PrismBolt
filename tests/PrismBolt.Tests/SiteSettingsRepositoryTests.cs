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
}

using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class ClosedTabRepositoryTests
{
    private static DateTimeOffset At(int minutes) =>
        DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000 + (minutes * 60_000L));

    [Fact]
    public async Task Pop_ReturnsLatestClosedFirst()
    {
        using var db = new TestDatabase();
        var repo = new ClosedTabRepository(db.Database);
        await repo.PushAsync("https://a.test/", "A", 0, At(0));
        await repo.PushAsync("https://b.test/", "B", 1, At(1));

        var latest = await repo.PopLatestAsync();
        var older = await repo.PopLatestAsync();

        Assert.NotNull(latest);
        Assert.Equal("https://b.test/", latest!.Url);
        Assert.Equal("B", latest.Title);
        Assert.Equal(1, latest.Position);
        Assert.Equal(At(1).ToUnixTimeMilliseconds(), latest.ClosedAt.ToUnixTimeMilliseconds());
        Assert.NotNull(older);
        Assert.Equal("https://a.test/", older!.Url);
        Assert.Null(await repo.PopLatestAsync());
    }

    [Fact]
    public async Task Push_ClampsNegativePosition()
    {
        using var db = new TestDatabase();
        var repo = new ClosedTabRepository(db.Database);
        await repo.PushAsync("https://a.test/", "A", -3, At(0));

        var entry = await repo.PopLatestAsync();

        Assert.NotNull(entry);
        Assert.Equal(0, entry!.Position);
    }

    [Fact]
    public async Task Push_NullTitle_StoresEmptyTitle()
    {
        using var db = new TestDatabase();
        var repo = new ClosedTabRepository(db.Database);
        await repo.PushAsync("https://a.test/", null!, 0, At(0));

        var entry = await repo.PopLatestAsync();

        Assert.NotNull(entry);
        Assert.Equal(string.Empty, entry!.Title);
    }

    [Fact]
    public async Task Push_TrimsOldestEntriesBeyondMaximum()
    {
        using var db = new TestDatabase();
        var repo = new ClosedTabRepository(db.Database);
        for (var i = 0; i < 5; i++)
        {
            await repo.PushAsync($"https://site{i}.test/", $"Site {i}", i, At(i), maxEntries: 3);
        }

        Assert.Equal(3, await repo.CountAsync());
        var recent = await repo.GetRecentAsync(10);
        Assert.Equal(
            new[] { "https://site4.test/", "https://site3.test/", "https://site2.test/" },
            recent.Select(entry => entry.Url).ToArray());
    }

    [Fact]
    public async Task Push_PersistsAcrossDatabaseReopen()
    {
        using var db = new TestDatabase();
        var repo = new ClosedTabRepository(db.Database);
        await repo.PushAsync("https://a.test/", "A", 2, At(0));

        var reopened = db.Reopen();
        var repo2 = new ClosedTabRepository(reopened);
        var entry = await repo2.PopLatestAsync();

        Assert.NotNull(entry);
        Assert.Equal("https://a.test/", entry!.Url);
        Assert.Equal("A", entry.Title);
        Assert.Equal(2, entry.Position);
    }

    [Fact]
    public async Task GetRecent_LimitZero_ReturnsEmpty()
    {
        using var db = new TestDatabase();
        var repo = new ClosedTabRepository(db.Database);
        await repo.PushAsync("https://a.test/", "A", 0, At(0));

        Assert.Empty(await repo.GetRecentAsync(0));
    }

    [Fact]
    public async Task Clear_RemovesAllEntries()
    {
        using var db = new TestDatabase();
        var repo = new ClosedTabRepository(db.Database);
        await repo.PushAsync("https://a.test/", "A", 0, At(0));
        await repo.PushAsync("https://b.test/", "B", 1, At(1));

        await repo.ClearAsync();

        Assert.Equal(0, await repo.CountAsync());
        Assert.Null(await repo.PopLatestAsync());
    }
}

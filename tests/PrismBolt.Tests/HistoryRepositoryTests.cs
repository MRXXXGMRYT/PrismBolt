using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class HistoryRepositoryTests
{
    private static DateTimeOffset At(int minutes) =>
        DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000 + (minutes * 60_000L));

    [Fact]
    public async Task RecordVisit_ThenCount_ReturnsRecordedRows()
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);

        await repo.RecordVisitAsync("https://example.com/", "Example", At(0));
        await repo.RecordVisitAsync("https://example.com/", "Example again", At(1));

        Assert.Equal(2, await repo.CountAsync());
    }

    [Fact]
    public async Task Recent_DeduplicatesByUrl_KeepsLatestTimestampAndNewestNonEmptyTitle()
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);
        await repo.RecordVisitAsync("https://a.test/", "A1", At(0));
        await repo.RecordVisitAsync("https://b.test/", "B", At(1));
        await repo.RecordVisitAsync("https://a.test/", "", At(2));

        var recent = await repo.GetRecentAsync(10);

        Assert.Equal(2, recent.Count);
        Assert.Equal("https://a.test/", recent[0].Url);
        Assert.Equal("A1", recent[0].Title);
        Assert.Equal(At(2).ToUnixTimeMilliseconds(), recent[0].LastVisitedAt.ToUnixTimeMilliseconds());
        Assert.Equal("https://b.test/", recent[1].Url);
        Assert.Equal("B", recent[1].Title);
    }

    [Fact]
    public async Task Frequent_OrdersByVisitCountThenRecency()
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);
        await repo.RecordVisitAsync("https://a.test/", "A1", At(0));
        await repo.RecordVisitAsync("https://a.test/", "A2", At(1));
        await repo.RecordVisitAsync("https://b.test/", "B1", At(2));
        await repo.RecordVisitAsync("https://b.test/", "B2", At(3));
        await repo.RecordVisitAsync("https://b.test/", "B3", At(4));

        var frequent = await repo.GetFrequentAsync(10);

        Assert.Equal(2, frequent.Count);
        Assert.Equal("https://b.test/", frequent[0].Url);
        Assert.Equal(3, frequent[0].VisitCount);
        Assert.Equal("B3", frequent[0].Title);
        Assert.Equal(At(4).ToUnixTimeMilliseconds(), frequent[0].LastVisitedAt.ToUnixTimeMilliseconds());
        Assert.Equal("https://a.test/", frequent[1].Url);
        Assert.Equal(2, frequent[1].VisitCount);
    }

    [Fact]
    public async Task UpdateTitle_UpdatesOnlyLatestRow()
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);
        await repo.RecordVisitAsync("https://a.test/", "Old", At(0));
        await repo.RecordVisitAsync("https://a.test/", "", At(1));

        await repo.UpdateTitleAsync("https://a.test/", "New");

        var recent = await repo.GetRecentAsync(10);
        Assert.Equal("New", Assert.Single(recent).Title);

        var all = await repo.SearchAsync(null);
        Assert.Equal(2, all.Count);
        Assert.Equal("New", all[0].Title);
        Assert.Equal("Old", all[1].Title);
    }

    [Fact]
    public async Task Search_MatchesUrlOrTitle()
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);
        await repo.RecordVisitAsync("https://a.test/", "Alpha", At(0));
        await repo.RecordVisitAsync("https://b.test/", "Beta", At(1));

        var byTitle = await repo.SearchAsync("alph");
        Assert.Equal("https://a.test/", Assert.Single(byTitle).Url);

        var byUrl = await repo.SearchAsync("b.test");
        Assert.Equal("Beta", Assert.Single(byUrl).Title);
    }

    [Fact]
    public async Task Search_EscapesLikeWildcards()
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);
        await repo.RecordVisitAsync("https://x.test/100", "100% done", At(0));
        await repo.RecordVisitAsync("https://x.test/plain", "plain", At(1));
        await repo.RecordVisitAsync("https://x.test/a_b", "a_b", At(2));
        await repo.RecordVisitAsync("https://x.test/axb", "axb", At(3));

        var percent = await repo.SearchAsync("%");
        Assert.Equal("100% done", Assert.Single(percent).Title);

        var underscore = await repo.SearchAsync("_");
        Assert.Equal("a_b", Assert.Single(underscore).Title);
    }

    [Fact]
    public async Task Search_BlankQuery_ReturnsEverythingNewestFirst()
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);
        await repo.RecordVisitAsync("https://x.test/0", "Zero", At(0));
        await repo.RecordVisitAsync("https://x.test/1", "One", At(1));
        await repo.RecordVisitAsync("https://x.test/2", "Two", At(2));

        var all = await repo.SearchAsync("   ", 2);

        Assert.Equal(2, all.Count);
        Assert.Equal("https://x.test/2", all[0].Url);
        Assert.Equal("https://x.test/1", all[1].Url);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task QueryLimits_ZeroOrNegative_ReturnEmpty(int limit)
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);
        await repo.RecordVisitAsync("https://a.test/", "A", At(0));

        Assert.Empty(await repo.GetRecentAsync(limit));
        Assert.Empty(await repo.GetFrequentAsync(limit));
        Assert.Empty(await repo.SearchAsync(null, limit));
    }

    [Fact]
    public async Task Clear_RemovesAllRows()
    {
        using var db = new TestDatabase();
        var repo = new HistoryRepository(db.Database);
        await repo.RecordVisitAsync("https://a.test/", "A", At(0));
        await repo.RecordVisitAsync("https://b.test/", "B", At(1));

        await repo.ClearAsync();

        Assert.Equal(0, await repo.CountAsync());
        Assert.Empty(await repo.GetRecentAsync(10));
        Assert.Empty(await repo.GetFrequentAsync(10));
        Assert.Empty(await repo.SearchAsync(null));
    }
}

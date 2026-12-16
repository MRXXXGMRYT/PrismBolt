using PrismBolt.Core.Models;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class PinRepositoryTests
{
    private static FeedEntry Entry(string name, string url, int day = 1) =>
        new(name, url, DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000 + day * 86_400_000));

    [Fact]
    public async Task CreateLinksAndFolders_ListsInOrderWithHierarchy()
    {
        using var db = new TestDatabase();
        var repo = new PinRepository(db.Database);

        var link = await repo.CreateLinkAsync("default", null, "Example", " https://example.com/ ");
        var folder = await repo.CreateFolderAsync("default", null, "Docs");
        var nested = await repo.CreateLinkAsync("default", folder.Id, "Nested", "https://nested.test/");
        var feed = await repo.CreateFolderAsync("default", null, "Feed", PinnedItemKind.LiveFeed, "https://feed.test/rss");

        Assert.Equal("https://example.com/", link.Url);
        Assert.Equal(0, link.Position);
        Assert.Equal(1, folder.Position);
        Assert.Equal(2, feed.Position);
        Assert.Equal(folder.Id, nested.ParentId);
        Assert.Equal(0, nested.Position);
        Assert.Equal(PinnedItemKind.LiveFeed, feed.Kind);

        var items = await repo.ListBySpaceAsync("default");
        Assert.Equal(4, items.Count);
        Assert.Equal(link.Id, items.Single(i => i.Title == "Example").Id);
        Assert.Equal(folder.Id, items.Single(i => i.Title == "Docs").Id);
        Assert.Equal(feed.Id, items.Single(i => i.Title == "Feed").Id);
        Assert.Equal(folder.Id, items.Single(i => i.Title == "Nested").ParentId);
        Assert.Equal(0, link.UnreadCount);
    }

    [Fact]
    public async Task ParentValidation_RejectsMissingOrNonFolderParents()
    {
        using var db = new TestDatabase();
        var repo = new PinRepository(db.Database);
        var link = await repo.CreateLinkAsync("default", null, "Example", "https://example.com/");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.CreateLinkAsync("default", link.Id, "Child", "https://child.test/"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.CreateLinkAsync("default", 9999, "Child", "https://child.test/"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            repo.CreateFolderAsync("default", null, "Feed", PinnedItemKind.LiveFeed));
    }

    [Fact]
    public async Task UpdateAndDelete_Work()
    {
        using var db = new TestDatabase();
        var repo = new PinRepository(db.Database);
        var link = await repo.CreateLinkAsync("default", null, "Old", "https://old.test/");

        link.Title = "New";
        link.Url = "https://new.test/";
        link.Position = 3;
        Assert.True(await repo.UpdateAsync(link));

        var updated = await repo.GetAsync(link.Id);
        Assert.NotNull(updated);
        Assert.Equal("New", updated!.Title);
        Assert.Equal("https://new.test/", updated.Url);
        Assert.Equal(3, updated.Position);

        Assert.True(await repo.DeleteAsync(link.Id));
        Assert.Null(await repo.GetAsync(link.Id));
    }

    [Fact]
    public async Task RefreshLiveFeed_MergesEntriesAndPreservesReadState()
    {
        using var db = new TestDatabase();
        var repo = new PinRepository(db.Database);
        var feed = await repo.CreateFolderAsync("default", null, "News", PinnedItemKind.LiveFeed, "https://news.test/rss");
        var checkedAt = DateTimeOffset.Parse("2024-05-01T10:00:00Z");

        var added = await repo.RefreshLiveFeedAsync(feed.Id, [Entry("A", "https://news.test/a"), Entry("B", "https://news.test/b")], checkedAt);
        Assert.Equal(2, added);

        var afterFirst = await repo.GetAsync(feed.Id);
        Assert.Equal(2, afterFirst!.UnreadCount);
        Assert.Equal(checkedAt, afterFirst.LastCheckedAt);

        var entries = await repo.GetLiveFeedEntriesAsync(feed.Id);
        Assert.Equal(2, entries.Count);
        var entryA = entries.Single(e => e.Url == "https://news.test/a");
        Assert.True(await repo.MarkFeedEntryReadAsync(entryA.Id));

        var later = checkedAt.AddHours(1);
        added = await repo.RefreshLiveFeedAsync(
            feed.Id,
            [Entry("A updated", "https://news.test/a", 2), Entry("C", "https://news.test/c", 3)],
            later);
        Assert.Equal(1, added);

        var afterSecond = await repo.GetAsync(feed.Id);
        Assert.Equal(1, afterSecond!.UnreadCount);
        Assert.Equal(later, afterSecond.LastCheckedAt);

        entries = await repo.GetLiveFeedEntriesAsync(feed.Id);
        Assert.Equal(2, entries.Count);
        Assert.Equal("https://news.test/c", entries[0].Url);
        var updatedA = entries.Single(e => e.Url == "https://news.test/a");
        Assert.Equal("A updated", updatedA.Title);
        Assert.True(updatedA.IsRead);
        Assert.False(entries[0].IsRead);

        Assert.Equal(1, await repo.MarkAllFeedEntriesReadAsync(feed.Id));
        Assert.Equal(0, (await repo.GetAsync(feed.Id))!.UnreadCount);
    }

    [Fact]
    public async Task RefreshLiveFeed_NonLiveFolderThrows_AndEntriesCascadeOnDelete()
    {
        using var db = new TestDatabase();
        var repo = new PinRepository(db.Database);
        var folder = await repo.CreateFolderAsync("default", null, "Plain");
        var feed = await repo.CreateFolderAsync("default", null, "Feed", PinnedItemKind.LiveFeed, "https://feed.test/rss");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.RefreshLiveFeedAsync(folder.Id, [Entry("A", "https://a.test/")], DateTimeOffset.UtcNow));

        await repo.RefreshLiveFeedAsync(feed.Id, [Entry("A", "https://a.test/")], DateTimeOffset.UtcNow);
        Assert.True(await repo.DeleteAsync(feed.Id));
        Assert.Empty(await repo.GetLiveFeedEntriesAsync(feed.Id));
    }

    [Fact]
    public async Task RefreshLiveFeed_RespectsMaxEntriesAndDeduplicates()
    {
        using var db = new TestDatabase();
        var repo = new PinRepository(db.Database);
        var feed = await repo.CreateFolderAsync("default", null, "Feed", PinnedItemKind.LiveFeed, "https://feed.test/rss");

        var added = await repo.RefreshLiveFeedAsync(
            feed.Id,
            [
                Entry("A", "https://a.test/"),
                Entry("A dup", "https://a.test/"),
                Entry("B", "https://b.test/"),
                Entry("C", "https://c.test/"),
            ],
            DateTimeOffset.UtcNow,
            maxEntries: 2);

        Assert.Equal(2, added);
        var entries = await repo.GetLiveFeedEntriesAsync(feed.Id);
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Url == "https://a.test/");
        Assert.Contains(entries, e => e.Url == "https://b.test/");
    }

    [Fact]
    public async Task Reorder_UpdatesPositions()
    {
        using var db = new TestDatabase();
        var repo = new PinRepository(db.Database);
        var a = await repo.CreateLinkAsync("default", null, "A", "https://a.test/");
        var b = await repo.CreateLinkAsync("default", null, "B", "https://b.test/");

        await repo.ReorderAsync("default", [b.Id, a.Id]);

        var items = await repo.ListBySpaceAsync("default");
        Assert.Equal([b.Id, a.Id], items.Select(i => i.Id));
        Assert.Equal([0, 1], items.Select(i => i.Position));
    }
}

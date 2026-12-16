using PrismBolt.Core.Models;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class BookmarkRepositoryTests
{
    [Fact]
    public async Task AddFolderAndBookmarks_BuildsTree()
    {
        using var db = new TestDatabase();
        var repo = new BookmarkRepository(db.Database);

        var rootBookmark = await repo.AddBookmarkAsync(null, "Root", "https://root.test/");
        var folder = await repo.AddFolderAsync(null, "Reading");
        var child = await repo.AddBookmarkAsync(folder.Id, "Child", "https://child.test/");
        var nestedFolder = await repo.AddFolderAsync(folder.Id, "Nested");
        var nested = await repo.AddBookmarkAsync(nestedFolder.Id, "Deep", "https://deep.test/");

        var tree = await repo.GetTreeAsync();
        Assert.Equal(2, tree.Count);
        Assert.Equal("Root", tree[0].Title);
        Assert.Equal("Reading", tree[1].Title);
        Assert.True(tree[1].IsFolder);
        Assert.Equal(2, tree[1].Children.Count);
        Assert.Equal("Child", tree[1].Children[0].Title);
        Assert.Equal("Nested", tree[1].Children[1].Title);
        Assert.Equal("Deep", tree[1].Children[1].Children[0].Title);
        Assert.Equal(nested.Id, tree[1].Children[1].Children[0].Id);
        Assert.Equal(folder.Id, tree[1].Children[0].ParentId);
        Assert.Equal(rootBookmark.Id, tree[0].Id);
        Assert.Equal(0, child.Position);
    }

    [Fact]
    public async Task FindAndRemoveByUrl_Works()
    {
        using var db = new TestDatabase();
        var repo = new BookmarkRepository(db.Database);
        await repo.AddBookmarkAsync(null, "One", "https://one.test/");
        await repo.AddBookmarkAsync(null, "One again", "https://one.test/");

        var found = await repo.FindFirstByUrlAsync("https://one.test/");
        Assert.NotNull(found);
        Assert.Equal("One", found!.Title);
        Assert.Null(await repo.FindFirstByUrlAsync("https://missing.test/"));

        Assert.Equal(2, await repo.RemoveByUrlAsync("https://one.test/"));
        Assert.Null(await repo.FindFirstByUrlAsync("https://one.test/"));
        Assert.Equal(0, await repo.RemoveByUrlAsync("https://one.test/"));
    }

    [Fact]
    public async Task UpdateDelete_AndParentValidation()
    {
        using var db = new TestDatabase();
        var repo = new BookmarkRepository(db.Database);
        var bookmark = await repo.AddBookmarkAsync(null, "Old", "https://old.test/");
        var folder = await repo.AddFolderAsync(null, "Folder");
        await repo.AddBookmarkAsync(folder.Id, "Child", "https://child.test/");

        bookmark.Title = "New";
        bookmark.Url = "https://new.test/";
        Assert.True(await repo.UpdateAsync(bookmark));
        var reloaded = await repo.GetAsync(bookmark.Id);
        Assert.Equal("New", reloaded!.Title);
        Assert.Equal("https://new.test/", reloaded.Url);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.AddBookmarkAsync(bookmark.Id, "Bad", "https://bad.test/"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.AddFolderAsync(9999, "Bad"));

        Assert.True(await repo.DeleteAsync(folder.Id));
        var remaining = await repo.GetTreeAsync();
        Assert.Single(remaining);
        Assert.Equal(bookmark.Id, remaining[0].Id);
    }

    [Fact]
    public async Task ImportAsync_ImportedTreeAndCounts()
    {
        using var db = new TestDatabase();
        var repo = new BookmarkRepository(db.Database);
        var existing = await repo.AddBookmarkAsync(null, "Existing", "https://existing.test/");

        var imported = new List<ImportedBookmarkNode>
        {
            new() { Title = "Top", Url = "https://top.test/" },
            new()
            {
                Title = "Folder",
                Children =
                {
                    new() { Title = "Inner", Url = "https://inner.test/" },
                    new()
                    {
                        Title = "Sub",
                        Children = { new() { Title = "Deep", Url = "https://deep.test/" } },
                    },
                },
            },
        };

        var counts = await repo.ImportAsync(imported);

        Assert.Equal(2, counts.Folders);
        Assert.Equal(3, counts.Bookmarks);
        var tree = await repo.GetTreeAsync();
        Assert.Equal(3, tree.Count);
        Assert.Equal("Existing", tree[0].Title);
        Assert.Equal("Top", tree[1].Title);
        Assert.Equal("Folder", tree[2].Title);
        Assert.Equal(2, tree[2].Children.Count);
        Assert.Equal("Inner", tree[2].Children[0].Title);
        Assert.Equal("Sub", tree[2].Children[1].Title);
        Assert.Equal("Deep", tree[2].Children[1].Children[0].Title);
        Assert.Equal(existing.Id, tree[0].Id);
    }
}

using PrismBolt.Core.Models;
using PrismBolt.Core.Sync;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class SyncSnapshotRepositoryTests
{
    private static async Task<TestDatabase> CreateSourceAsync()
    {
        var db = new TestDatabase();
        var spaces = new SpaceRepository(db.Database);
        var pins = new PinRepository(db.Database);
        var bookmarks = new BookmarkRepository(db.Database);

        var work = await spaces.CreateAsync("Work", "#FF3366FF");
        var folder = await pins.CreateFolderAsync(work.Id, null, "Docs");
        await pins.CreateLinkAsync(work.Id, folder.Id, "Nested", "https://nested.test/");
        await pins.CreateLinkAsync("default", null, "Home", "https://home.test/");

        var reading = await bookmarks.AddFolderAsync(null, "Reading");
        await bookmarks.AddBookmarkAsync(reading.Id, "Child", "https://child.test/");
        await bookmarks.AddBookmarkAsync(null, "Root", "https://root.test/");

        return db;
    }

    [Fact]
    public async Task Capture_ReturnsStableIdsAndParentRelationships()
    {
        using var db = await CreateSourceAsync();
        var repo = new SyncSnapshotRepository(db.Database);

        var bundle = await repo.CaptureAsync();

        Assert.Equal(["Default", "Work"], bundle.Spaces.OrderBy(s => s.Position).Select(s => s.Name));
        Assert.Equal(3, bundle.Pins.Count);
        Assert.Equal(3, bundle.Bookmarks.Count);
        Assert.All(bundle.Pins, p => Assert.False(string.IsNullOrWhiteSpace(p.SyncId)));
        Assert.All(bundle.Bookmarks, b => Assert.False(string.IsNullOrWhiteSpace(b.SyncId)));
        Assert.Equal(bundle.Pins.Count, bundle.Pins.Select(p => p.SyncId).Distinct().Count());
        Assert.Equal(bundle.Bookmarks.Count, bundle.Bookmarks.Select(b => b.SyncId).Distinct().Count());

        var folder = bundle.Pins.Single(p => p.Kind == (int)PinnedItemKind.Folder);
        var nested = bundle.Pins.Single(p => p.Title == "Nested");
        Assert.Equal(folder.SyncId, nested.ParentSyncId);
        Assert.Equal("Work", bundle.Spaces.Single(s => s.Id == folder.SpaceId).Name);

        var reading = bundle.Bookmarks.Single(b => b.Kind == (int)BookmarkKind.Folder);
        var child = bundle.Bookmarks.Single(b => b.Title == "Child");
        Assert.Equal(reading.SyncId, child.ParentSyncId);
        Assert.Null(bundle.Bookmarks.Single(b => b.Title == "Root").ParentSyncId);
    }

    [Fact]
    public async Task Apply_ImportsBundleIntoFreshDatabase_PreservingHierarchy()
    {
        using var source = await CreateSourceAsync();
        var sourceRepo = new SyncSnapshotRepository(source.Database);
        var sourceBundle = await sourceRepo.CaptureAsync();

        using var target = new TestDatabase();
        var targetRepo = new SyncSnapshotRepository(target.Database);

        var result = await targetRepo.ApplyAsync(sourceBundle, new SyncTombstones());

        Assert.Equal(1, result.SpacesAdded); // Work; default already exists
        Assert.Equal(1, result.SpacesUpdated); // default refreshed in place
        Assert.Equal(3, result.PinsAdded);
        Assert.Equal(3, result.BookmarksAdded);
        Assert.Equal(0, result.Deleted);

        var captured = await targetRepo.CaptureAsync();
        Assert.Equal(
            sourceBundle.Spaces.Select(s => (s.Id, s.Name, s.Color)).OrderBy(s => s.Id),
            captured.Spaces.Select(s => (s.Id, s.Name, s.Color)).OrderBy(s => s.Id));

        var folder = captured.Pins.Single(p => p.Title == "Docs");
        var nested = captured.Pins.Single(p => p.Title == "Nested");
        Assert.Equal(folder.SyncId, nested.ParentSyncId);
        Assert.Equal(folder.SpaceId, nested.SpaceId);

        var reading = captured.Bookmarks.Single(b => b.Title == "Reading");
        var child = captured.Bookmarks.Single(b => b.Title == "Child");
        Assert.Equal(reading.SyncId, child.ParentSyncId);
        Assert.Null(captured.Bookmarks.Single(b => b.Title == "Root").ParentSyncId);

        // Stable IDs survive a second capture and re-apply updates in place.
        var before = captured.Pins.Select(p => p.SyncId).OrderBy(x => x).ToList();
        var homeSyncId = captured.Pins.Single(p => p.Title == "Home").SyncId;
        var rootSyncId = captured.Bookmarks.Single(b => b.Title == "Root").SyncId;
        captured.Pins.Single(p => p.Title == "Home").Title = "Home renamed";
        captured.Bookmarks.Single(b => b.Title == "Root").Title = "Root renamed";
        var updated = await targetRepo.ApplyAsync(captured, new SyncTombstones());
        Assert.Equal(0, updated.PinsAdded);
        Assert.Equal(3, updated.PinsUpdated);
        Assert.Equal(3, updated.BookmarksUpdated);

        var recaptured = await targetRepo.CaptureAsync();
        Assert.Equal(before, recaptured.Pins.Select(p => p.SyncId).OrderBy(x => x).ToList());
        Assert.Equal("Home renamed", recaptured.Pins.Single(p => p.SyncId == homeSyncId).Title);
        Assert.Equal("Root renamed", recaptured.Bookmarks.Single(b => b.SyncId == rootSyncId).Title);
    }

    [Fact]
    public async Task Apply_AppliesTombstones_AndNeverDeletesDefaultSpace()
    {
        using var db = await CreateSourceAsync();
        var repo = new SyncSnapshotRepository(db.Database);
        var bundle = await repo.CaptureAsync();

        var work = bundle.Spaces.Single(s => s.Id != "default");
        var homePin = bundle.Pins.Single(p => p.Title == "Home");
        var reading = bundle.Bookmarks.Single(b => b.Title == "Reading");

        var remaining = new SyncBundle();
        remaining.Spaces.AddRange(bundle.Spaces.Where(s => s.Id != work.Id));
        remaining.Pins.AddRange(bundle.Pins.Where(p => p.SyncId != homePin.SyncId && p.SpaceId != work.Id));
        remaining.Bookmarks.AddRange(bundle.Bookmarks.Where(b => b.SyncId != reading.SyncId));

        var tombstones = new SyncTombstones
        {
            Spaces = [work.Id, "default"],
            Pins = [homePin.SyncId],
            Bookmarks = [reading.SyncId],
        };

        var result = await repo.ApplyAsync(remaining, tombstones);

        Assert.True(result.Deleted >= 3);
        var recaptured = await repo.CaptureAsync();
        Assert.Contains(recaptured.Spaces, s => s.Id == "default");
        Assert.DoesNotContain(recaptured.Spaces, s => s.Id == work.Id);
        Assert.DoesNotContain(recaptured.Pins, p => p.SyncId == homePin.SyncId);
        Assert.DoesNotContain(recaptured.Pins, p => p.SpaceId == work.Id);
        Assert.DoesNotContain(recaptured.Bookmarks, b => b.SyncId == reading.SyncId);
        Assert.Contains(recaptured.Bookmarks, b => b.Title == "Root");
    }

    [Fact]
    public async Task Apply_FallsBackToDefaultSpaceForUnknownSpace()
    {
        using var target = new TestDatabase();
        var repo = new SyncSnapshotRepository(target.Database);

        var bundle = new SyncBundle();
        bundle.Pins.Add(new SyncPin
        {
            SyncId = "pin-unknown-space",
            SpaceId = "missing-space",
            Kind = (int)PinnedItemKind.Link,
            Title = "Fallback",
            Url = "https://fallback.test/",
        });

        var result = await repo.ApplyAsync(bundle, new SyncTombstones());
        Assert.Equal(1, result.PinsAdded);

        var captured = await repo.CaptureAsync();
        var pin = Assert.Single(captured.Pins);
        Assert.Equal("default", pin.SpaceId);
        Assert.Equal("https://fallback.test/", pin.Url);
    }
}

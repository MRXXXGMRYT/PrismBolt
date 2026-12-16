using PrismBolt.Core.Sync;

namespace PrismBolt.Tests;

public sealed class SyncMergeTests
{
    private static SyncSpace Space(string id, string name = "", int position = 0) => new()
    {
        Id = id,
        Name = string.IsNullOrEmpty(name) ? id : name,
        Position = position,
        CreatedAtUnixMs = 1_700_000_000_000,
    };

    private static SyncBundle Bundle(string device, DateTimeOffset createdAt, long revision, params SyncSpace[] spaces)
    {
        var bundle = new SyncBundle
        {
            DeviceId = device,
            DeviceName = device,
            CreatedAtUtc = createdAt,
            Revision = revision,
        };
        bundle.Spaces.AddRange(spaces);
        return bundle;
    }

    [Fact]
    public void Merge_NewerBundleWinsConflicts_AndOlderUniqueEntitiesAreKept()
    {
        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddMinutes(5);

        var local = Bundle("local", t0, 1, Space("default", "Mine"));
        local.Pins.Add(new SyncPin { SyncId = "shared", SpaceId = "default", Title = "Local title", Url = "https://local.test/" });
        local.Pins.Add(new SyncPin { SyncId = "local-only", SpaceId = "default", Title = "Local only", Url = "https://local-only.test/" });
        local.SettingsJson = "{\"local\":true}";

        var remote = Bundle("remote", t1, 1, Space("default", "Remote"));
        remote.Pins.Add(new SyncPin { SyncId = "shared", SpaceId = "default", Title = "Remote title", Url = "https://remote.test/" });
        remote.Pins.Add(new SyncPin { SyncId = "remote-only", SpaceId = "default", Title = "Remote only", Url = "https://remote-only.test/" });

        var now = t1.AddMinutes(1);
        var merged = SyncMerge.Merge(local, remote, now);

        Assert.Equal("local", merged.DeviceId);
        Assert.Equal(now, merged.CreatedAtUtc);
        Assert.Equal(2, merged.Revision);
        Assert.Equal("Remote", Assert.Single(merged.Spaces).Name);
        Assert.Equal("{\"local\":true}", merged.SettingsJson);

        var shared = merged.Pins.Single(p => p.SyncId == "shared");
        Assert.Equal("Remote title", shared.Title);
        Assert.Equal(3, merged.Pins.Count);
        Assert.Contains(merged.Pins, p => p.SyncId == "local-only");
        Assert.Contains(merged.Pins, p => p.SyncId == "remote-only");
    }

    [Fact]
    public void Merge_OlderRemoteDoesNotReplaceLocal_ButUniqueRemoteEntitiesSurvive()
    {
        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddMinutes(5);

        var local = Bundle("local", t1, 5, Space("default", "Local default"));
        local.Bookmarks.Add(new SyncBookmark { SyncId = "same", Title = "Local", Url = "https://local.test/" });

        var remote = Bundle("remote", t0, 1, Space("default", "Remote default"));
        remote.Bookmarks.Add(new SyncBookmark { SyncId = "same", Title = "Remote", Url = "https://remote.test/" });
        remote.Bookmarks.Add(new SyncBookmark { SyncId = "extra", Title = "Extra", Url = "https://extra.test/" });

        var merged = SyncMerge.Merge(local, remote);

        Assert.Equal("Local default", merged.Spaces.Single(s => s.Id == "default").Name);
        Assert.Equal("Local", merged.Bookmarks.Single(b => b.SyncId == "same").Title);
        Assert.Contains(merged.Bookmarks, b => b.SyncId == "extra");
        Assert.Equal(6, merged.Revision);
    }

    [Fact]
    public void Merge_TieBreaksByRevision()
    {
        var timestamp = new DateTimeOffset(2025, 2, 2, 0, 0, 0, TimeSpan.Zero);
        var local = Bundle("local", timestamp, 3, Space("default", "Local"));
        var remote = Bundle("remote", timestamp, 4, Space("default", "Remote"));

        var merged = SyncMerge.Merge(local, remote);

        Assert.Equal("Remote", merged.Spaces.Single(s => s.Id == "default").Name);
        Assert.Equal(5, merged.Revision);
    }

    [Fact]
    public void Merge_WithNullRemote_BumpsRevisionAndTimestamp()
    {
        var local = Bundle("local", new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), 2, Space("default"));
        var now = new DateTimeOffset(2025, 3, 3, 0, 0, 0, TimeSpan.Zero);

        var merged = SyncMerge.Merge(local, null, now);

        Assert.Same(local, merged);
        Assert.Equal(3, merged.Revision);
        Assert.Equal(now, merged.CreatedAtUtc);
    }

    [Fact]
    public void Merge_UnionsTombstones_AndAppliesThemAfterUnion()
    {
        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var local = Bundle("local", t0.AddMinutes(2), 2, Space("default"), Space("work"));
        local.Pins.Add(new SyncPin { SyncId = "pin-deleted", SpaceId = "default", Url = "https://gone.test/" });
        local.Pins.Add(new SyncPin { SyncId = "pin-kept", SpaceId = "default", Url = "https://kept.test/" });
        local.Bookmarks.Add(new SyncBookmark { SyncId = "bm-deleted", Url = "https://gone.test/" });
        local.Bookmarks.Add(new SyncBookmark { SyncId = "bm-kept", Url = "https://kept.test/" });
        local.Tabs.Add(new SyncTab { SpaceId = "default", Url = "https://tab-gone.test/" });
        local.Tabs.Add(new SyncTab { SpaceId = "default", Url = "https://tab-kept.test/" });

        var remote = Bundle("remote", t0, 1, Space("default"), Space("play"));
        remote.Deleted.Spaces.Add("work");
        remote.Deleted.Pins.Add("pin-deleted");
        remote.Deleted.Bookmarks.Add("bm-deleted");
        remote.Deleted.Tabs.Add(SyncTombstones.TabKey("default", "https://tab-gone.test/"));
        remote.Deleted.Bookmarks.Add("bm-deleted");

        var merged = SyncMerge.Merge(local, remote);

        Assert.DoesNotContain(merged.Spaces, s => s.Id == "work");
        Assert.Contains(merged.Spaces, s => s.Id == "play");
        Assert.Equal("pin-kept", Assert.Single(merged.Pins).SyncId);
        Assert.Equal("bm-kept", Assert.Single(merged.Bookmarks).SyncId);
        Assert.Equal("https://tab-kept.test/", Assert.Single(merged.Tabs).Url);
        Assert.Equal(["work"], merged.Deleted.Spaces);
        Assert.Equal(["pin-deleted"], merged.Deleted.Pins);
        Assert.Equal(["bm-deleted"], merged.Deleted.Bookmarks);
        Assert.Equal([SyncTombstones.TabKey("default", "https://tab-gone.test/")], merged.Deleted.Tabs);
    }

    [Fact]
    public void Merge_TabsAreDedupedBySpaceAndUrl_AndExcludeUnknownSpaces()
    {
        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var local = Bundle("local", t0.AddMinutes(1), 1, Space("default"));
        local.Tabs.Add(new SyncTab { SpaceId = "default", Url = "https://shared.test/", Title = "Local", Position = 2 });
        local.Tabs.Add(new SyncTab { SpaceId = "missing-space", Url = "https://orphan.test/", Title = "Orphan", Position = 3 });
        local.Tabs.Add(new SyncTab { SpaceId = "DEFAULT", Url = "https://shared.test/", Title = "Duplicate case", Position = 1 });

        var remote = Bundle("remote", t0, 1, Space("default"));
        remote.Tabs.Add(new SyncTab { SpaceId = "default", Url = "https://shared.test/", Title = "Remote", Position = 0 });
        remote.Tabs.Add(new SyncTab { SpaceId = "default", Url = "https://remote-new.test/", Title = "New", Position = 1 });

        var merged = SyncMerge.Merge(local, remote);

        Assert.Equal(2, merged.Tabs.Count);
        Assert.Equal("Local", merged.Tabs.Single(t => t.Url == "https://shared.test/").Title);
        Assert.Contains(merged.Tabs, t => t.Url == "https://remote-new.test/");
        Assert.DoesNotContain(merged.Tabs, t => t.Url == "https://orphan.test/");
    }

    [Fact]
    public void Merge_DefaultSpaceIsNeverDeleted_AndAlwaysPresent()
    {
        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var local = Bundle("local", t0, 1, Space("default", "Default"));
        local.Deleted.Spaces.Add("default");

        var merged = SyncMerge.Merge(local, null);

        var defaultSpace = Assert.Single(merged.Spaces);
        Assert.Equal("default", defaultSpace.Id);
        Assert.Empty(merged.Deleted.Spaces);
    }

    [Fact]
    public void Merge_EnsureDefaultSpaceWhenBothSidesLackIt()
    {
        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var local = Bundle("local", t0, 1, Space("work", "Work"));
        var remote = Bundle("remote", t0, 1);

        var merged = SyncMerge.Merge(local, remote);

        Assert.Contains(merged.Spaces, s => s.Id == "default");
        Assert.Contains(merged.Spaces, s => s.Id == "work");
    }

    [Fact]
    public void Merge_SkipsBlankPinAndBookmarkIds_AndDedupes()
    {
        var t0 = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var local = Bundle("local", t0.AddMinutes(1), 1, Space("default"));
        local.Pins.Add(new SyncPin { SyncId = "", Title = "Blank", Url = "https://blank.test/" });
        local.Pins.Add(new SyncPin { SyncId = "dup", Title = "First", Url = "https://first.test/" });
        local.Bookmarks.Add(new SyncBookmark { SyncId = "", Title = "Blank", Url = "https://blank.test/" });
        local.Bookmarks.Add(new SyncBookmark { SyncId = "dup", Title = "First", Url = "https://first.test/" });

        var remote = Bundle("remote", t0, 1, Space("default"));
        remote.Pins.Add(new SyncPin { SyncId = "dup", Title = "Second", Url = "https://second.test/" });
        remote.Bookmarks.Add(new SyncBookmark { SyncId = "dup", Title = "Second", Url = "https://second.test/" });

        var merged = SyncMerge.Merge(local, remote);

        Assert.Equal("dup", Assert.Single(merged.Pins).SyncId);
        Assert.Equal("First", merged.Pins[0].Title);
        Assert.Equal("dup", Assert.Single(merged.Bookmarks).SyncId);
        Assert.Equal("First", merged.Bookmarks[0].Title);
    }
}

namespace PrismBolt.Core.Sync;

/// <summary>
/// Deterministic union merge for sync bundles. The newest bundle wins conflicts
/// (whole-bundle last-writer-wins), but entities that only exist on the older side
/// are kept. Tombstones from both sides are applied last, so deletions propagate.
/// </summary>
public static class SyncMerge
{
    public static SyncBundle Merge(SyncBundle local, SyncBundle? remote, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(local);
        var timestamp = now ?? DateTimeOffset.UtcNow;

        if (remote is null)
        {
            ApplyTombstones(local);
            EnsureDefaultSpace(local);
            local.Revision++;
            local.CreatedAtUtc = timestamp;
            return local;
        }

        var remoteWins = remote.CreatedAtUtc > local.CreatedAtUtc
            || (remote.CreatedAtUtc == local.CreatedAtUtc && remote.Revision > local.Revision);
        var winner = remoteWins ? remote : local;
        var loser = remoteWins ? local : remote;

        var merged = new SyncBundle
        {
            DeviceId = local.DeviceId,
            DeviceName = local.DeviceName,
            CreatedAtUtc = timestamp,
            Revision = Math.Max(local.Revision, remote.Revision) + 1,
            Deleted = SyncTombstones.Union(local.Deleted, remote.Deleted),
            SettingsJson = string.IsNullOrWhiteSpace(winner.SettingsJson)
                ? loser.SettingsJson
                : winner.SettingsJson,
        };

        MergeSpaces(merged, winner, loser);
        MergePins(merged, winner, loser);
        MergeBookmarks(merged, winner, loser);
        MergeTabs(merged, winner, loser);

        ApplyTombstones(merged);
        EnsureDefaultSpace(merged);
        return merged;
    }

    private static void MergeSpaces(SyncBundle merged, SyncBundle winner, SyncBundle loser)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var space in winner.Spaces)
        {
            if (seen.Add(space.Id))
            {
                merged.Spaces.Add(space);
            }
        }

        foreach (var space in loser.Spaces)
        {
            if (seen.Add(space.Id))
            {
                merged.Spaces.Add(space);
            }
        }

        merged.Spaces = merged.Spaces
            .OrderBy(s => s.Position)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void MergePins(SyncBundle merged, SyncBundle winner, SyncBundle loser)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in winner.Pins)
        {
            if (!string.IsNullOrWhiteSpace(pin.SyncId) && seen.Add(pin.SyncId))
            {
                merged.Pins.Add(pin);
            }
        }

        foreach (var pin in loser.Pins)
        {
            if (!string.IsNullOrWhiteSpace(pin.SyncId) && seen.Add(pin.SyncId))
            {
                merged.Pins.Add(pin);
            }
        }

        merged.Pins = merged.Pins
            .OrderBy(p => p.SpaceId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Position)
            .ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void MergeBookmarks(SyncBundle merged, SyncBundle winner, SyncBundle loser)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bookmark in winner.Bookmarks)
        {
            if (!string.IsNullOrWhiteSpace(bookmark.SyncId) && seen.Add(bookmark.SyncId))
            {
                merged.Bookmarks.Add(bookmark);
            }
        }

        foreach (var bookmark in loser.Bookmarks)
        {
            if (!string.IsNullOrWhiteSpace(bookmark.SyncId) && seen.Add(bookmark.SyncId))
            {
                merged.Bookmarks.Add(bookmark);
            }
        }

        merged.Bookmarks = merged.Bookmarks
            .OrderBy(b => b.Position)
            .ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void MergeTabs(SyncBundle merged, SyncBundle winner, SyncBundle loser)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in winner.Tabs)
        {
            if (!string.IsNullOrWhiteSpace(tab.Url) && seen.Add(SyncTombstones.TabKey(tab.SpaceId, tab.Url)))
            {
                merged.Tabs.Add(tab);
            }
        }

        foreach (var tab in loser.Tabs)
        {
            if (!string.IsNullOrWhiteSpace(tab.Url) && seen.Add(SyncTombstones.TabKey(tab.SpaceId, tab.Url)))
            {
                merged.Tabs.Add(tab);
            }
        }

        merged.Tabs = merged.Tabs
            .OrderBy(t => t.SpaceId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Position)
            .ToList();
    }

    private static void ApplyTombstones(SyncBundle bundle)
    {
        bundle.Deleted ??= new SyncTombstones();
        var deletedSpaces = new HashSet<string>(bundle.Deleted.Spaces, StringComparer.OrdinalIgnoreCase);
        var deletedPins = new HashSet<string>(bundle.Deleted.Pins, StringComparer.OrdinalIgnoreCase);
        var deletedBookmarks = new HashSet<string>(bundle.Deleted.Bookmarks, StringComparer.OrdinalIgnoreCase);
        var deletedTabs = new HashSet<string>(bundle.Deleted.Tabs, StringComparer.OrdinalIgnoreCase);

        // The seeded default space must always exist; ignore a tombstone for it.
        deletedSpaces.Remove("default");
        bundle.Spaces.RemoveAll(s => deletedSpaces.Contains(s.Id));

        var liveSpaceIds = new HashSet<string>(bundle.Spaces.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        bundle.Pins.RemoveAll(p => deletedPins.Contains(p.SyncId) || !liveSpaceIds.Contains(p.SpaceId));
        bundle.Bookmarks.RemoveAll(b => deletedBookmarks.Contains(b.SyncId));
        bundle.Tabs.RemoveAll(t => deletedTabs.Contains(SyncTombstones.TabKey(t.SpaceId, t.Url))
                                   || !liveSpaceIds.Contains(t.SpaceId));

        // Drop tombstones for items that still exist locally (re-created with the same id).
        var livePinIds = new HashSet<string>(bundle.Pins.Select(p => p.SyncId), StringComparer.OrdinalIgnoreCase);
        var liveBookmarkIds = new HashSet<string>(bundle.Bookmarks.Select(b => b.SyncId), StringComparer.OrdinalIgnoreCase);
        var liveTabKeys = new HashSet<string>(
            bundle.Tabs.Select(t => SyncTombstones.TabKey(t.SpaceId, t.Url)),
            StringComparer.OrdinalIgnoreCase);
        bundle.Deleted.Spaces.RemoveAll(id => liveSpaceIds.Contains(id));
        bundle.Deleted.Pins.RemoveAll(id => livePinIds.Contains(id));
        bundle.Deleted.Bookmarks.RemoveAll(id => liveBookmarkIds.Contains(id));
        bundle.Deleted.Tabs.RemoveAll(key => liveTabKeys.Contains(key));
    }

    private static void EnsureDefaultSpace(SyncBundle bundle)
    {
        if (bundle.Spaces.All(s => !string.Equals(s.Id, "default", StringComparison.OrdinalIgnoreCase)))
        {
            bundle.Spaces.Insert(0, new SyncSpace
            {
                Id = "default",
                Name = "Default",
                Color = "#FFFFFFFF",
                Position = bundle.Spaces.Count == 0 ? 0 : -1,
                CreatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            });
        }
    }
}

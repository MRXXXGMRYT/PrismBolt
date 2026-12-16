using System.Text.Json;

namespace PrismBolt.Core.Sync;

/// <summary>
/// Plaintext sync payload. It is only ever written to disk inside an encrypted
/// <see cref="SyncEnvelope"/>. IDs in this model are stable across devices:
/// spaces use their existing string id, pins and bookmarks use sync_id.
/// </summary>
public sealed class SyncBundle
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public long Revision { get; set; }
    public List<SyncSpace> Spaces { get; set; } = new();
    public List<SyncPin> Pins { get; set; } = new();
    public List<SyncBookmark> Bookmarks { get; set; } = new();
    public List<SyncTab> Tabs { get; set; } = new();
    public SyncTombstones Deleted { get; set; } = new();
    public string SettingsJson { get; set; } = string.Empty;

    public SyncBundle Clone() => SyncJson.Deserialize<SyncBundle>(SyncJson.Serialize(this)) ?? new SyncBundle();
}

public sealed class SyncSpace
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = "Space";
    public string Color { get; set; } = "#FFFFFFFF";
    public int Position { get; set; }
    public long CreatedAtUnixMs { get; set; }
}

public sealed class SyncPin
{
    public string SyncId { get; set; } = string.Empty;
    public string SpaceId { get; set; } = "default";
    public string? ParentSyncId { get; set; }
    public int Kind { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public int Position { get; set; }
    public long CreatedAtUnixMs { get; set; }
    public long? LastCheckedAtUnixMs { get; set; }
}

public sealed class SyncBookmark
{
    public string SyncId { get; set; } = string.Empty;
    public string? ParentSyncId { get; set; }
    public int Kind { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public int Position { get; set; }
    public long CreatedAtUnixMs { get; set; }
    public long UpdatedAtUnixMs { get; set; }
}

public sealed class SyncTab
{
    public string SpaceId { get; set; } = "default";
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int Position { get; set; }
}

public sealed class SyncTombstones
{
    public List<string> Spaces { get; set; } = new();
    public List<string> Pins { get; set; } = new();
    public List<string> Bookmarks { get; set; } = new();
    public List<string> Tabs { get; set; } = new();

    public bool IsEmpty => Spaces.Count == 0 && Pins.Count == 0 && Bookmarks.Count == 0 && Tabs.Count == 0;

    public static SyncTombstones Union(SyncTombstones? left, SyncTombstones? right)
    {
        var union = new SyncTombstones();
        foreach (var id in Enumerate(left, right))
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                union.Spaces.Add(id);
            }
        }

        foreach (var id in Enumerate(left?.Pins, right?.Pins))
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                union.Pins.Add(id);
            }
        }

        foreach (var id in Enumerate(left?.Bookmarks, right?.Bookmarks))
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                union.Bookmarks.Add(id);
            }
        }

        foreach (var id in Enumerate(left?.Tabs, right?.Tabs))
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                union.Tabs.Add(id);
            }
        }

        union.Spaces = union.Spaces.Distinct(StringComparer.OrdinalIgnoreCase).Take(5000).ToList();
        union.Pins = union.Pins.Distinct(StringComparer.OrdinalIgnoreCase).Take(5000).ToList();
        union.Bookmarks = union.Bookmarks.Distinct(StringComparer.OrdinalIgnoreCase).Take(5000).ToList();
        union.Tabs = union.Tabs.Distinct(StringComparer.OrdinalIgnoreCase).Take(2000).ToList();
        return union;
    }

    public static string TabKey(string spaceId, string url) =>
        (spaceId ?? string.Empty).Trim().ToLowerInvariant() + "\u001f" + (url ?? string.Empty).Trim();

    private static IEnumerable<string> Enumerate(SyncTombstones? left, SyncTombstones? right)
    {
        if (left is not null)
        {
            foreach (var id in left.Spaces)
            {
                yield return id;
            }
        }

        if (right is not null)
        {
            foreach (var id in right.Spaces)
            {
                yield return id;
            }
        }
    }

    private static IEnumerable<string> Enumerate(List<string>? left, List<string>? right)
    {
        if (left is not null)
        {
            foreach (var id in left)
            {
                yield return id;
            }
        }

        if (right is not null)
        {
            foreach (var id in right)
            {
                yield return id;
            }
        }
    }
}

/// <summary>Metadata kept locally to detect deletions between syncs.</summary>
public sealed class SyncLocalState
{
    public int Version { get; set; } = 1;
    public string DeviceId { get; set; } = string.Empty;
    public List<string> SpaceIds { get; set; } = new();
    public List<string> PinIds { get; set; } = new();
    public List<string> BookmarkIds { get; set; } = new();

    /// <summary>Open-tab keys (spaceId + separator + url) captured at the last sync.</summary>
    public List<string> TabKeys { get; set; } = new();

    public SyncTombstones Deleted { get; set; } = new();
    public long Revision { get; set; }
    public DateTimeOffset? LastSyncUtc { get; set; }
}

public static class SyncJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>Encrypted envelope written to the sync folder.</summary>
public sealed class SyncEnvelope
{
    public const int CurrentVersion = 1;
    public const string KdfName = "PBKDF2-SHA256";
    public const string CipherName = "AES-256-GCM";

    public int Version { get; set; } = CurrentVersion;
    public string Kdf { get; set; } = KdfName;
    public int Iterations { get; set; } = SyncCrypto.DefaultIterations;
    public string Cipher { get; set; } = CipherName;
    public string Salt { get; set; } = string.Empty;
    public string Nonce { get; set; } = string.Empty;
    public string Ciphertext { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public DateTimeOffset WrittenAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

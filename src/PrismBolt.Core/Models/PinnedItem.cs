namespace PrismBolt.Core.Models;

public enum PinnedItemKind
{
    Link = 0,
    Folder = 1,
    LiveFeed = 2,
}

/// <summary>
/// A pinned link, pin folder, or live feed folder inside a space.
/// Live feed folders keep an unread count derived from their feed items.
/// </summary>
public sealed class PinnedItem
{
    public long Id { get; set; }
    public string SpaceId { get; set; } = "default";
    public long? ParentId { get; set; }
    public PinnedItemKind Kind { get; set; } = PinnedItemKind.Link;
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public int Position { get; set; }
    public int UnreadCount { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool IsContainer => Kind is PinnedItemKind.Folder or PinnedItemKind.LiveFeed;
}

public sealed class LiveFeedEntry
{
    public long Id { get; set; }
    public long FolderId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; set; }
    public bool IsRead { get; set; }
}

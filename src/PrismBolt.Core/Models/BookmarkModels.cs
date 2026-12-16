namespace PrismBolt.Core.Models;

public enum BookmarkKind
{
    Bookmark = 0,
    Folder = 1,
}

public sealed class BookmarkNode
{
    public long Id { get; set; }
    public long? ParentId { get; set; }
    public BookmarkKind Kind { get; set; } = BookmarkKind.Bookmark;
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public int Position { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<BookmarkNode> Children { get; } = new();

    public bool IsFolder => Kind == BookmarkKind.Folder;
}

/// <summary>Browser-neutral bookmark tree used by importers.</summary>
public sealed class ImportedBookmarkNode
{
    public string Title { get; set; } = string.Empty;
    public string? Url { get; set; }
    public List<ImportedBookmarkNode> Children { get; } = new();

    public bool IsFolder => Url is null;
}

public sealed record ImportCounts(int Folders, int Bookmarks);

namespace PrismBolt.Core.Models;

/// <summary>A named, collapsible tab group scoped to one space.</summary>
public sealed class TabGroupInfo
{
    public long Id { get; set; }
    public string SpaceId { get; set; } = "default";
    public string Name { get; set; } = "Group";
    public string Color { get; set; } = "#FFFFFFFF";
    public bool Collapsed { get; set; }
    public int Position { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

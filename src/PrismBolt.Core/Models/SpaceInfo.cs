namespace PrismBolt.Core.Models;

/// <summary>
/// A named workspace with its own tabs, pinned items, and tab groups.
/// </summary>
public sealed class SpaceInfo
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Default";
    public string Color { get; set; } = "#FFFFFFFF";
    public int Position { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

namespace PrismBolt.Core.Models;

public sealed class ProfileInfo
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Default";
    public string Color { get; set; } = "#FFFFFFFF";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ProfilesFile
{
    public int SchemaVersion { get; set; } = 1;
    public string ActiveProfileId { get; set; } = "default";
    public List<ProfileInfo> Profiles { get; set; } = new();
}

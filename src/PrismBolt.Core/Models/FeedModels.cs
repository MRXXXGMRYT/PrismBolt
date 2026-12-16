namespace PrismBolt.Core.Models;

public sealed record FeedEntry(string Title, string Url, DateTimeOffset? PublishedAt);

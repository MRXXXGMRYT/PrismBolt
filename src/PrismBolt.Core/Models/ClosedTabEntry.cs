namespace PrismBolt.Core.Models;

public sealed record ClosedTabEntry(long Id, string Url, string Title, int Position, DateTimeOffset ClosedAt);

namespace PrismBolt.Core.Models;

public sealed record HistoryEntry(long Id, string Url, string Title, DateTimeOffset VisitedAt);

public sealed record RecentSite(string Url, string Title, DateTimeOffset LastVisitedAt);

public sealed record FrequentSite(string Url, string Title, int VisitCount, DateTimeOffset LastVisitedAt);

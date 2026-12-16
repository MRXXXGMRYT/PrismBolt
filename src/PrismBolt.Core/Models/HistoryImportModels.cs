namespace PrismBolt.Core.Models;

public sealed record HistoryImportEntry(string Url, string Title, DateTimeOffset VisitedAt);

public sealed record HistoryImportResult(int Imported, string SourceFormat);

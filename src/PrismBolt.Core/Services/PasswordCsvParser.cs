using PrismBolt.Core.Models;

namespace PrismBolt.Core.Services;

public sealed record PasswordImportResult(
    IReadOnlyList<PasswordEntry> Entries,
    int Skipped,
    int Duplicates,
    string? Error)
{
    public static PasswordImportResult Failed(string error) => new([], 0, 0, error);
}

/// <summary>
/// Parses Google Password Manager CSV exports (name,url,username,password,note).
/// Quoted fields, embedded commas, and embedded newlines are supported. Passwords are
/// never included in errors or logs.
/// </summary>
public static class PasswordCsvParser
{
    public static PasswordImportResult Parse(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return PasswordImportResult.Failed("The selected file is empty.");
        }

        var text = csv.TrimStart('\uFEFF');
        var rows = ParseRows(text);
        if (rows.Count == 0)
        {
            return PasswordImportResult.Failed("No rows were found in the file.");
        }

        var header = rows[0].Select(v => v.Trim().ToLowerInvariant()).ToList();
        var hasHeader = header.Contains("password")
            && (header.Contains("username") || header.Contains("login"))
            && (header.Contains("url") || header.Contains("website"));

        var headerMap = hasHeader ? BuildHeaderMap(header) : null;
        var start = hasHeader ? 1 : 0;
        var entries = new List<PasswordEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        var duplicates = 0;

        for (var i = start; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Count == 0 || row.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            string Get(string key, int defaultIndex)
            {
                var index = headerMap is not null && headerMap.TryGetValue(key, out var mapped)
                    ? mapped
                    : defaultIndex;
                return index >= 0 && index < row.Count ? row[index].Trim() : string.Empty;
            }

            var url = Get("url", 1);
            var username = Get("username", 2);
            var password = Get("password", 3);
            var name = Get("name", 0);
            var note = Get("note", 4);

            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(password))
            {
                skipped++;
                continue;
            }

            if (!url.Contains("://", StringComparison.Ordinal))
            {
                url = "https://" + url.TrimStart('/');
            }

            if (!SiteOrigin.TryGetOrigin(url, out var origin))
            {
                skipped++;
                continue;
            }

            var dedupeKey = origin + "\u001F" + username;
            if (!seen.Add(dedupeKey))
            {
                duplicates++;
                continue;
            }

            entries.Add(new PasswordEntry
            {
                Origin = origin,
                Url = url,
                Username = username,
                Password = password,
                Title = string.IsNullOrWhiteSpace(name) ? new Uri(url).Host : name,
                Notes = note,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
        }

        if (entries.Count == 0)
        {
            return PasswordImportResult.Failed(
                skipped > 0
                    ? "No importable passwords were found. Each row needs a URL and a password."
                    : "No importable passwords were found.");
        }

        return new PasswordImportResult(entries, skipped, duplicates, null);
    }

    internal static List<List<string>> ParseRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    private static Dictionary<string, int> BuildHeaderMap(List<string> header)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            var key = header[i] switch
            {
                "title" => "name",
                "login" => "username",
                "website" => "url",
                "notes" => "note",
                var other => other,
            };

            map.TryAdd(key, i);
        }

        return map;
    }
}

using System.Text.RegularExpressions;

namespace PrismBolt.Core.Services;

/// <summary>One userscript loaded from a .user.js file.</summary>
public sealed class Userscript
{
    public string FileName { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string RunAt { get; init; } = "document-end";
    public bool NoFrames { get; init; }
    public IReadOnlyList<string> Includes { get; init; } = [];
    public IReadOnlyList<string> Excludes { get; init; } = [];
    public string Source { get; init; } = string.Empty;

    public bool Matches(Uri uri)
    {
        if (Includes.Count == 0)
        {
            return false;
        }

        if (Excludes.Any(pattern => UserscriptMatchPatterns.IsMatch(pattern, uri)))
        {
            return false;
        }

        return Includes.Any(pattern => UserscriptMatchPatterns.IsMatch(pattern, uri));
    }

    public override string ToString() =>
        string.IsNullOrWhiteSpace(Version) ? Name : $"{Name} {Version}";
}

/// <summary>
/// Minimal Tampermonkey/Greasemonkey metadata parser: @name, @version, @description,
/// @match, @include, @exclude, @run-at, and @noframes. The original source (metadata
/// included) is returned unchanged so it executes exactly as authored.
/// </summary>
public static partial class UserscriptParser
{
    public static Userscript? Parse(string? source, string fileName = "")
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        var metadata = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var inBlock = false;

        foreach (var rawLine in source.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("// ==UserScript==", StringComparison.Ordinal))
            {
                inBlock = true;
                continue;
            }

            if (line.StartsWith("// ==/UserScript==", StringComparison.Ordinal))
            {
                break;
            }

            if (!inBlock)
            {
                continue;
            }

            if (!line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            var body = line[2..].Trim();
            if (!body.StartsWith('@'))
            {
                continue;
            }

            var space = body.IndexOfAny([' ', '\t']);
            var key = space < 0 ? body[1..] : body[1..space];
            var value = space < 0 ? string.Empty : body[(space + 1)..].Trim();
            if (key.Length == 0)
            {
                continue;
            }

            if (!metadata.TryGetValue(key, out var values))
            {
                values = [];
                metadata[key] = values;
            }

            values.Add(value);
        }

        if (metadata.Count == 0)
        {
            return null;
        }

        static string First(Dictionary<string, List<string>> map, string key) =>
            map.TryGetValue(key, out var values) && values.Count > 0 ? values[0] : string.Empty;

        var includes = new List<string>();
        if (metadata.TryGetValue("match", out var matches))
        {
            includes.AddRange(matches.Where(m => !string.IsNullOrWhiteSpace(m)));
        }

        if (metadata.TryGetValue("include", out var includesExtra))
        {
            includes.AddRange(includesExtra.Where(m => !string.IsNullOrWhiteSpace(m)));
        }

        if (includes.Count == 0)
        {
            return null;
        }

        var name = First(metadata, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            name = fileName.EndsWith(".user.js", StringComparison.OrdinalIgnoreCase)
                ? fileName[..^".user.js".Length]
                : Path.GetFileNameWithoutExtension(fileName);
        }

        return new Userscript
        {
            FileName = fileName,
            Name = name.Trim(),
            Description = First(metadata, "description").Trim(),
            Version = First(metadata, "version").Trim(),
            RunAt = NormalizeRunAt(First(metadata, "run-at")),
            NoFrames = metadata.ContainsKey("noframes"),
            Includes = includes,
            Excludes = metadata.TryGetValue("exclude", out var excluded)
                ? excluded.Where(m => !string.IsNullOrWhiteSpace(m)).ToList()
                : [],
            Source = source,
        };
    }

    private static string NormalizeRunAt(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "document-start" => "document-start",
            "document-idle" => "document-idle",
            _ => "document-end",
        };
    }
}

/// <summary>Chrome match-pattern and simple @include glob matching.</summary>
public static partial class UserscriptMatchPatterns
{
    public static bool IsMatch(string? pattern, Uri uri)
    {
        if (string.IsNullOrWhiteSpace(pattern) || uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        var text = pattern.Trim();
        if (text.Equals("<all_urls>", StringComparison.OrdinalIgnoreCase))
        {
            return uri.Scheme is "http" or "https" or "file" or "ftp";
        }

        if (text.StartsWith('/') && text.EndsWith('/') && text.Length > 2)
        {
            return RegexIsMatch(text[1..^1], uri.AbsoluteUri, ignoreCase: false);
        }

        if (text.StartsWith('/') && text.LastIndexOf('/') > 0)
        {
            var last = text.LastIndexOf('/');
            var flags = text[(last + 1)..];
            if (flags.All(f => f is 'i' or 'm' or 's'))
            {
                return RegexIsMatch(
                    text[1..last],
                    uri.AbsoluteUri,
                    ignoreCase: flags.Contains('i'),
                    multiline: flags.Contains('m'),
                    singleline: flags.Contains('s'));
            }
        }

        // Split scheme://host/path. Globs are allowed in every component.
        var schemeEnd = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            // Bare glob such as https://example.com/* is common; otherwise match the URL.
            return GlobRegex(text, ignoreCase: true).IsMatch(uri.AbsoluteUri);
        }

        var scheme = text[..schemeEnd];
        var rest = text[(schemeEnd + 3)..];
        var slash = rest.IndexOf('/');
        var hostPart = slash < 0 ? rest : rest[..slash];
        var pathPart = slash < 0 ? "/*" : rest[slash..];

        if (!SchemeMatches(scheme, uri.Scheme))
        {
            return false;
        }

        if (!HostMatches(hostPart, uri.Host))
        {
            return false;
        }

        var path = uri.AbsolutePath;
        return GlobRegex(pathPart, ignoreCase: true).IsMatch(path);
    }

    private static bool SchemeMatches(string pattern, string scheme)
    {
        if (pattern == "*")
        {
            return scheme is "http" or "https";
        }

        return string.Equals(pattern, scheme, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HostMatches(string pattern, string host)
    {
        if (pattern == "*" || pattern.Length == 0)
        {
            return true;
        }

        if (pattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var baseHost = pattern[2..];
            return host.Equals(baseHost, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + baseHost, StringComparison.OrdinalIgnoreCase);
        }

        if (!pattern.Contains('*'))
        {
            return host.Equals(pattern, StringComparison.OrdinalIgnoreCase);
        }

        return GlobRegex(pattern, ignoreCase: true).IsMatch(host);
    }

    private static Regex GlobRegex(string pattern, bool ignoreCase)
    {
        var escaped = Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal);
        return new Regex(
            "^" + escaped + "$",
            RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None),
            TimeSpan.FromMilliseconds(50));
    }

    private static bool RegexIsMatch(
        string pattern,
        string input,
        bool ignoreCase,
        bool multiline = false,
        bool singleline = false)
    {
        try
        {
            var options = RegexOptions.CultureInvariant;
            if (ignoreCase)
            {
                options |= RegexOptions.IgnoreCase;
            }

            if (multiline)
            {
                options |= RegexOptions.Multiline;
            }

            if (singleline)
            {
                options |= RegexOptions.Singleline;
            }

            return new Regex(pattern, options, TimeSpan.FromMilliseconds(50)).IsMatch(input);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

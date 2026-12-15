using System.Text.RegularExpressions;

namespace PrismBolt.Core.Services;

public enum NavigationKind
{
    Url,
    Search,
}

/// <summary>
/// Result of interpreting address-bar or home-search input.
/// </summary>
public sealed record NavigationTarget(
    NavigationKind Kind,
    string Url,
    string? SearchQuery,
    bool ImplicitHttps)
{
    /// <summary>
    /// For implicit-HTTPS navigations, the plain-HTTP URL to try once if the HTTPS
    /// connection fails for a network-level reason. Null when no fallback applies.
    /// </summary>
    public string? HttpFallbackUrl =>
        ImplicitHttps && Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? "http://" + Url["https://".Length..]
            : null;
}

public static partial class AddressParser
{
    private static readonly string[] ExplicitSchemes =
    [
        "http://",
        "https://",
        "file://",
        "about:",
        "view-source:",
        "prismbolt:",
        "edge:",
        "data:",
        "blob:",
        "ftp://",
    ];

    public static NavigationTarget? Parse(string? input, SearchEngineDefinition engine)
    {
        ArgumentNullException.ThrowIfNull(engine);

        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var text = input.Trim();

        // Explicit scheme.
        foreach (var scheme in ExplicitSchemes)
        {
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                // http/https/ftp must still be structurally valid.
                if (scheme is "http://" or "https://" or "ftp://")
                {
                    if (Uri.TryCreate(text, UriKind.Absolute, out var explicitUri))
                    {
                        return new NavigationTarget(NavigationKind.Url, explicitUri.AbsoluteUri, null, false);
                    }

                    break;
                }

                return new NavigationTarget(NavigationKind.Url, text, null, false);
            }
        }

        // Windows drive path, e.g. C:\Users\me\page.html
        if (DrivePathRegex().IsMatch(text))
        {
            if (Uri.TryCreate(text, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
            {
                return new NavigationTarget(NavigationKind.Url, fileUri.AbsoluteUri, null, false);
            }
        }

        // Protocol-relative URL.
        if (text.StartsWith("//", StringComparison.Ordinal) && text.Length > 2)
        {
            var candidate = "https:" + text;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var protoRelative))
            {
                return new NavigationTarget(NavigationKind.Url, protoRelative.AbsoluteUri, null, true);
            }
        }

        // Whitespace means a search query (spaces are not valid in bare hosts).
        if (text.Any(char.IsWhiteSpace))
        {
            return Search(text, engine);
        }

        // Reject dangerous pseudo-schemes such as javascript: or vbscript:.
        if (text.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("jscript:", StringComparison.OrdinalIgnoreCase))
        {
            return Search(text, engine);
        }

        if (LooksLikeHost(text))
        {
            var candidate = "https://" + text;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var httpsUri) && !string.IsNullOrEmpty(httpsUri.Host))
            {
                return new NavigationTarget(NavigationKind.Url, httpsUri.AbsoluteUri, null, true);
            }
        }

        return Search(text, engine);
    }

    private static NavigationTarget Search(string query, SearchEngineDefinition engine) =>
        new(NavigationKind.Search, engine.BuildSearchUrl(query), query, false);

    private static bool LooksLikeHost(string text)
    {
        // Host[:port][/path][?query][#fragment]
        var authorityEnd = text.IndexOfAny(['/', '?', '#']);
        var authority = authorityEnd >= 0 ? text[..authorityEnd] : text;
        if (authority.Length == 0)
        {
            return false;
        }

        // Bracketed IPv6 literal, optionally with a port.
        if (authority[0] == '[')
        {
            return IPv6AuthorityRegex().IsMatch(authority);
        }

        // localhost or localhost:port
        if (authority.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || authority.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase))
        {
            return PortSuffixRegex().IsMatch(authority["localhost".Length..]);
        }

        // Strip optional port.
        var host = authority;
        var colon = authority.LastIndexOf(':');
        if (colon >= 0)
        {
            var port = authority[(colon + 1)..];
            if (port.Length is < 1 or > 5 || !port.All(char.IsAsciiDigit))
            {
                return false;
            }

            host = authority[..colon];
        }

        if (host.Length == 0)
        {
            return false;
        }

        // IPv4 literal.
        if (IPv4Regex().IsMatch(host))
        {
            return true;
        }

        // Hostname with at least one dot and a plausible TLD (2+ chars, letters or punycode).
        var labels = host.Split('.');
        if (labels.Length < 2)
        {
            return false;
        }

        if (labels.Any(l => l.Length == 0 || l.Length > 63))
        {
            return false;
        }

        var tld = labels[^1];
        if (tld.Length < 2)
        {
            return false;
        }

        // Require the TLD to look alphabetic or be a punycode TLD; this prevents
        // inputs like "v1.2" or "3.14" from being treated as hosts.
        var tldLooksValid = tld.StartsWith("xn--", StringComparison.OrdinalIgnoreCase)
            ? tld.Length > 4 && tld[4..].All(char.IsAsciiLetterOrDigit)
            : tld.All(char.IsAsciiLetter);

        if (!tldLooksValid)
        {
            return false;
        }

        return labels.All(l => l.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
    }

    [GeneratedRegex(@"^[A-Za-z]:\\")]
    private static partial Regex DrivePathRegex();

    [GeneratedRegex(@"^\[[0-9A-Fa-f:.]+\](:\d{1,5})?$")]
    private static partial Regex IPv6AuthorityRegex();

    [GeneratedRegex(@"^(:\d{1,5})?$")]
    private static partial Regex PortSuffixRegex();

    [GeneratedRegex(@"^(\d{1,3}\.){3}\d{1,3}$")]
    private static partial Regex IPv4Regex();
}

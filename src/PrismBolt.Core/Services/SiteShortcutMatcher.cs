using PrismBolt.Core.Models;

namespace PrismBolt.Core.Services;

/// <summary>
/// Resolves keyword shortcuts such as <c>w cats</c> to a URL before the normal address
/// parser runs. A leading <c>!</c> is accepted so DuckDuckGo-style bangs also work.
/// </summary>
public static class SiteShortcutMatcher
{
    public static bool TryResolve(
        string? input,
        IReadOnlyList<SiteShortcut>? shortcuts,
        out string url)
    {
        url = string.Empty;
        if (string.IsNullOrWhiteSpace(input) || shortcuts is null || shortcuts.Count == 0)
        {
            return false;
        }

        var text = input.Trim();
        if (text.Length == 0 || text.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        var split = text.IndexOfAny([' ', '\t']);
        var keyword = (split < 0 ? text : text[..split]).TrimStart('!');
        if (keyword.Length == 0 || keyword.Contains('.') || keyword.Contains('/'))
        {
            return false;
        }

        // A shortcut with no query text is treated as a normal search.
        if (split < 0 || split >= text.Length - 1)
        {
            return false;
        }

        var query = text[(split + 1)..].Trim();
        if (query.Length == 0)
        {
            return false;
        }

        foreach (var shortcut in shortcuts)
        {
            if (!string.Equals(shortcut.Keyword.TrimStart('!'), keyword, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var template = shortcut.UrlTemplate?.Trim();
            if (string.IsNullOrWhiteSpace(template))
            {
                continue;
            }

            var encoded = Uri.EscapeDataString(query);
            var resolved = template.Contains("{query}", StringComparison.Ordinal)
                ? template.Replace("{query}", encoded, StringComparison.Ordinal)
                : template.Contains("%s", StringComparison.Ordinal)
                    ? template.Replace("%s", encoded, StringComparison.Ordinal)
                    : $"{template}{(template.Contains('?') ? '&' : '?')}q={encoded}";

            if (Uri.TryCreate(resolved, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                url = uri.AbsoluteUri;
                return true;
            }
        }

        return false;
    }
}

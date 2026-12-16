using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using PrismBolt.Core.Models;

namespace PrismBolt.Core.Services;

/// <summary>Parses RSS 2.0, RSS 1.0 (RDF), and Atom feeds into normalized entries.</summary>
public static class FeedParser
{
    public static IReadOnlyList<FeedEntry> Parse(string xml, int maxEntries = 100)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            throw new InvalidDataException("The feed is empty.");
        }

        maxEntries = Math.Clamp(maxEntries, 1, 500);

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true,
            };
            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, settings);
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("The feed could not be parsed as XML.", ex);
        }

        var root = document.Root ?? throw new InvalidDataException("The feed has no root element.");
        var rootName = root.Name.LocalName.ToLowerInvariant();

        IEnumerable<XElement> items;
        var isAtom = false;

        switch (rootName)
        {
            case "rss":
                var channel = root.Elements().FirstOrDefault(e => Is(e, "channel"))
                    ?? throw new InvalidDataException("The RSS feed has no channel.");
                items = channel.Elements().Where(e => Is(e, "item"));
                break;
            case "rdf":
                items = root.Elements().Where(e => Is(e, "item"));
                break;
            case "feed":
                isAtom = true;
                items = root.Elements().Where(e => Is(e, "entry"));
                break;
            default:
                throw new InvalidDataException("Unsupported feed format.");
        }

        var entries = new List<FeedEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (entries.Count >= maxEntries)
            {
                break;
            }

            var entry = isAtom ? ParseAtomEntry(item) : ParseRssEntry(item);
            if (entry is null)
            {
                continue;
            }

            if (seen.Add(entry.Url))
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    private static FeedEntry? ParseRssEntry(XElement item)
    {
        var title = CleanText(ChildValue(item, "title"));
        var url = CleanText(ChildValue(item, "link"));

        if (string.IsNullOrEmpty(url))
        {
            var guid = item.Elements().FirstOrDefault(e => Is(e, "guid"));
            if (guid is not null
                && (!guid.Attributes().Any(a => a.Name.LocalName.Equals("isPermaLink", StringComparison.OrdinalIgnoreCase))
                    || guid.Attribute("isPermaLink")?.Value.Equals("true", StringComparison.OrdinalIgnoreCase) == true))
            {
                url = CleanText(guid.Value);
            }
        }

        if (string.IsNullOrEmpty(url))
        {
            url = AtomLink(item) ?? string.Empty;
        }

        if (!IsWebUrl(url))
        {
            return null;
        }

        var published = ParseDate(ChildValue(item, "pubDate"))
            ?? ParseDate(ChildValue(item, "published"))
            ?? ParseDate(ChildValue(item, "updated"))
            ?? ParseDate(item.Elements().FirstOrDefault(e => Is(e, "date"))?.Value);

        return new FeedEntry(string.IsNullOrEmpty(title) ? url : title, url, published);
    }

    private static FeedEntry? ParseAtomEntry(XElement entry)
    {
        var title = CleanText(ChildValue(entry, "title"));
        var url = AtomLink(entry);

        if (string.IsNullOrEmpty(url) || !IsWebUrl(url))
        {
            return null;
        }

        var published = ParseDate(ChildValue(entry, "published"))
            ?? ParseDate(ChildValue(entry, "updated"));

        return new FeedEntry(string.IsNullOrEmpty(title) ? url : title, url, published);
    }

    private static string? AtomLink(XElement parent)
    {
        string? fallback = null;
        foreach (var link in parent.Elements().Where(e => Is(e, "link")))
        {
            var href = link.Attribute("href")?.Value?.Trim();
            if (string.IsNullOrEmpty(href))
            {
                continue;
            }

            var rel = link.Attribute("rel")?.Value?.Trim();
            if (string.IsNullOrEmpty(rel) || rel.Equals("alternate", StringComparison.OrdinalIgnoreCase))
            {
                var type = link.Attribute("type")?.Value;
                if (string.IsNullOrEmpty(type) || type.Contains("html", StringComparison.OrdinalIgnoreCase))
                {
                    return href;
                }

                fallback ??= href;
            }
        }

        return fallback;
    }

    private static string? ChildValue(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => Is(e, localName))?.Value;

    private static bool Is(XElement element, string localName) =>
        element.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase);

    private static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var chars = new List<char>(value.Length);
        var lastWasSpace = false;
        foreach (var ch in value.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    chars.Add(' ');
                    lastWasSpace = true;
                }
            }
            else
            {
                chars.Add(ch);
                lastWasSpace = false;
            }
        }

        return new string(chars.ToArray()).Trim();
    }

    private static DateTimeOffset? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
                value.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces,
                out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static bool IsWebUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

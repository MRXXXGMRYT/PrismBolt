using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismBolt.Core.Models;

namespace PrismBolt.Core.Services;

/// <summary>
/// Parses bookmarks exported from Chromium-based browsers (JSON) and standard
/// Netscape bookmark HTML files. Produces a browser-neutral tree for repository import.
/// </summary>
public static partial class BookmarksImporter
{
    [GeneratedRegex(
        """(?is)<DT>\s*<H3[^>]*>(?<folder>.*?)</H3>|<DT>\s*<A\s[^>]*?HREF\s*=\s*(?:"(?<urldq>[^"]*)"|'(?<urlsq>[^']*)')[^>]*>(?<title>.*?)</A>|<DL[^>]*>|</DL>""",
        RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTokenRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    public static IReadOnlyList<ImportedBookmarkNode> Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        var trimmed = content.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return trimmed.StartsWith('{') ? ParseJson(content) : ParseHtml(content);
    }

    public static async Task<IReadOnlyList<ImportedBookmarkNode>> ParseFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var content = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
        return Parse(content);
    }

    public static IReadOnlyList<ImportedBookmarkNode> ParseHtml(string html)
    {
        var roots = new List<ImportedBookmarkNode>();
        var stack = new Stack<List<ImportedBookmarkNode>>();
        stack.Push(roots);

        ImportedBookmarkNode? pendingFolder = null;
        var dlDepth = 0;

        foreach (Match match in HtmlTokenRegex().Matches(html))
        {
            var token = match.Value;
            if (token.StartsWith("<DL", StringComparison.OrdinalIgnoreCase))
            {
                dlDepth++;
                if (pendingFolder is not null)
                {
                    stack.Push(pendingFolder.Children);
                    pendingFolder = null;
                }
            }
            else if (token.Equals("</DL>", StringComparison.OrdinalIgnoreCase))
            {
                if (stack.Count > 1)
                {
                    stack.Pop();
                }

                dlDepth = Math.Max(0, dlDepth - 1);
                pendingFolder = null;
            }
            else if (match.Groups["folder"].Success)
            {
                var title = CleanHtmlText(match.Groups["folder"].Value);
                var folder = new ImportedBookmarkNode
                {
                    Title = string.IsNullOrEmpty(title) ? "Folder" : title,
                };
                stack.Peek().Add(folder);
                pendingFolder = folder;
            }
            else if (match.Groups["title"].Success)
            {
                var url = match.Groups["urldq"].Success
                    ? match.Groups["urldq"].Value
                    : match.Groups["urlsq"].Value;
                url = WebUtility.HtmlDecode(url).Trim();
                if (!IsImportableUrl(url))
                {
                    continue;
                }

                var title = CleanHtmlText(match.Groups["title"].Value);
                stack.Peek().Add(new ImportedBookmarkNode
                {
                    Title = string.IsNullOrEmpty(title) ? url : title,
                    Url = url,
                });
            }
        }

        return roots;
    }

    public static IReadOnlyList<ImportedBookmarkNode> ParseJson(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The bookmarks file is not valid JSON.", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            var result = new List<ImportedBookmarkNode>();

            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("roots", out var rootsElement)
                && rootsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var rootProperty in rootsElement.EnumerateObject())
                {
                    if (!TryParseJsonNode(rootProperty.Value, out var node))
                    {
                        continue;
                    }

                    var label = FriendlyRootName(rootProperty.Name);
                    if (node.IsFolder)
                    {
                        if (node.Children.Count == 0)
                        {
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(node.Title))
                        {
                            node.Title = label;
                        }

                        result.Add(node);
                    }
                    else
                    {
                        result.Add(node);
                    }
                }

                return result;
            }

            if (TryParseJsonNode(root, out var single))
            {
                if (single.IsFolder)
                {
                    result.AddRange(single.Children);
                }
                else
                {
                    result.Add(single);
                }
            }

            return result;
        }
    }

    private static bool TryParseJsonNode(JsonElement element, out ImportedBookmarkNode node)
    {
        node = new ImportedBookmarkNode();
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var type = element.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;
        var name = element.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString()
            : string.Empty;

        if (string.Equals(type, "url", StringComparison.OrdinalIgnoreCase)
            || (type is null && element.TryGetProperty("url", out var probeUrl) && probeUrl.ValueKind == JsonValueKind.String))
        {
            var url = element.TryGetProperty("url", out var urlElement) && urlElement.ValueKind == JsonValueKind.String
                ? urlElement.GetString()?.Trim() ?? string.Empty
                : string.Empty;
            if (!IsImportableUrl(url))
            {
                return false;
            }

            node = new ImportedBookmarkNode
            {
                Title = string.IsNullOrWhiteSpace(name) ? url : name!,
                Url = url,
            };
            return true;
        }

        if (string.Equals(type, "folder", StringComparison.OrdinalIgnoreCase)
            || element.TryGetProperty("children", out _))
        {
            node.Title = string.IsNullOrWhiteSpace(name) ? "Folder" : name!;
            if (element.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var childElement in children.EnumerateArray())
                {
                    if (TryParseJsonNode(childElement, out var child))
                    {
                        node.Children.Add(child);
                    }
                }
            }

            return true;
        }

        return false;
    }

    private static string FriendlyRootName(string key) => key switch
    {
        "bookmark_bar" => "Bookmarks bar",
        "other" => "Other bookmarks",
        "synced" => "Mobile bookmarks",
        _ => string.IsNullOrWhiteSpace(key) ? "Bookmarks" : key,
    };

    private static string CleanHtmlText(string raw)
    {
        var withoutTags = TagRegex().Replace(raw ?? string.Empty, string.Empty);
        return WebUtility.HtmlDecode(withoutTags).Trim();
    }

    private static bool IsImportableUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme is "http" or "https" or "ftp" or "file";
    }
}

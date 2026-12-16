using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PrismBolt.Core.Services;

/// <summary>
/// Small, dependency-free Markdown renderer used for the browser's own Markdown viewer.
/// Raw HTML in the source is escaped (never executed), and link targets are restricted to
/// http(s), mailto, and same-document relative URLs.
/// </summary>
public static partial class MarkdownRenderer
{
    public static string Render(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return string.Empty;
        }

        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var output = new StringBuilder();
        var index = 0;

        while (index < lines.Length)
        {
            var line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                index++;
                continue;
            }

            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal)
                || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                var fence = trimmed[..3];
                var language = trimmed[3..].Trim();
                index++;
                var code = new StringBuilder();
                while (index < lines.Length && !lines[index].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    code.AppendLine(lines[index]);
                    index++;
                }

                if (index < lines.Length)
                {
                    index++;
                }

                var languageClass = string.IsNullOrEmpty(language)
                    ? string.Empty
                    : $" class=\"language-{WebUtility.HtmlEncode(language)}\"";
                output.Append("<pre><code").Append(languageClass).Append('>')
                    .Append(WebUtility.HtmlEncode(code.ToString().TrimEnd('\n')))
                    .Append("</code></pre>\n");
                continue;
            }

            if (HeadingRegex().Match(line) is { Success: true } heading)
            {
                var level = heading.Groups[1].Value.Length;
                output.Append($"<h{level}>")
                    .Append(RenderInline(heading.Groups[2].Value.Trim()))
                    .Append($"</h{level}>\n");
                index++;
                continue;
            }

            if (HorizontalRuleRegex().IsMatch(line))
            {
                output.Append("<hr />\n");
                index++;
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                var quote = new StringBuilder();
                while (index < lines.Length && lines[index].TrimStart().StartsWith('>'))
                {
                    var quoteLine = lines[index].TrimStart()[1..];
                    if (quoteLine.StartsWith(' '))
                    {
                        quoteLine = quoteLine[1..];
                    }

                    quote.AppendLine(quoteLine);
                    index++;
                }

                output.Append("<blockquote>\n")
                    .Append(Render(quote.ToString()))
                    .Append("</blockquote>\n");
                continue;
            }

            if (TryMatchList(line, out var ordered, out var number, out var content))
            {
                var indent = IndentOf(line);
                var items = new List<string> { content };
                var startNumber = number;
                index++;

                while (index < lines.Length)
                {
                    var candidate = lines[index];
                    if (string.IsNullOrWhiteSpace(candidate))
                    {
                        // A blank line ends the list unless another item follows directly.
                        if (index + 1 < lines.Length
                            && TryMatchList(lines[index + 1], out _, out _, out _)
                            && IndentOf(lines[index + 1]) == indent)
                        {
                            index++;
                            continue;
                        }

                        break;
                    }

                    if (TryMatchList(candidate, out var candidateOrdered, out _, out var candidateContent)
                        && candidateOrdered == ordered
                        && IndentOf(candidate) == indent)
                    {
                        items.Add(candidateContent);
                        index++;
                        continue;
                    }

                    // Indented continuation belongs to the previous item.
                    if (IndentOf(candidate) >= indent + 2 && !TryMatchList(candidate, out _, out _, out _))
                    {
                        items[^1] = items[^1] + " " + candidate.Trim();
                        index++;
                        continue;
                    }

                    break;
                }

                var tag = ordered ? "ol" : "ul";
                output.Append(startNumber > 1 && ordered ? $"<ol start=\"{startNumber}\">\n" : $"<{tag}>\n");
                foreach (var item in items)
                {
                    output.Append("<li>").Append(RenderInline(item)).Append("</li>\n");
                }

                output.Append($"</{tag}>\n");
                continue;
            }

            if (line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith('\t'))
            {
                var code = new StringBuilder();
                while (index < lines.Length
                    && (lines[index].StartsWith("    ", StringComparison.Ordinal) || lines[index].StartsWith('\t') || string.IsNullOrWhiteSpace(lines[index])))
                {
                    if (!string.IsNullOrWhiteSpace(lines[index]))
                    {
                        code.AppendLine(lines[index].StartsWith('\t')
                            ? lines[index][1..]
                            : lines[index][4..]);
                    }

                    index++;
                }

                output.Append("<pre><code>")
                    .Append(WebUtility.HtmlEncode(code.ToString().TrimEnd('\n')))
                    .Append("</code></pre>\n");
                continue;
            }

            var paragraph = new StringBuilder(line.Trim());
            index++;
            while (index < lines.Length && !string.IsNullOrWhiteSpace(lines[index]) && !StartsBlock(lines[index]))
            {
                paragraph.Append(' ').Append(lines[index].Trim());
                index++;
            }

            output.Append("<p>").Append(RenderInline(paragraph.ToString())).Append("</p>\n");
        }

        return output.ToString();
    }

    /// <summary>Full reader-styled document for a raw Markdown page.</summary>
    public static string RenderDocument(string? markdown, string? title, bool dark, string? baseUrl = null)
    {
        var heading = string.IsNullOrWhiteSpace(title) ? "Document" : title.Trim();
        var baseElement = string.IsNullOrWhiteSpace(baseUrl)
            ? string.Empty
            : $"<base href=\"{WebUtility.HtmlEncode(baseUrl)}\" />";

        var background = dark ? "#111113" : "#f7f7f5";
        var foreground = dark ? "#ececef" : "#1b1b1e";
        var secondary = dark ? "#a0a0a8" : "#5c5c66";
        var border = dark ? "#2a2a30" : "#dedee2";
        var codeBackground = dark ? "#1b1b20" : "#eeeef0";
        var link = dark ? "#8ab4ff" : "#1a56db";

        return $$"""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1" />
            {{baseElement}}
            <title>{{WebUtility.HtmlEncode(heading)}}</title>
            <style>
              :root { color-scheme: {{(dark ? "dark" : "light")}}; }
              body { margin: 0; background: {{background}}; color: {{foreground}};
                     font-family: "Segoe UI", system-ui, -apple-system, sans-serif;
                     line-height: 1.65; }
              article { max-width: 760px; margin: 0 auto; padding: 48px 28px 96px; }
              h1, h2, h3, h4, h5, h6 { line-height: 1.25; margin: 1.6em 0 0.55em; }
              h1 { font-size: 2.05rem; margin-top: 0; }
              h2 { font-size: 1.5rem; border-bottom: 1px solid {{border}}; padding-bottom: 0.3em; }
              h3 { font-size: 1.22rem; }
              p, ul, ol, blockquote, pre { margin: 0 0 1em; }
              a { color: {{link}}; }
              blockquote { margin-left: 0; padding: 0.2em 1em; border-left: 3px solid {{border}}; color: {{secondary}}; }
              code { font-family: "Cascadia Code", Consolas, monospace; font-size: 0.9em;
                     background: {{codeBackground}}; padding: 0.15em 0.35em; border-radius: 4px; }
              pre { background: {{codeBackground}}; padding: 14px 16px; border-radius: 8px; overflow: auto; }
              pre code { background: transparent; padding: 0; }
              img { max-width: 100%; height: auto; }
              hr { border: 0; border-top: 1px solid {{border}}; margin: 2em 0; }
              table { border-collapse: collapse; }
              td, th { border: 1px solid {{border}}; padding: 6px 10px; }
            </style>
            </head>
            <body>
            <article>
            {{Render(markdown)}}
            </article>
            </body>
            </html>
            """;
    }

    public static bool LooksLikeMarkdownUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var path = uri.AbsolutePath;
        return path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mdown", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mkd", StringComparison.OrdinalIgnoreCase);
    }

    public static bool LooksLikeMarkdownContentType(string? contentType) =>
        !string.IsNullOrWhiteSpace(contentType)
        && contentType.StartsWith("text/markdown", StringComparison.OrdinalIgnoreCase);

    private static string RenderInline(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var escaped = WebUtility.HtmlEncode(text);

        // Protect inline code spans before formatting.
        var codeSpans = new List<string>();
        escaped = CodeSpanRegex().Replace(escaped, match =>
        {
            var placeholder = $"\u0001{codeSpans.Count}\u0002";
            codeSpans.Add($"<code>{match.Groups[1].Value.Trim()}</code>");
            return placeholder;
        });

        escaped = ImageRegex().Replace(escaped, match =>
        {
            var alt = match.Groups[1].Value;
            var source = WebUtility.HtmlDecode(match.Groups[2].Value);
            return IsSafeUrl(source, allowImage: true)
                ? $"<img src=\"{WebUtility.HtmlEncode(source)}\" alt=\"{alt}\" />"
                : alt;
        });

        escaped = LinkRegex().Replace(escaped, match =>
        {
            var label = match.Groups[1].Value;
            var target = WebUtility.HtmlDecode(match.Groups[2].Value);
            return IsSafeUrl(target, allowImage: false)
                ? $"<a href=\"{WebUtility.HtmlEncode(target)}\">{label}</a>"
                : label;
        });

        escaped = AutoLinkRegex().Replace(escaped, match =>
        {
            var target = WebUtility.HtmlDecode(match.Groups[1].Value);
            return $"<a href=\"{WebUtility.HtmlEncode(target)}\">{match.Groups[1].Value}</a>";
        });

        escaped = TripleEmphasisAsteriskRegex().Replace(escaped, "<strong><em>$1</em></strong>");
        escaped = TripleEmphasisUnderscoreRegex().Replace(escaped, "<strong><em>$1</em></strong>");
        escaped = BoldAsteriskRegex().Replace(escaped, "<strong>$1</strong>");
        escaped = BoldUnderscoreRegex().Replace(escaped, "<strong>$1</strong>");
        escaped = ItalicAsteriskRegex().Replace(escaped, "<em>$1</em>");
        escaped = ItalicUnderscoreRegex().Replace(escaped, "<em>$1</em>");
        escaped = StrikethroughRegex().Replace(escaped, "<del>$1</del>");

        for (var i = 0; i < codeSpans.Count; i++)
        {
            escaped = escaped.Replace($"\u0001{i}\u0002", codeSpans[i], StringComparison.Ordinal);
        }

        return escaped;
    }

    private static bool IsSafeUrl(string url, bool allowImage)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        if (trimmed.StartsWith('#') || trimmed.StartsWith('/') || trimmed.StartsWith("./", StringComparison.Ordinal)
            || trimmed.StartsWith("../", StringComparison.Ordinal))
        {
            return true;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return !allowImage && uri.Scheme == Uri.UriSchemeMailto;
    }

    private static bool StartsBlock(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("```", StringComparison.Ordinal)
            || trimmed.StartsWith("~~~", StringComparison.Ordinal)
            || trimmed.StartsWith('>')
            || HeadingRegex().IsMatch(line)
            || HorizontalRuleRegex().IsMatch(line)
            || TryMatchList(line, out _, out _, out _)
            || line.StartsWith("    ", StringComparison.Ordinal)
            || line.StartsWith('\t');
    }

    private static bool TryMatchList(string line, out bool ordered, out int number, out string content)
    {
        ordered = false;
        number = 1;
        content = string.Empty;

        var match = UnorderedListRegex().Match(line);
        if (match.Success)
        {
            content = match.Groups[2].Value;
            return true;
        }

        match = OrderedListRegex().Match(line);
        if (match.Success)
        {
            ordered = true;
            if (!int.TryParse(match.Groups[2].Value, out number))
            {
                number = 1;
            }

            content = match.Groups[3].Value;
            return true;
        }

        return false;
    }

    private static int IndentOf(string line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c == ' ')
            {
                count++;
            }
            else if (c == '\t')
            {
                count += 4;
            }
            else
            {
                break;
            }
        }

        return count;
    }

    [GeneratedRegex(@"^ {0,3}(#{1,6})\s+(.*)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^ {0,3}([-*_])(?:\s*\1){2,}\s*$")]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(@"^(\s*)[-*+]\s+(.*)$")]
    private static partial Regex UnorderedListRegex();

    [GeneratedRegex(@"^(\s*)(\d{1,9})[.)]\s+(.*)$")]
    private static partial Regex OrderedListRegex();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex CodeSpanRegex();

    [GeneratedRegex(@"!\[([^\]]*)\]\(([^)\s]+)(?:\s+""[^""]*"")?\)")]
    private static partial Regex ImageRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)(?:\s+""[^""]*"")?\)")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"&lt;((?:https?|mailto):[^&<>\s]+)&gt;")]
    private static partial Regex AutoLinkRegex();

    [GeneratedRegex(@"\*\*\*(.+?)\*\*\*")]
    private static partial Regex TripleEmphasisAsteriskRegex();

    [GeneratedRegex(@"(?<!\w)___(.+?)___(?!\w)")]
    private static partial Regex TripleEmphasisUnderscoreRegex();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex BoldAsteriskRegex();

    [GeneratedRegex(@"(?<!\w)__(.+?)__(?!\w)")]
    private static partial Regex BoldUnderscoreRegex();

    [GeneratedRegex(@"\*(.+?)\*")]
    private static partial Regex ItalicAsteriskRegex();

    [GeneratedRegex(@"(?<!\w)_(.+?)_(?!\w)")]
    private static partial Regex ItalicUnderscoreRegex();

    [GeneratedRegex(@"~~(.+?)~~")]
    private static partial Regex StrikethroughRegex();
}

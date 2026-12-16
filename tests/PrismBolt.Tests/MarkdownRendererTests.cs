using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class MarkdownRendererTests
{
    [Fact]
    public void Render_HeadingsParagraphsAndInlineFormatting()
    {
        var html = MarkdownRenderer.Render(
            "# Title\n\nSome **bold**, *italic*, `code`, and ~~gone~~ text.");

        Assert.Contains("<h1>Title</h1>", html);
        Assert.Contains("<strong>bold</strong>", html);
        Assert.Contains("<em>italic</em>", html);
        Assert.Contains("<code>code</code>", html);
        Assert.Contains("<del>gone</del>", html);
    }

    [Fact]
    public void Render_EscapesRawHtml()
    {
        var html = MarkdownRenderer.Render("<script>alert('x')</script>\n\n<img src=x onerror=alert(1)>");

        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public void Render_LinksAllowHttpMailtoAndRelativeOnly()
    {
        var html = MarkdownRenderer.Render(
            "[ok](https://example.com) [mail](mailto:a@b.test) [rel](/docs) " +
            "[js](javascript:alert(1)) [data](data:text/html,x) [file](file:///C:/x)");

        Assert.Contains("href=\"https://example.com\"", html);
        Assert.Contains("href=\"mailto:a@b.test\"", html);
        Assert.Contains("href=\"/docs\"", html);
        Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("data:text/html", html);
        Assert.DoesNotContain("file:///", html);
    }

    [Fact]
    public void Render_ImagesAllowHttpAndRelativeOnly()
    {
        var html = MarkdownRenderer.Render(
            "![ok](https://example.com/a.png) ![rel](./b.png) ![bad](javascript:alert(1))");

        Assert.Contains("<img src=\"https://example.com/a.png\" alt=\"ok\" />", html);
        Assert.Contains("<img src=\"./b.png\" alt=\"rel\" />", html);
        Assert.DoesNotContain("<img src=\"javascript", html);
    }

    [Fact]
    public void Render_FencedCodeIsEscaped()
    {
        var html = MarkdownRenderer.Render("```csharp\nvar x = \"<tag>\";\n```");

        Assert.Contains("<pre><code class=\"language-csharp\">", html);
        Assert.Contains("&lt;tag&gt;", html);
        Assert.DoesNotContain("<tag>", html);
    }

    [Fact]
    public void Render_UnorderedAndOrderedLists()
    {
        var unordered = MarkdownRenderer.Render("- one\n- two");
        Assert.Contains("<ul>", unordered);
        Assert.Contains("<li>one</li>", unordered);
        Assert.Contains("<li>two</li>", unordered);

        var ordered = MarkdownRenderer.Render("1. first\n2. second");
        Assert.Contains("<ol>", ordered);
        Assert.Contains("<li>first</li>", ordered);
        Assert.Contains("<li>second</li>", ordered);
    }

    [Fact]
    public void Render_BlockquoteAndHorizontalRule()
    {
        var html = MarkdownRenderer.Render("> quoted text\n\n---");

        Assert.Contains("<blockquote>", html);
        Assert.Contains("<p>quoted text</p>", html);
        Assert.Contains("<hr />", html);
    }

    [Fact]
    public void Render_EmptyInputReturnsEmpty()
    {
        Assert.Equal(string.Empty, MarkdownRenderer.Render(null));
        Assert.Equal(string.Empty, MarkdownRenderer.Render(string.Empty));
        Assert.Equal(string.Empty, MarkdownRenderer.Render("   \n\n "));
    }

    [Fact]
    public void RenderDocument_ProducesThemedStandalonePage()
    {
        var html = MarkdownRenderer.RenderDocument("# Hi", "Doc Title", dark: true, "https://example.com/doc.md");

        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<title>Doc Title</title>", html);
        Assert.Contains("<base href=\"https://example.com/doc.md\" />", html);
        Assert.Contains("color-scheme: dark", html);
        Assert.Contains("<h1>Hi</h1>", html);
    }

    [Fact]
    public void LooksLikeMarkdownUrl_DetectsExtensions()
    {
        Assert.True(MarkdownRenderer.LooksLikeMarkdownUrl("https://example.com/readme.md"));
        Assert.True(MarkdownRenderer.LooksLikeMarkdownUrl("https://example.com/x.markdown"));
        Assert.True(MarkdownRenderer.LooksLikeMarkdownUrl("https://example.com/x.MKD"));
        Assert.False(MarkdownRenderer.LooksLikeMarkdownUrl("https://example.com/readme.html"));
        Assert.False(MarkdownRenderer.LooksLikeMarkdownUrl("not a url"));
        Assert.False(MarkdownRenderer.LooksLikeMarkdownUrl(null));
    }

    [Fact]
    public void LooksLikeMarkdownContentType_DetectsMarkdown()
    {
        Assert.True(MarkdownRenderer.LooksLikeMarkdownContentType("text/markdown"));
        Assert.True(MarkdownRenderer.LooksLikeMarkdownContentType("text/markdown; charset=utf-8"));
        Assert.False(MarkdownRenderer.LooksLikeMarkdownContentType("text/html"));
        Assert.False(MarkdownRenderer.LooksLikeMarkdownContentType(null));
    }
}

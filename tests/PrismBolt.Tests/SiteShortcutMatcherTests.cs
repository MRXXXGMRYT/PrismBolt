using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class SiteShortcutMatcherTests
{
    private static List<SiteShortcut> Defaults() => SiteShortcutDefaults.Create();

    [Fact]
    public void TryResolve_KnownKeywordBuildsUrl()
    {
        Assert.True(SiteShortcutMatcher.TryResolve("w prism browser", Defaults(), out var url));
        Assert.Equal("https://en.wikipedia.org/w/index.php?search=prism%20browser", url);
    }

    [Fact]
    public void TryResolve_AcceptsBangPrefix()
    {
        Assert.True(SiteShortcutMatcher.TryResolve("!gh dotnet mcp", Defaults(), out var url));
        Assert.Equal("https://github.com/search?q=dotnet%20mcp", url);
    }

    [Fact]
    public void TryResolve_IsCaseInsensitiveAndEncodesQuery()
    {
        Assert.True(SiteShortcutMatcher.TryResolve("MDN css :has", Defaults(), out var url));
        Assert.Equal("https://developer.mozilla.org/en-US/search?q=css%20%3Ahas", url);
    }

    [Fact]
    public void TryResolve_UnknownKeywordFallsThrough()
    {
        Assert.False(SiteShortcutMatcher.TryResolve("zz cats", Defaults(), out _));
    }

    [Theory]
    [InlineData("cats")]
    [InlineData("w")]
    [InlineData("w ")]
    [InlineData("https://example.com/w cats")]
    [InlineData("example.com w cats")]
    [InlineData("sub/page w cats")]
    public void TryResolve_NonShortcutInputFallsThrough(string input)
    {
        Assert.False(SiteShortcutMatcher.TryResolve(input, Defaults(), out _));
    }

    [Fact]
    public void TryResolve_CustomTemplateWithPercentS()
    {
        var shortcuts = new List<SiteShortcut>
        {
            new() { Keyword = "d", Name = "Duck", UrlTemplate = "https://duckduckgo.com/?q=%s" },
        };

        Assert.True(SiteShortcutMatcher.TryResolve("d cats", shortcuts, out var url));
        Assert.Equal("https://duckduckgo.com/?q=cats", url);
    }

    [Fact]
    public void TryResolve_TemplateWithoutQueryTokenAppendsQuery()
    {
        var shortcuts = new List<SiteShortcut>
        {
            new() { Keyword = "x", Name = "Example", UrlTemplate = "https://example.com/find" },
        };

        Assert.True(SiteShortcutMatcher.TryResolve("x cats", shortcuts, out var url));
        Assert.Equal("https://example.com/find?q=cats", url);
    }

    [Fact]
    public void TryResolve_RejectsNonHttpTemplates()
    {
        var shortcuts = new List<SiteShortcut>
        {
            new() { Keyword = "js", Name = "Script", UrlTemplate = "javascript:alert({query})" },
            new() { Keyword = "f", Name = "File", UrlTemplate = "file:///C:/{query}" },
        };

        Assert.False(SiteShortcutMatcher.TryResolve("js 1", shortcuts, out _));
        Assert.False(SiteShortcutMatcher.TryResolve("f test", shortcuts, out _));
    }

    [Fact]
    public void TryResolve_DefaultsCoverDocumentedKeywords()
    {
        var keywords = Defaults().Select(s => s.Keyword).ToList();
        Assert.Contains("w", keywords);
        Assert.Contains("gh", keywords);
        Assert.Contains("yt", keywords);
        Assert.Contains("mdn", keywords);
        Assert.Contains("so", keywords);
    }
}

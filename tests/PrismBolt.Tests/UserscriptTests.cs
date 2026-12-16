using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class UserscriptTests
{
    private const string Source = """
        // ==UserScript==
        // @name        Test Script
        // @description Does a thing
        // @version     1.2.3
        // @match       https://example.com/*
        // @match       https://*.example.org/path/*
        // @exclude     https://example.com/private/*
        // @run-at      document-start
        // @noframes
        // ==/UserScript==

        console.log("hello");
        """;

    [Fact]
    public void Parse_ReadsMetadata()
    {
        var script = UserscriptParser.Parse(Source, "test.user.js");

        Assert.NotNull(script);
        Assert.Equal("Test Script", script!.Name);
        Assert.Equal("Does a thing", script.Description);
        Assert.Equal("1.2.3", script.Version);
        Assert.Equal("document-start", script.RunAt);
        Assert.True(script.NoFrames);
        Assert.Equal(["https://example.com/*", "https://*.example.org/path/*"], script.Includes);
        Assert.Equal(["https://example.com/private/*"], script.Excludes);
        Assert.Contains("console.log", script.Source);
        Assert.Equal("Test Script 1.2.3", script.ToString());
    }

    [Fact]
    public void Parse_ReturnsNullWithoutMetadataOrMatches()
    {
        Assert.Null(UserscriptParser.Parse("console.log('plain js')"));
        Assert.Null(UserscriptParser.Parse(null));
        Assert.Null(UserscriptParser.Parse("  "));
        Assert.Null(UserscriptParser.Parse("""
            // ==UserScript==
            // @name No match
            // ==/UserScript==
            console.log('x');
            """));
    }

    [Fact]
    public void Parse_FallsBackToFileNameAndDefaults()
    {
        var script = UserscriptParser.Parse("""
            // ==UserScript==
            // @include https://example.net/*
            // ==/UserScript==
            """, "nameless.user.js");

        Assert.NotNull(script);
        Assert.Equal("nameless", script!.Name);
        Assert.Equal("document-end", script.RunAt);
        Assert.False(script.NoFrames);
    }

    [Fact]
    public void Parse_HandlesIncludeAndCaseInsensitiveKeys()
    {
        var script = UserscriptParser.Parse("""
            // ==UserScript==
            // @NAME Case
            // @Include http://example.com/*
            // @RUN-AT document-idle
            // ==/UserScript==
            """);

        Assert.NotNull(script);
        Assert.Equal("Case", script!.Name);
        Assert.Equal(["http://example.com/*"], script.Includes);
        Assert.Equal("document-idle", script.RunAt);
    }

    [Fact]
    public void Matches_HonorsIncludeExcludeAndNoframes()
    {
        var script = UserscriptParser.Parse(Source)!;

        Assert.True(script.Matches(new Uri("https://example.com/page")));
        Assert.False(script.Matches(new Uri("https://example.com/private/page")));
        Assert.True(script.Matches(new Uri("https://sub.example.org/path/doc")));
        Assert.False(script.Matches(new Uri("https://other.test/")));
    }

    [Theory]
    [InlineData("https://example.com/*", "https://example.com/", true)]
    [InlineData("https://example.com/*", "https://example.com/a/b", true)]
    [InlineData("https://*.example.com/*", "https://a.example.com/x", true)]
    [InlineData("https://*.example.com/*", "https://example.com/x", true)]
    [InlineData("https://example.com/*", "http://example.com/", false)]
    [InlineData("*://example.com/*", "http://example.com/x", true)]
    [InlineData("*://*/*", "https://anything.test/x", true)]
    [InlineData("<all_urls>", "https://anything.test/x", true)]
    [InlineData("https://example.com/*", "https://example.com.evil.test/x", false)]
    public void MatchPatterns_ChromeGlobs(string pattern, string url, bool expected)
    {
        Assert.Equal(expected, UserscriptMatchPatterns.IsMatch(pattern, new Uri(url)));
    }

    [Theory]
    [InlineData("/^https://example\\.com\\/.*$/", "https://example.com/x", true)]
    [InlineData("/^https://example\\.com\\/x$/i", "https://EXAMPLE.com/x", true)]
    [InlineData("/^https://example\\.com$/", "https://example.com/x", false)]
    public void MatchPatterns_RegexForms(string pattern, string url, bool expected)
    {
        Assert.Equal(expected, UserscriptMatchPatterns.IsMatch(pattern, new Uri(url)));
    }

    [Fact]
    public void MatchPatterns_InvalidRegexDoesNotThrow()
    {
        Assert.False(UserscriptMatchPatterns.IsMatch("/(/", new Uri("https://example.com")));
        Assert.False(UserscriptMatchPatterns.IsMatch("", new Uri("https://example.com")));
    }
}

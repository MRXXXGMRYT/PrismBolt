using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class AddressParserTests
{
    private static readonly SearchEngineDefinition Engine = SearchEngineCatalog.Google;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_EmptyInput_ReturnsNull(string? input)
    {
        Assert.Null(AddressParser.Parse(input, Engine));
    }

    [Fact]
    public void Parse_NullEngine_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => AddressParser.Parse("example.com", null!));
    }

    [Fact]
    public void Parse_ExplicitHttps_IsUrlWithoutFallback()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse("https://example.com/path?q=1", Engine));

        Assert.Equal(NavigationKind.Url, target.Kind);
        Assert.Equal("https://example.com/path?q=1", target.Url);
        Assert.Null(target.SearchQuery);
        Assert.False(target.ImplicitHttps);
        Assert.Null(target.HttpFallbackUrl);
    }

    [Fact]
    public void Parse_ExplicitHttp_IsUrlWithoutFallback()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse("http://example.com/", Engine));

        Assert.Equal(NavigationKind.Url, target.Kind);
        Assert.Equal("http://example.com/", target.Url);
        Assert.False(target.ImplicitHttps);
        Assert.Null(target.HttpFallbackUrl);
    }

    [Fact]
    public void Parse_FtpUrl_IsUrlWithoutImplicitHttps()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse("ftp://example.com/file.txt", Engine));

        Assert.Equal(NavigationKind.Url, target.Kind);
        Assert.Equal("ftp://example.com/file.txt", target.Url);
        Assert.False(target.ImplicitHttps);
        Assert.Null(target.HttpFallbackUrl);
    }

    [Fact]
    public void Parse_BareHost_AddsHttpsAndOffersHttpFallback()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse("example.com", Engine));

        Assert.Equal(NavigationKind.Url, target.Kind);
        Assert.Equal("https://example.com/", target.Url);
        Assert.True(target.ImplicitHttps);
        Assert.Equal("http://example.com/", target.HttpFallbackUrl);
    }

    [Fact]
    public void Parse_HostWithPathAndQuery_PreservesPath()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse("example.com/docs/page.html?a=1", Engine));

        Assert.Equal("https://example.com/docs/page.html?a=1", target.Url);
        Assert.Equal("http://example.com/docs/page.html?a=1", target.HttpFallbackUrl);
    }

    [Theory]
    [InlineData("localhost", "https://localhost/")]
    [InlineData("localhost:3000", "https://localhost:3000/")]
    [InlineData("127.0.0.1", "https://127.0.0.1/")]
    [InlineData("127.0.0.1:8080/x", "https://127.0.0.1:8080/x")]
    [InlineData("[::1]:8080", "https://[::1]:8080/")]
    public void Parse_LocalHosts_AreUrls(string input, string expected)
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse(input, Engine));

        Assert.Equal(NavigationKind.Url, target.Kind);
        Assert.Equal(expected, target.Url);
        Assert.True(target.ImplicitHttps);
    }

    [Fact]
    public void Parse_ProtocolRelative_UsesHttpsAndFallback()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse("//example.com/path", Engine));

        Assert.Equal(NavigationKind.Url, target.Kind);
        Assert.Equal("https://example.com/path", target.Url);
        Assert.True(target.ImplicitHttps);
        Assert.Equal("http://example.com/path", target.HttpFallbackUrl);
    }

    [Fact]
    public void Parse_WindowsDrivePath_BecomesFileUri()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse(@"C:\Users\me\page.html", Engine));

        Assert.Equal(NavigationKind.Url, target.Kind);
        Assert.StartsWith("file:///", target.Url);
        Assert.Contains("page.html", target.Url);
        Assert.False(target.ImplicitHttps);
    }

    [Theory]
    [InlineData("about:blank")]
    [InlineData("prismbolt://settings")]
    [InlineData("view-source:https://example.com")]
    public void Parse_ExplicitInternalSchemes_AreKeptVerbatim(string input)
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse(input, Engine));

        Assert.Equal(NavigationKind.Url, target.Kind);
        Assert.Equal(input, target.Url);
        Assert.Null(target.HttpFallbackUrl);
    }

    [Theory]
    [InlineData("hello world")]
    [InlineData("hello world & more")]
    [InlineData("prismbolt")]
    [InlineData("v1.2")]
    [InlineData("3.14")]
    [InlineData("javascript:alert(1)")]
    public void Parse_NonHostInput_IsGoogleSearch(string input)
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse(input, Engine));

        Assert.Equal(NavigationKind.Search, target.Kind);
        Assert.Equal(input, target.SearchQuery);
        Assert.Equal(Engine.BuildSearchUrl(input), target.Url);
        Assert.False(target.ImplicitHttps);
        Assert.Null(target.HttpFallbackUrl);
    }

    [Fact]
    public void Parse_UsesProvidedSearchEngine()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse("prism bolt", SearchEngineCatalog.DuckDuckGo));

        Assert.Equal(NavigationKind.Search, target.Kind);
        Assert.Equal("prism bolt", target.SearchQuery);
        Assert.Equal("https://duckduckgo.com/?q=prism%20bolt", target.Url);
    }

    [Fact]
    public void Parse_MalformedExplicitUrl_FallsBackToSearch()
    {
        var target = Assert.IsType<NavigationTarget>(AddressParser.Parse("https://", Engine));

        Assert.Equal(NavigationKind.Search, target.Kind);
        Assert.Equal("https://", target.SearchQuery);
    }
}

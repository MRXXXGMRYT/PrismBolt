using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class SearchSuggestionTests
{
    [Fact]
    public void ParseSuggestions_GoogleFormat()
    {
        var suggestions = SearchEngineCatalog.Google.ParseSuggestions(
            "[\"pri\",[\"prism\",\"prism browser\",\"prismic\",\"prism launcher\"]]");

        Assert.Equal(["prism", "prism browser", "prismic", "prism launcher"], suggestions);
    }

    [Fact]
    public void ParseSuggestions_BingFormat()
    {
        var suggestions = SearchEngineCatalog.Bing.ParseSuggestions(
            "[\"dotnet\",[\"dotnet mcp\",\"dotnet 10\"]]");

        Assert.Equal(["dotnet mcp", "dotnet 10"], suggestions);
    }

    [Fact]
    public void ParseSuggestions_DuckDuckGoFormat()
    {
        var suggestions = SearchEngineCatalog.DuckDuckGo.ParseSuggestions(
            "[{\"phrase\":\"prism bolt\"},{\"phrase\":\"prism browser\"}]");

        Assert.Equal(["prism bolt", "prism browser"], suggestions);
    }

    [Fact]
    public void ParseSuggestions_PlainArray()
    {
        var suggestions = SearchEngineCatalog.Google.ParseSuggestions("[\"one\",\"two\"]");
        Assert.Equal(["one", "two"], suggestions);
    }

    [Fact]
    public void ParseSuggestions_TrimsDeduplicatesAndLimits()
    {
        var payload = "[\"q\",[\" a \",\"a\",\"b\",\"c\",\"d\",\"e\",\"f\",\"g\",\"h\",\"i\"]]";
        var suggestions = SearchEngineCatalog.Google.ParseSuggestions(payload);

        Assert.Equal("a", suggestions[0]);
        Assert.Equal(8, suggestions.Count);
        Assert.Equal(suggestions.Count, suggestions.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"unexpected\":true}")]
    [InlineData("42")]
    public void ParseSuggestions_InvalidPayloadReturnsEmpty(string? json)
    {
        Assert.Empty(SearchEngineCatalog.Google.ParseSuggestions(json));
    }

    [Fact]
    public void BuildSuggestionsUrl_UsesQueryTokenOrAppends()
    {
        Assert.Equal(
            "https://suggestqueries.google.com/complete/search?client=firefox&q=hello%20world",
            SearchEngineCatalog.Google.BuildSuggestionsUrl("hello world"));

        var engine = new SearchEngineDefinition(
            SearchEngineKind.Custom, "Custom", "https://search.test/?q={query}", "https://suggest.test/s?term=");
        Assert.Equal("https://suggest.test/s?term=a%26b", engine.BuildSuggestionsUrl("a&b"));
    }

    [Fact]
    public void BuildSuggestionsUrl_DisabledReturnsNull()
    {
        var engine = new SearchEngineDefinition(SearchEngineKind.Custom, "C", "https://x.test/?q={query}", "");
        Assert.Null(engine.BuildSuggestionsUrl("q"));
    }
}

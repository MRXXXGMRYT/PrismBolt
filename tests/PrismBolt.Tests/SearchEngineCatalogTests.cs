using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class SearchEngineCatalogTests
{
    [Fact]
    public void Resolve_NullSettings_ReturnsGoogle()
    {
        Assert.Same(SearchEngineCatalog.Google, SearchEngineCatalog.Resolve(null));
    }

    [Theory]
    [InlineData(SearchEngineKind.Google, "Google")]
    [InlineData(SearchEngineKind.DuckDuckGo, "DuckDuckGo")]
    [InlineData(SearchEngineKind.Bing, "Bing")]
    public void Resolve_BuiltInEngines(SearchEngineKind kind, string expectedName)
    {
        var engine = SearchEngineCatalog.Resolve(new SearchSettings { Engine = kind });

        Assert.Equal(kind, engine.Kind);
        Assert.Equal(expectedName, engine.Name);
    }

    [Fact]
    public void Resolve_Custom_TrimsNameAndUsesTemplate()
    {
        var engine = SearchEngineCatalog.Resolve(new SearchSettings
        {
            Engine = SearchEngineKind.Custom,
            CustomName = "  Marginalia  ",
            CustomUrlTemplate = " https://search.marginalia.nu/search?query={query} ",
        });

        Assert.Equal(SearchEngineKind.Custom, engine.Kind);
        Assert.Equal("Marginalia", engine.Name);
        Assert.Equal("https://search.marginalia.nu/search?query=a%20b", engine.BuildSearchUrl("a b"));
    }

    [Fact]
    public void Resolve_CustomWithoutName_UsesDefaultName()
    {
        var engine = SearchEngineCatalog.Resolve(new SearchSettings
        {
            Engine = SearchEngineKind.Custom,
            CustomUrlTemplate = "https://example.com/search?q={query}",
        });

        Assert.Equal("Custom", engine.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/search")]
    public void Resolve_CustomWithoutUsableTemplate_FallsBackToGoogle(string template)
    {
        var engine = SearchEngineCatalog.Resolve(new SearchSettings
        {
            Engine = SearchEngineKind.Custom,
            CustomUrlTemplate = template,
        });

        Assert.Same(SearchEngineCatalog.Google, engine);
    }

    [Theory]
    [InlineData("https://example.com/search", "https://example.com/search?q=a%20b")]
    [InlineData("https://example.com/search?x=1", "https://example.com/search?x=1&q=a%20b")]
    public void BuildSearchUrl_WithoutToken_AppendsQuery(string template, string expected)
    {
        var engine = new SearchEngineDefinition(SearchEngineKind.Custom, "Test", template, null);

        Assert.Equal(expected, engine.BuildSearchUrl("a b"));
    }

    [Fact]
    public void BuildSuggestionsUrl_NullWhenEngineHasNoSuggestions()
    {
        var engine = new SearchEngineDefinition(SearchEngineKind.Custom, "Test", "https://example.com/search?q={query}", null);

        Assert.Null(engine.BuildSuggestionsUrl("prism"));
    }

    [Fact]
    public void BuildSuggestionsUrl_EncodesQuery()
    {
        Assert.Equal(
            "https://suggestqueries.google.com/complete/search?client=firefox&q=a%20b%26c",
            SearchEngineCatalog.Google.BuildSuggestionsUrl("a b&c"));
    }

    [Fact]
    public void Resolve_CustomWithInvalidSuggestions_DropsSuggestions()
    {
        var engine = SearchEngineCatalog.Resolve(new SearchSettings
        {
            Engine = SearchEngineKind.Custom,
            CustomUrlTemplate = "https://example.com/search?q={query}",
            CustomSuggestionsUrl = "ftp://example.com/suggest",
        });

        Assert.Null(engine.BuildSuggestionsUrl("prism"));
    }

    [Fact]
    public void Resolve_CustomSuggestionsWithoutToken_AppendsEncodedQuery()
    {
        var engine = SearchEngineCatalog.Resolve(new SearchSettings
        {
            Engine = SearchEngineKind.Custom,
            CustomUrlTemplate = "https://example.com/search?q={query}",
            CustomSuggestionsUrl = "https://example.com/suggest?q=",
        });

        Assert.Equal("https://example.com/suggest?q=a%20b", engine.BuildSuggestionsUrl("a b"));
    }
}

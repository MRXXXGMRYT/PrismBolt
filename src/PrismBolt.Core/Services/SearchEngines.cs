using PrismBolt.Core.Models;

namespace PrismBolt.Core.Services;

public sealed record SearchEngineDefinition(
    SearchEngineKind Kind,
    string Name,
    string SearchUrlTemplate,
    string? SuggestionsUrlTemplate)
{
    private const string QueryToken = "{query}";

    public string BuildSearchUrl(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var encoded = Uri.EscapeDataString(query);
        return SearchUrlTemplate.Contains(QueryToken, StringComparison.Ordinal)
            ? SearchUrlTemplate.Replace(QueryToken, encoded, StringComparison.Ordinal)
            : $"{SearchUrlTemplate}{(SearchUrlTemplate.Contains('?') ? '&' : '?')}q={encoded}";
    }

    public string? BuildSuggestionsUrl(string query)
    {
        if (string.IsNullOrWhiteSpace(SuggestionsUrlTemplate))
        {
            return null;
        }

        var encoded = Uri.EscapeDataString(query);
        return SuggestionsUrlTemplate.Contains(QueryToken, StringComparison.Ordinal)
            ? SuggestionsUrlTemplate.Replace(QueryToken, encoded, StringComparison.Ordinal)
            : $"{SuggestionsUrlTemplate}{encoded}";
    }
}

public static class SearchEngineCatalog
{
    public static readonly SearchEngineDefinition Google = new(
        SearchEngineKind.Google,
        "Google",
        "https://www.google.com/search?q={query}",
        "https://suggestqueries.google.com/complete/search?client=firefox&q={query}");

    public static readonly SearchEngineDefinition DuckDuckGo = new(
        SearchEngineKind.DuckDuckGo,
        "DuckDuckGo",
        "https://duckduckgo.com/?q={query}",
        "https://duckduckgo.com/ac/?type=list&q={query}");

    public static readonly SearchEngineDefinition Bing = new(
        SearchEngineKind.Bing,
        "Bing",
        "https://www.bing.com/search?q={query}",
        "https://api.bing.com/osjson.aspx?query={query}");

    public static SearchEngineDefinition Resolve(SearchSettings? settings)
    {
        settings ??= new SearchSettings();

        return settings.Engine switch
        {
            SearchEngineKind.DuckDuckGo => DuckDuckGo,
            SearchEngineKind.Bing => Bing,
            SearchEngineKind.Custom => ResolveCustom(settings),
            _ => Google,
        };
    }

    private static SearchEngineDefinition ResolveCustom(SearchSettings settings)
    {
        var template = settings.CustomUrlTemplate?.Trim();
        if (string.IsNullOrWhiteSpace(template) || !IsHttpUrlTemplate(template))
        {
            return Google;
        }

        var name = string.IsNullOrWhiteSpace(settings.CustomName) ? "Custom" : settings.CustomName.Trim();
        var suggestions = settings.CustomSuggestionsUrl?.Trim();
        if (!string.IsNullOrWhiteSpace(suggestions) && !IsHttpUrlTemplate(suggestions))
        {
            suggestions = null;
        }

        return new SearchEngineDefinition(SearchEngineKind.Custom, name, template, suggestions);
    }

    private static bool IsHttpUrlTemplate(string template)
    {
        var probe = template.Replace("{query}", "test", StringComparison.Ordinal);
        return Uri.TryCreate(probe, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}

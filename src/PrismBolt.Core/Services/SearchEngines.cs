using System.Text.Json;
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

    /// <summary>
    /// Tolerant parser for the common autocomplete payloads: Google/Bing
    /// <c>["query", ["a", "b"]]</c>, plain string arrays, and DuckDuckGo's
    /// <c>[{"phrase": "a"}]</c>.
    /// </summary>
    public IReadOnlyList<string> ParseSuggestions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var results = new List<string>();
            CollectSuggestions(document.RootElement, results);

            return results
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void CollectSuggestions(JsonElement element, List<string> results)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                if (element.GetArrayLength() == 2
                    && element[0].ValueKind == JsonValueKind.String
                    && element[1].ValueKind == JsonValueKind.Array)
                {
                    // Google/Bing: ["query", ["suggestion", ...]]
                    CollectSuggestions(element[1], results);
                    break;
                }

                foreach (var child in element.EnumerateArray())
                {
                    if (child.ValueKind == JsonValueKind.String)
                    {
                        results.Add(child.GetString() ?? string.Empty);
                    }
                    else if (child.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    {
                        CollectSuggestions(child, results);
                    }
                }

                break;
            case JsonValueKind.Object:
                foreach (var name in new[] { "phrase", "suggestion", "value", "q" })
                {
                    if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                    {
                        results.Add(value.GetString() ?? string.Empty);
                        break;
                    }
                }

                break;
        }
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

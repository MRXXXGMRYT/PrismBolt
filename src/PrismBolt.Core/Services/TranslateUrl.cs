using System.Text.RegularExpressions;

namespace PrismBolt.Core.Services;

/// <summary>
/// Builds Google Translate proxy URLs. Translation is opt-in; the page URL is sent to
/// Google only after the user enables it. translate.goog keeps navigation, links, and
/// relative assets inside the translated view.
/// </summary>
public static partial class TranslateUrl
{
    public const string TranslateHostSuffix = ".translate.goog";
    public const string OriginalUrlMarker = "_x_tr_";

    public static bool IsTranslated(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Host.EndsWith(TranslateHostSuffix, StringComparison.OrdinalIgnoreCase);

    public static string? Build(string? url, string? targetLanguage)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(uri.Host)
            || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || System.Net.IPAddress.TryParse(uri.Host, out _)
            || uri.Host.EndsWith(TranslateHostSuffix, StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("translate.google.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!TryNormalizeLanguage(targetLanguage, out var language))
        {
            return null;
        }

        var host = uri.Host.Replace('.', '-').ToLowerInvariant();
        var query = uri.Query.TrimStart('?');
        var extra = $"_x_tr_sl=auto&_x_tr_tl={language}&_x_tr_hl=en";
        var pathAndQuery = string.IsNullOrEmpty(query)
            ? $"{uri.AbsolutePath}?{extra}"
            : $"{uri.AbsolutePath}?{query}&{extra}";
        var fragment = string.IsNullOrEmpty(uri.Fragment) ? string.Empty : uri.Fragment;

        return $"https://{host}{TranslateHostSuffix}{pathAndQuery}{fragment}";
    }

    /// <summary>Best-effort language recognition: "es", "ES", "es-ES", "pt-BR".</summary>
    public static bool TryNormalizeLanguage(string? input, out string language)
    {
        language = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var text = input.Trim();
        if (!LanguageRegex().IsMatch(text))
        {
            return false;
        }

        language = text.ToLowerInvariant();
        return language.Length is >= 2 and <= 10;
    }

    /// <summary>Short list offered by the translate picker. Google accepts many more.</summary>
    public static IReadOnlyList<TranslateLanguage> Languages { get; } =
    [
        new("en", "English"),
        new("es", "Spanish"),
        new("fr", "French"),
        new("de", "German"),
        new("it", "Italian"),
        new("pt", "Portuguese"),
        new("nl", "Dutch"),
        new("pl", "Polish"),
        new("ru", "Russian"),
        new("uk", "Ukrainian"),
        new("tr", "Turkish"),
        new("ar", "Arabic"),
        new("he", "Hebrew"),
        new("fa", "Persian"),
        new("hi", "Hindi"),
        new("ja", "Japanese"),
        new("ko", "Korean"),
        new("zh-CN", "Chinese (Simplified)"),
        new("zh-TW", "Chinese (Traditional)"),
        new("vi", "Vietnamese"),
        new("th", "Thai"),
        new("id", "Indonesian"),
        new("sv", "Swedish"),
        new("da", "Danish"),
        new("fi", "Finnish"),
        new("nb", "Norwegian"),
        new("cs", "Czech"),
        new("ro", "Romanian"),
        new("el", "Greek"),
        new("hu", "Hungarian"),
    ];

    public static string LanguageLabel(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Translate";
        }

        foreach (var language in Languages)
        {
            if (string.Equals(language.Code, code, StringComparison.OrdinalIgnoreCase))
            {
                return language.Label;
            }
        }

        return code;
    }

    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})?$")]
    private static partial Regex LanguageRegex();
}

public sealed record TranslateLanguage(string Code, string Label)
{
    public override string ToString() => $"{Label} ({Code})";
}

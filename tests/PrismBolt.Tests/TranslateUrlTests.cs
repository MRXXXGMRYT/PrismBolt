using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class TranslateUrlTests
{
    [Fact]
    public void Build_CreatesTranslateGoogProxy()
    {
        var url = TranslateUrl.Build("https://example.com/articles/one?ref=home", "es");

        Assert.NotNull(url);
        Assert.StartsWith("https://example-com.translate.goog/articles/one?", url);
        Assert.Contains("ref=home", url);
        Assert.Contains("_x_tr_sl=auto", url);
        Assert.Contains("_x_tr_tl=es", url);
        Assert.Contains("_x_tr_hl=en", url);
    }

    [Fact]
    public void Build_HandlesBareUrlWithoutQuery()
    {
        var url = TranslateUrl.Build("https://news.example.org/world", "fr");

        Assert.Equal(
            "https://news-example-org.translate.goog/world?_x_tr_sl=auto&_x_tr_tl=fr&_x_tr_hl=en",
            url);
    }

    [Fact]
    public void Build_KeepsFragment()
    {
        var url = TranslateUrl.Build("https://example.com/doc#section-2", "de");

        Assert.NotNull(url);
        Assert.EndsWith("#section-2", url);
    }

    [Theory]
    [InlineData("https://example.com", "zh-CN")]
    [InlineData("https://example.com", "pt-BR")]
    [InlineData("https://example.com", "ES")]
    public void Build_AcceptsRegionLanguages(string input, string language)
    {
        Assert.NotNull(TranslateUrl.Build(input, language));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("file:///C:/secret.html")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://localhost:5000/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("https://already.translate.goog/page?_x_tr_sl=auto")]
    [InlineData("https://translate.google.com/?sl=auto")]
    public void Build_RejectsUnsupportedTargets(string? input)
    {
        Assert.Null(TranslateUrl.Build(input, "es"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("english")]
    [InlineData("e")]
    [InlineData("es_ES")]
    [InlineData("<script>")]
    public void Build_RejectsInvalidLanguage(string language)
    {
        Assert.Null(TranslateUrl.Build("https://example.com", language));
    }

    [Fact]
    public void IsTranslated_DetectsProxyHosts()
    {
        Assert.True(TranslateUrl.IsTranslated("https://example-com.translate.goog/page"));
        Assert.False(TranslateUrl.IsTranslated("https://example.com/page"));
        Assert.False(TranslateUrl.IsTranslated("not a url"));
        Assert.False(TranslateUrl.IsTranslated(null));
    }

    [Fact]
    public void Languages_HaveUniqueCodesAndLabels()
    {
        Assert.Equal(
            TranslateUrl.Languages.Count,
            TranslateUrl.Languages.Select(l => l.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        Assert.All(TranslateUrl.Languages, l => Assert.False(string.IsNullOrWhiteSpace(l.Label)));
        Assert.Equal("Translate", TranslateUrl.LanguageLabel(null));
        Assert.Equal("Spanish", TranslateUrl.LanguageLabel("ES"));
        Assert.Equal("xx", TranslateUrl.LanguageLabel("xx"));
    }

    [Theory]
    [InlineData("en", true)]
    [InlineData("es-419", true)]
    [InlineData("zh-hant", true)]
    [InlineData("en_US", false)]
    [InlineData("toolongcode", false)]
    public void TryNormalizeLanguage_ValidatesShape(string input, bool expected)
    {
        Assert.Equal(expected, TranslateUrl.TryNormalizeLanguage(input, out _));
    }
}

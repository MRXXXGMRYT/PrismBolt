using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class SiteOriginTests
{
    [Theory]
    [InlineData("https://Example.COM/path?q=1", "https://example.com")]
    [InlineData("http://EXAMPLE.com:8080/a/b", "http://example.com:8080")]
    [InlineData("  https://sub.example.test/  ", "https://sub.example.test")]
    public void TryGetOrigin_NormalizesWebUrls(string url, string expected)
    {
        Assert.True(SiteOrigin.TryGetOrigin(url, out var origin));
        Assert.Equal(expected, origin);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("about:blank")]
    [InlineData("file:///C:/temp/a.html")]
    [InlineData("javascript:alert(1)")]
    [InlineData("prismbolt://home")]
    public void TryGetOrigin_RejectsNonWebUrls(string? url)
    {
        Assert.False(SiteOrigin.TryGetOrigin(url, out var origin));
        Assert.Equal(string.Empty, origin);
    }

    [Fact]
    public void IsSameOrigin_ComparesNormalizedOrigins()
    {
        Assert.True(SiteOrigin.IsSameOrigin("https://Example.com/a", "https://example.com/b"));
        Assert.False(SiteOrigin.IsSameOrigin("https://example.com/a", "http://example.com/a"));
        Assert.False(SiteOrigin.IsSameOrigin("https://example.com/a", "https://other.example/a"));
        Assert.False(SiteOrigin.IsSameOrigin(null, "https://example.com/"));
    }
}

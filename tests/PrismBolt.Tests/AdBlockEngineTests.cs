using PrismBolt.Core.AdBlock;

namespace PrismBolt.Tests;

public sealed class AdBlockEngineTests
{
    private static readonly Uri Document = new("https://news.example.com/article");
    private static readonly Uri DocumentRoot = new("https://example.com/");

    private static AdBlockEngine Build(params string[] rules) =>
        AdBlockEngine.Build(rules, _ => { });

    [Fact]
    public void HostAnchoredRule_BlocksMatchingHostAndSubdomains()
    {
        var engine = Build("||ads.example.com^");

        Assert.True(engine.ShouldBlock(
            new Uri("https://ads.example.com/banner.js"),
            Document,
            AdBlockResourceType.Script));

        Assert.True(engine.ShouldBlock(
            new Uri("https://sub.ads.example.com/pixel"),
            Document,
            AdBlockResourceType.Image));

        Assert.False(engine.ShouldBlock(
            new Uri("https://safe.example.com/banner.js"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void HostAnchor_DoesNotMatchLookalikeDomain()
    {
        var engine = Build("||ads.example.com^");

        Assert.False(engine.ShouldBlock(
            new Uri("https://notads.example.com/x"),
            Document,
            AdBlockResourceType.Script));

        Assert.False(engine.ShouldBlock(
            new Uri("https://ads.example.com.evil.test/x"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void SubstringRule_BlocksAnyUrlContainingText()
    {
        var engine = Build("/pagead/js/adsbygoogle.js");

        Assert.True(engine.ShouldBlock(
            new Uri("https://cdn.example.com/pagead/js/adsbygoogle.js"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void ExceptionRule_AllowsBlockedRequest()
    {
        var engine = Build(
            "||ads.example.com^",
            "@@||ads.example.com/allowed.js");

        Assert.False(engine.ShouldBlock(
            new Uri("https://ads.example.com/allowed.js"),
            Document,
            AdBlockResourceType.Script));

        Assert.True(engine.ShouldBlock(
            new Uri("https://ads.example.com/other.js"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void ImportantRule_BeatsException()
    {
        var engine = Build(
            "||ads.example.com^$important",
            "@@||ads.example.com/allowed.js");

        Assert.True(engine.ShouldBlock(
            new Uri("https://ads.example.com/allowed.js"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void ResourceTypeOption_OnlyBlocksMatchingType()
    {
        var engine = Build("||cdn.example.com/tracker$image");

        Assert.True(engine.ShouldBlock(
            new Uri("https://cdn.example.com/tracker"),
            Document,
            AdBlockResourceType.Image));

        Assert.False(engine.ShouldBlock(
            new Uri("https://cdn.example.com/tracker"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void NegatedTypeOption_BlocksEverythingElse()
    {
        var engine = Build("||cdn.example.com/asset$~image");

        Assert.False(engine.ShouldBlock(
            new Uri("https://cdn.example.com/asset"),
            Document,
            AdBlockResourceType.Image));

        Assert.True(engine.ShouldBlock(
            new Uri("https://cdn.example.com/asset"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void DomainOption_OnlyAppliesOnListedSites()
    {
        var engine = Build("||tracker.test^$domain=on.example.com");

        Assert.True(engine.ShouldBlock(
            new Uri("https://tracker.test/x"),
            new Uri("https://on.example.com/page"),
            AdBlockResourceType.Script));

        Assert.False(engine.ShouldBlock(
            new Uri("https://tracker.test/x"),
            new Uri("https://off.example.com/page"),
            AdBlockResourceType.Script));

        Assert.False(engine.ShouldBlock(
            new Uri("https://tracker.test/x"),
            null,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void NegatedDomainOption_SkipsListedSites()
    {
        var engine = Build("||tracker.test^$domain=~quiet.example.com");

        Assert.False(engine.ShouldBlock(
            new Uri("https://tracker.test/x"),
            new Uri("https://quiet.example.com/page"),
            AdBlockResourceType.Script));

        Assert.True(engine.ShouldBlock(
            new Uri("https://tracker.test/x"),
            new Uri("https://other.example.com/page"),
            AdBlockResourceType.Script));
    }

    [Fact]
    public void ThirdPartyOption_ComparesRegistrableDomains()
    {
        var engine = Build("||tracker.test^$third-party");

        Assert.True(engine.ShouldBlock(
            new Uri("https://tracker.test/x"),
            Document,
            AdBlockResourceType.Script));

        // First-party requests are not blocked.
        Assert.False(engine.ShouldBlock(
            new Uri("https://tracker.test/x"),
            new Uri("https://tracker.test/page"),
            AdBlockResourceType.Script));

        var firstParty = Build("||tracker.test^$~third-party");
        Assert.False(firstParty.ShouldBlock(
            new Uri("https://tracker.test/x"),
            Document,
            AdBlockResourceType.Script));

        Assert.True(firstParty.ShouldBlock(
            new Uri("https://tracker.test/x"),
            new Uri("https://tracker.test/page"),
            AdBlockResourceType.Script));
    }

    [Fact]
    public void ThirdParty_IgnoresSubdomainsAndMultiLevelSuffixes()
    {
        Assert.False(AdBlockEngine.IsThirdParty("cdn.example.com", "www.example.com"));
        Assert.True(AdBlockEngine.IsThirdParty("cdn.example.net", "www.example.com"));
        Assert.False(AdBlockEngine.IsThirdParty("cdn.example.co.uk", "www.example.co.uk"));
        Assert.True(AdBlockEngine.IsThirdParty("example.co.uk", "www.example.com"));
        Assert.Equal("example.co.uk", AdBlockEngine.RegistrableDomain("a.example.co.uk"));
    }

    [Fact]
    public void UnsupportedModifier_DropsRuleInsteadOfOverBlocking()
    {
        var engine = Build(
            "||collect.test^$csp=script-src 'none'",
            "||redirect.test^$redirect=noop.js");

        Assert.False(engine.ShouldBlock(
            new Uri("https://collect.test/track"),
            Document,
            AdBlockResourceType.Script));

        Assert.False(engine.ShouldBlock(
            new Uri("https://redirect.test/track"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void BadFilterRule_RemovesMatchingBlockRule()
    {
        var engine = Build(
            "||ads.example.com^",
            "||ads.example.com^$badfilter");

        Assert.False(engine.ShouldBlock(
            new Uri("https://ads.example.com/x"),
            Document,
            AdBlockResourceType.Script));
    }

    [Fact]
    public void CommentsAndMetadata_AreIgnored()
    {
        var engine = AdBlockEngine.Build(
        [
            "[Adblock Plus 2.0]",
            "! Title: EasyList",
            "! Checksum: abc",
            "||ads.example.com^",
        ]);

        Assert.Equal(1, engine.NetworkRuleCount);
        Assert.True(engine.ShouldBlock(
            new Uri("https://ads.example.com/x"),
            Document,
            AdBlockResourceType.Other));
    }

    [Fact]
    public void RegexForm_HandlesWildcardsAndAnchors()
    {
        var engine = Build(
            "/banner*/ad.js",
            "|https://exact.test/path|");

        Assert.True(engine.ShouldBlock(
            new Uri("https://cdn.test/banner-300/ad.js"),
            Document,
            AdBlockResourceType.Script));

        Assert.True(engine.ShouldBlock(
            new Uri("https://exact.test/path"),
            Document,
            AdBlockResourceType.Other));

        Assert.False(engine.ShouldBlock(
            new Uri("https://exact.test/path/more"),
            Document,
            AdBlockResourceType.Other));
    }

    [Fact]
    public void CosmeticRules_CompilePerHostAndRespectExceptions()
    {
        var engine = Build(
            "example.com##.ad-banner",
            "example.com##.sidebar-ad",
            "example.com#@#.sidebar-ad",
            "##.generic-ad",
            "other.test##.other-only");

        var css = engine.BuildCosmeticCss("news.example.com");
        Assert.Contains(".ad-banner{display:none !important}", css);
        Assert.Contains(".generic-ad{display:none !important}", css);
        Assert.DoesNotContain(".sidebar-ad", css);
        Assert.DoesNotContain(".other-only", css);

        var other = engine.BuildCosmeticCss("other.test");
        Assert.Contains(".other-only{display:none !important}", other);
        Assert.Contains(".generic-ad{display:none !important}", other);
        Assert.DoesNotContain(".ad-banner", other);
    }

    [Fact]
    public void CosmeticExceptions_UseDomainExclusion()
    {
        var engine = Build("example.com,~quiet.example.com##.promo");

        Assert.True(engine.HasCosmeticRules("example.com"));
        Assert.False(engine.HasCosmeticRules("quiet.example.com"));
        Assert.False(engine.HasCosmeticRules("unrelated.test"));
    }

    [Fact]
    public void ExtendedCosmeticSyntax_IsSkipped()
    {
        var engine = Build(
            "example.com#?#.ad:has(.sponsor)",
            "example.com#$#body { color: red }",
            "example.com##+js(set-constant, foo, false)",
            "example.com##.plain");

        var css = engine.BuildCosmeticCss("example.com");
        Assert.Contains(".plain", css);
        Assert.DoesNotContain("sponsor", css);
        Assert.DoesNotContain("+js(", css);
    }

    [Fact]
    public void EmptyEngine_BlocksNothing()
    {
        Assert.False(AdBlockEngine.Empty.ShouldBlock(
            new Uri("https://ads.example.com/x"),
            DocumentRoot,
            AdBlockResourceType.Script));

        Assert.Equal(string.Empty, AdBlockEngine.Empty.BuildCosmeticCss("example.com"));
        Assert.False(AdBlockEngine.Empty.HasCosmeticRules("example.com"));
    }

    [Fact]
    public void Build_CombinedListsMergeRules()
    {
        var engine = AdBlockEngine.Build(
            ["||tracker.easylist.test^"],
            ["||tracker.easyprivacy.test^"]);

        Assert.True(engine.ShouldBlock(
            new Uri("https://tracker.easylist.test/x"),
            Document,
            AdBlockResourceType.Other));

        Assert.True(engine.ShouldBlock(
            new Uri("https://tracker.easyprivacy.test/x"),
            Document,
            AdBlockResourceType.Other));
    }

    [Fact]
    public void RealEasyListSubset_BuildsAndBlocksKnownPatterns()
    {
        var engine = AdBlockEngine.Build(
        [
            "! EasyList sample",
            "||doubleclick.net^$third-party",
            "||googleadservices.com^",
            "/pagead/js/adsbygoogle.js",
            "||googlesyndication.com^$script,third-party",
            "@@||googlesyndication.com/pagead/show_ads.js$script",
            "##.adsbygoogle",
        ]);

        Assert.True(engine.ShouldBlock(
            new Uri("https://ad.doubleclick.net/ddm/trackimp"),
            Document,
            AdBlockResourceType.Image));

        Assert.True(engine.ShouldBlock(
            new Uri("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js"),
            Document,
            AdBlockResourceType.Script));

        Assert.False(engine.ShouldBlock(
            new Uri("https://pagead2.googlesyndication.com/pagead/show_ads.js"),
            Document,
            AdBlockResourceType.Script));

        Assert.True(engine.NetworkRuleCount >= 5);
        Assert.True(engine.CosmeticRuleCount >= 1);
    }

    [Fact]
    public void NonHttpRequests_AreNotEvaluated()
    {
        var engine = Build("||ads.example.com^");

        Assert.False(engine.ShouldBlock(
            new Uri("data:text/javascript,alert(1)"),
            Document,
            AdBlockResourceType.Script));
    }
}

using System.IO;
using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class FeedParserTests
{
    [Fact]
    public void Parse_Rss2_ReadsItemsWithDatesAndCleansTitle()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0">
              <channel>
                <title>Example Feed</title>
                <item>
                  <title>  First   item  </title>
                  <link>https://example.com/1</link>
                  <pubDate>Mon, 01 Jan 2024 12:00:00 GMT</pubDate>
                </item>
                <item>
                  <title>Second</title>
                  <guid isPermaLink="true">https://example.com/2</guid>
                </item>
                <item>
                  <title>Script link</title>
                  <link>javascript:alert(1)</link>
                </item>
              </channel>
            </rss>
            """;

        var entries = FeedParser.Parse(xml);

        Assert.Equal(2, entries.Count);
        Assert.Equal("First item", entries[0].Title);
        Assert.Equal("https://example.com/1", entries[0].Url);
        Assert.Equal(DateTimeOffset.Parse("2024-01-01T12:00:00Z"), entries[0].PublishedAt);
        Assert.Equal("Second", entries[1].Title);
        Assert.Equal("https://example.com/2", entries[1].Url);
        Assert.Null(entries[1].PublishedAt);
    }

    [Fact]
    public void Parse_Rss2_DuplicateLinksAreSkippedAndLimitApplies()
    {
        const string xml = """
            <rss version="2.0"><channel>
              <item><title>A</title><link>https://example.com/a</link></item>
              <item><title>A again</title><link>https://example.com/a</link></item>
              <item><title>B</title><link>https://example.com/b</link></item>
              <item><title>C</title><link>https://example.com/c</link></item>
            </channel></rss>
            """;

        var entries = FeedParser.Parse(xml, maxEntries: 2);

        Assert.Equal(2, entries.Count);
        Assert.Equal(["https://example.com/a", "https://example.com/b"], entries.Select(e => e.Url));
    }

    [Fact]
    public void Parse_Atom_ReadsAlternateLinksAndUpdatedDates()
    {
        const string xml = """
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Atom</title>
              <entry>
                <title>Atom entry</title>
                <link rel="alternate" type="text/html" href="https://atom.test/post" />
                <updated>2024-02-03T04:05:06Z</updated>
              </entry>
              <entry>
                <title>Self only</title>
                <link rel="self" href="https://atom.test/feed" />
                <link href="https://atom.test/other" />
              </entry>
            </feed>
            """;

        var entries = FeedParser.Parse(xml);

        Assert.Equal(2, entries.Count);
        Assert.Equal("Atom entry", entries[0].Title);
        Assert.Equal("https://atom.test/post", entries[0].Url);
        Assert.Equal(DateTimeOffset.Parse("2024-02-03T04:05:06Z"), entries[0].PublishedAt);
        Assert.Equal("https://atom.test/other", entries[1].Url);
    }

    [Fact]
    public void Parse_Rdf_ReadsTopLevelItems()
    {
        const string xml = """
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"
                     xmlns="http://purl.org/rss/1.0/">
              <channel rdf:about="https://rdf.test/">
                <title>RDF</title>
              </channel>
              <item rdf:about="https://rdf.test/one">
                <title>RDF item</title>
                <link>https://rdf.test/one</link>
                <dc:date xmlns:dc="http://purl.org/dc/elements/1.1/">2024-03-04T05:06:07Z</dc:date>
              </item>
            </rdf:RDF>
            """;

        var entries = FeedParser.Parse(xml);

        Assert.Single(entries);
        Assert.Equal("RDF item", entries[0].Title);
        Assert.Equal("https://rdf.test/one", entries[0].Url);
        Assert.Equal(DateTimeOffset.Parse("2024-03-04T05:06:07Z"), entries[0].PublishedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not xml at all")]
    [InlineData("<html><body>no feed</body></html>")]
    [InlineData("<rss version=\"2.0\"></rss>")]
    public void Parse_InvalidInput_ThrowsInvalidDataException(string? xml)
    {
        Assert.Throws<InvalidDataException>(() => FeedParser.Parse(xml!));
    }

    [Fact]
    public void Parse_Doctype_IsRejected()
    {
        const string xml = """
            <!DOCTYPE rss [<!ENTITY x "boom">]>
            <rss version="2.0"><channel>
              <item><title>&x;</title><link>https://example.com/</link></item>
            </channel></rss>
            """;

        Assert.Throws<InvalidDataException>(() => FeedParser.Parse(xml));
    }
}

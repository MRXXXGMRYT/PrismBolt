using System.IO;
using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class BookmarksImporterTests
{
    [Fact]
    public void ParseHtml_NestedFoldersAndBookmarks()
    {
        const string html = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <TITLE>Bookmarks</TITLE>
            <H1>Bookmarks</H1>
            <DL><p>
                <DT><H3 ADD_DATE="1700000000">Reading</H3>
                <DL><p>
                    <DT><A HREF="https://example.com/a" ADD_DATE="1700000001">Example &amp; Co</A>
                    <DT><A HREF="javascript:void(0)">Bookmarklet</A>
                    <DT><H3>Nested</H3>
                    <DL><p>
                        <DT><A HREF='https://nested.test/'>Nested <b>link</b></A>
                    </DL><p>
                </DL><p>
                <DT><A HREF="https://root.test/">Root</A>
            </DL><p>
            """;

        var roots = BookmarksImporter.ParseHtml(html);

        Assert.Equal(2, roots.Count);
        var folder = roots[0];
        Assert.True(folder.IsFolder);
        Assert.Equal("Reading", folder.Title);
        Assert.Equal(2, folder.Children.Count);
        Assert.Equal("Example & Co", folder.Children[0].Title);
        Assert.Equal("https://example.com/a", folder.Children[0].Url);
        var nested = folder.Children[1];
        Assert.True(nested.IsFolder);
        Assert.Equal("Nested", nested.Title);
        Assert.Single(nested.Children);
        Assert.Equal("Nested link", nested.Children[0].Title);
        Assert.Equal("https://nested.test/", nested.Children[0].Url);
        Assert.Equal("Root", roots[1].Title);
        Assert.Equal("https://root.test/", roots[1].Url);
    }

    [Fact]
    public void ParseJson_ChromiumRoots_ProducesFoldersAndUrls()
    {
        const string json = """
            {
              "checksum": "abc",
              "roots": {
                "bookmark_bar": {
                  "type": "folder",
                  "name": "Bookmarks bar",
                  "children": [
                    { "type": "url", "name": "Example", "url": "https://example.com/" },
                    {
                      "type": "folder",
                      "name": "Sub",
                      "children": [
                        { "type": "url", "name": "Sub link", "url": "https://sub.test/" }
                      ]
                    }
                  ]
                },
                "other": { "type": "folder", "name": "Other bookmarks", "children": [] },
                "synced": {
                  "type": "folder",
                  "name": "Mobile bookmarks",
                  "children": [
                    { "type": "url", "name": "Mobile", "url": "https://m.test/" },
                    { "type": "url", "name": "Bad", "url": "chrome://settings" }
                  ]
                }
              },
              "version": 1
            }
            """;

        var roots = BookmarksImporter.ParseJson(json);

        Assert.Equal(2, roots.Count);
        Assert.Equal("Bookmarks bar", roots[0].Title);
        Assert.True(roots[0].IsFolder);
        Assert.Equal(2, roots[0].Children.Count);
        Assert.Equal("Sub", roots[0].Children[1].Title);
        Assert.Equal("https://sub.test/", roots[0].Children[1].Children[0].Url);
        Assert.Equal("Mobile bookmarks", roots[1].Title);
        Assert.Single(roots[1].Children);
        Assert.Equal("https://m.test/", roots[1].Children[0].Url);
    }

    [Fact]
    public void Parse_AutoDetectsJsonAndHtml()
    {
        const string json = """{ "type": "url", "name": "One", "url": "https://one.test/" }""";
        const string html = """<DL><p><DT><A HREF="https://two.test/">Two</A></DL>""";

        Assert.Equal("https://one.test/", BookmarksImporter.Parse(json).Single().Url);
        Assert.Equal("https://two.test/", BookmarksImporter.Parse(html).Single().Url);
        Assert.Empty(BookmarksImporter.Parse("   "));
    }

    [Fact]
    public void ParseJson_Malformed_ThrowsInvalidDataException()
    {
        Assert.Throws<InvalidDataException>(() => BookmarksImporter.ParseJson("{ not json"));
    }

    [Fact]
    public async Task ParseFileAsync_ReadsContent()
    {
        var path = Path.Combine(Path.GetTempPath(), "PrismBoltTests", Guid.NewGuid().ToString("N") + ".html");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await File.WriteAllTextAsync(path, """<DL><p><DT><A HREF="https://file.test/">From file</A></DL>""");
            var roots = await BookmarksImporter.ParseFileAsync(path);
            Assert.Equal("https://file.test/", roots.Single().Url);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
        }
    }
}

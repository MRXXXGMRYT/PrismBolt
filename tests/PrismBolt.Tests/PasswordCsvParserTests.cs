using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class PasswordCsvParserTests
{
    [Fact]
    public void Parse_GoogleCsvHeader()
    {
        var csv = """
            name,url,username,password,note
            Example,https://example.com/login,alice,secret1,first
            Bank,https://bank.test, bob ,hunter2,
            """;

        var result = PasswordCsvParser.Parse(csv);

        Assert.Null(result.Error);
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal("Example", result.Entries[0].Title);
        Assert.Equal("https://example.com", result.Entries[0].Origin);
        Assert.Equal("alice", result.Entries[0].Username);
        Assert.Equal("secret1", result.Entries[0].Password);
        Assert.Equal("first", result.Entries[0].Notes);
        Assert.Equal("bob", result.Entries[1].Username);
    }

    [Fact]
    public void Parse_QuotedFieldsWithCommasAndNewlines()
    {
        var csv = "name,url,username,password,note\n" +
                  "\"Big, Corp\",https://example.com,a,\"p,a,s,s\",\"line1\nline2\"\n";

        var result = PasswordCsvParser.Parse(csv);

        Assert.Single(result.Entries);
        Assert.Equal("Big, Corp", result.Entries[0].Title);
        Assert.Equal("p,a,s,s", result.Entries[0].Password);
        Assert.Equal("line1\nline2", result.Entries[0].Notes);
    }

    [Fact]
    public void Parse_EscapedQuotes()
    {
        var result = PasswordCsvParser.Parse("name,url,username,password\n\"A \"\"quoted\"\" name\",https://example.com,u,p");

        Assert.Single(result.Entries);
        Assert.Equal("A \"quoted\" name", result.Entries[0].Title);
    }

    [Fact]
    public void Parse_AddsHttpsWhenSchemeMissing()
    {
        var result = PasswordCsvParser.Parse("name,url,username,password\nX,example.com,u,p");

        Assert.Single(result.Entries);
        Assert.Equal("https://example.com", result.Entries[0].Origin);
    }

    [Fact]
    public void Parse_AlternateHeaderNames()
    {
        var result = PasswordCsvParser.Parse("title,website,login,password,notes\nX,https://example.com,u,p,n");

        Assert.Single(result.Entries);
        Assert.Equal("X", result.Entries[0].Title);
        Assert.Equal("u", result.Entries[0].Username);
        Assert.Equal("n", result.Entries[0].Notes);
    }

    [Fact]
    public void Parse_HeaderlessUsesColumnOrder()
    {
        var result = PasswordCsvParser.Parse("X,https://example.com,u,p,n");

        Assert.Single(result.Entries);
        Assert.Equal("X", result.Entries[0].Title);
        Assert.Equal("https://example.com", result.Entries[0].Origin);
    }

    [Fact]
    public void Parse_SkipsRowsWithoutUrlOrPasswordAndDeduplicates()
    {
        var csv = """
            name,url,username,password
            Good,https://example.com,u,p
            Dup,https://example.com,u,other
            NoUrl,,u,p
            NoPassword,https://example.com,u2,
            """;

        var result = PasswordCsvParser.Parse(csv);

        Assert.Single(result.Entries);
        Assert.Equal(2, result.Skipped);
        Assert.Equal(1, result.Duplicates);
    }

    [Fact]
    public void Parse_RejectsNonHttpRows()
    {
        var result = PasswordCsvParser.Parse("name,url,username,password\nBad,javascript:alert(1),u,p");

        Assert.NotNull(result.Error);
        Assert.Empty(result.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("name,url,username,password")]
    public void Parse_EmptyInputReturnsError(string? csv)
    {
        var result = PasswordCsvParser.Parse(csv);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Entries);
    }

    [Fact]
    public void Parse_StripsUtf8Bom()
    {
        var result = PasswordCsvParser.Parse("\uFEFFname,url,username,password\nX,https://example.com,u,p");

        Assert.Null(result.Error);
        Assert.Single(result.Entries);
    }

    [Fact]
    public void ParseRows_Rfc4180Behavior()
    {
        var rows = PasswordCsvParser.ParseRows("a,b\n\"c,d\",e\n\"f\"\"g\",\"h\"\n");

        Assert.Equal(3, rows.Count);
        Assert.Equal(["a", "b"], rows[0]);
        Assert.Equal(["c,d", "e"], rows[1]);
        Assert.Equal(["f\"g", "h"], rows[2]);
    }
}

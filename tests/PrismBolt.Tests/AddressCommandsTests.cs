using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class AddressCommandsTests
{
    [Theory]
    [InlineData(":settings", "settings")]
    [InlineData(":prefs", "settings")]
    [InlineData(":options", "settings")]
    [InlineData(":history", "history")]
    [InlineData(":downloads", "downloads")]
    [InlineData(":bookmarks", "bookmarks")]
    [InlineData(":pins", "pins")]
    [InlineData(":extensions", "extensions")]
    [InlineData(":passwords", "passwords")]
    [InlineData(":vault", "passwords")]
    [InlineData(":capture", "capture")]
    [InlineData(":translate", "translate")]
    [InlineData(":private", "private")]
    [InlineData(":home", "home")]
    [InlineData("  :HISTORY  ", "history")]
    public void TryParse_RecognizesCommandsAndAliases(string input, string expectedId)
    {
        Assert.True(AddressCommands.TryParse(input, out var command, out var argument));
        Assert.Equal(expectedId, command.Id);
        Assert.Equal(string.Empty, argument);
    }

    [Theory]
    [InlineData(":translate es", "translate", "es")]
    [InlineData(":capture full", "capture", "full")]
    [InlineData(":history  1990", "history", "1990")]
    public void TryParse_SplitsArgument(string input, string expectedId, string expectedArgument)
    {
        Assert.True(AddressCommands.TryParse(input, out var command, out var argument));
        Assert.Equal(expectedId, command.Id);
        Assert.Equal(expectedArgument, argument);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(":")]
    [InlineData("   :   ")]
    [InlineData("history")]
    [InlineData("https://example.com/:history")]
    [InlineData(":unknown")]
    public void TryParse_RejectsNonCommands(string input)
    {
        Assert.False(AddressCommands.TryParse(input, out _, out _));
    }

    [Fact]
    public void Match_EmptyFragmentListsEverything()
    {
        Assert.Equal(AddressCommands.All.Count, AddressCommands.Match(":").Count);
        Assert.Equal(AddressCommands.All.Count, AddressCommands.Match(":  ").Count);
    }

    [Fact]
    public void Match_PrefixFiltersByAlias()
    {
        var matches = AddressCommands.Match(":hist");
        Assert.Single(matches);
        Assert.Equal("history", matches[0].Id);

        var media = AddressCommands.Match(":me");
        Assert.Contains(media, c => c.Id == "playing");
    }

    [Fact]
    public void Match_NonColonInputReturnsEmpty()
    {
        Assert.Empty(AddressCommands.Match("hist"));
        Assert.Empty(AddressCommands.Match(null));
    }

    [Fact]
    public void EveryCommand_HasUniqueIdAndAliases()
    {
        var ids = AddressCommands.All.Select(c => c.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var aliases = AddressCommands.All.SelectMany(c => c.Aliases).ToList();
        Assert.Equal(aliases.Count, aliases.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(AddressCommands.All, c => Assert.NotEmpty(c.Label));
        Assert.All(AddressCommands.All, c => Assert.NotEmpty(c.Description));
    }
}

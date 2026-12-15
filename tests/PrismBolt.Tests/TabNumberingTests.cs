using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class TabNumberingTests
{
    [Fact]
    public void Compute_ReturnsOneBasedVisualPositions()
    {
        var map = TabNumbering.Compute(new[] { "a", "b", "c" });

        Assert.Equal(1, map["a"]);
        Assert.Equal(2, map["b"]);
        Assert.Equal(3, map["c"]);
    }

    [Fact]
    public void Compute_AfterClose_RenumbersByPosition()
    {
        var map = TabNumbering.Compute(new[] { "a", "c" });

        Assert.Equal(1, map["a"]);
        Assert.Equal(2, map["c"]);
        Assert.False(map.ContainsKey("b"));
    }

    [Fact]
    public void Compute_EmptyList_ReturnsEmptyMap()
    {
        Assert.Empty(TabNumbering.Compute(Array.Empty<int>()));
    }

    [Fact]
    public void Compute_NullList_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => TabNumbering.Compute<string>(null!));
    }

    [Theory]
    [InlineData(2, 5, 2)]
    [InlineData(10, 3, 3)]
    [InlineData(-4, 3, 0)]
    [InlineData(4, 0, 0)]
    public void ReinsertIndex_ClampsIntoCurrentList(int savedPosition, int currentCount, int expected)
    {
        Assert.Equal(expected, TabNumbering.ReinsertIndex(savedPosition, currentCount));
    }

    [Theory]
    [InlineData(0, 3, 0)]
    [InlineData(2, 3, 2)]
    [InlineData(5, 3, 2)]
    [InlineData(0, 1, 0)]
    public void NextActiveIndexAfterClose_ClampsToRemainingTabs(int closedIndex, int countAfterClose, int expected)
    {
        Assert.Equal(expected, TabNumbering.NextActiveIndexAfterClose(closedIndex, countAfterClose));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void NextActiveIndexAfterClose_NoTabsRemain_ReturnsNull(int closedIndex)
    {
        Assert.Null(TabNumbering.NextActiveIndexAfterClose(closedIndex, 0));
    }
}

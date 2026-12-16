using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class TabGroupRepositoryTests
{
    [Fact]
    public async Task Create_List_Update_Delete_RoundTrip()
    {
        using var db = new TestDatabase();
        var repo = new TabGroupRepository(db.Database);

        var spaces = new SpaceRepository(db.Database);
        var other = await spaces.CreateAsync("Other");
        var first = await repo.CreateAsync("default", "Research", "#FFAA00AA");
        var second = await repo.CreateAsync("default", "News");
        await repo.CreateAsync(other.Id, "Elsewhere");

        Assert.True(first.Id > 0);
        Assert.Equal(0, first.Position);
        Assert.Equal(1, second.Position);
        Assert.Equal("#FFAA00AA", first.Color);
        Assert.False(first.Collapsed);

        var listed = await repo.ListBySpaceAsync("default");
        Assert.Equal(["Research", "News"], listed.Select(g => g.Name));

        first.Collapsed = true;
        first.Name = "Deep Research";
        first.Position = 5;
        Assert.True(await repo.UpdateAsync(first));
        var updated = (await repo.ListBySpaceAsync("default")).First(g => g.Id == first.Id);
        Assert.True(updated.Collapsed);
        Assert.Equal("Deep Research", updated.Name);
        Assert.Equal(5, updated.Position);

        Assert.True(await repo.DeleteAsync(second.Id));
        Assert.False(await repo.DeleteAsync(second.Id));
        Assert.Single(await repo.ListBySpaceAsync("default"));
    }

    [Fact]
    public async Task Create_BlankNameThrows()
    {
        using var db = new TestDatabase();
        var repo = new TabGroupRepository(db.Database);

        await Assert.ThrowsAsync<ArgumentException>(() => repo.CreateAsync("default", " "));
    }
}

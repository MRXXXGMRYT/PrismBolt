using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class SpaceRepositoryTests
{
    [Fact]
    public async Task List_ReturnsSeededDefaultSpace()
    {
        using var db = new TestDatabase();
        var repo = new SpaceRepository(db.Database);

        var spaces = await repo.ListAsync();

        Assert.Single(spaces);
        Assert.Equal("default", spaces[0].Id);
        Assert.Equal("Default", spaces[0].Name);
    }

    [Fact]
    public async Task Create_Update_Reorder_Delete_RoundTrip()
    {
        using var db = new TestDatabase();
        var repo = new SpaceRepository(db.Database);

        var work = await repo.CreateAsync("Work", "#FF3366FF");
        var play = await repo.CreateAsync("Play");
        var listed = await repo.ListAsync();

        Assert.Equal(["default", work.Id, play.Id], listed.Select(s => s.Id));
        Assert.Equal(1, work.Position);
        Assert.Equal(2, play.Position);
        Assert.Equal("#FFFFFFFF", play.Color);

        work.Name = "Work Stuff";
        work.Color = "#FF00AA00";
        work.Position = 2;
        Assert.True(await repo.UpdateAsync(work));
        var updated = await repo.GetAsync(work.Id);
        Assert.NotNull(updated);
        Assert.Equal("Work Stuff", updated!.Name);
        Assert.Equal("#FF00AA00", updated.Color);
        Assert.Equal(2, updated.Position);

        var getMissing = await repo.GetAsync("missing");
        Assert.Null(getMissing);

        await repo.ReorderAsync([play.Id, work.Id, "default"]);
        var reordered = await repo.ListAsync();
        Assert.Equal([play.Id, work.Id, "default"], reordered.Select(s => s.Id));
        Assert.Equal([0, 1, 2], reordered.Select(s => s.Position));

        Assert.True(await repo.DeleteAsync(play.Id));
        Assert.Null(await repo.GetAsync(play.Id));
        Assert.False(await repo.DeleteAsync(play.Id));
    }

    [Fact]
    public async Task Delete_DefaultSpaceThrows()
    {
        using var db = new TestDatabase();
        var repo = new SpaceRepository(db.Database);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.DeleteAsync("default"));
    }

    [Fact]
    public async Task Create_BlankNameThrows_AndLongNameIsTrimmed()
    {
        using var db = new TestDatabase();
        var repo = new SpaceRepository(db.Database);

        await Assert.ThrowsAsync<ArgumentException>(() => repo.CreateAsync("  "));
        var longName = new string('a', 60);
        var created = await repo.CreateAsync(longName);
        Assert.Equal(50, created.Name.Length);
    }

    [Fact]
    public async Task DeleteSpace_CascadesGroupsAndPins()
    {
        using var db = new TestDatabase();
        var spaces = new SpaceRepository(db.Database);
        var groups = new TabGroupRepository(db.Database);
        var pins = new PinRepository(db.Database);
        var space = await spaces.CreateAsync("Temporary");
        await groups.CreateAsync(space.Id, "Group");
        await pins.CreateLinkAsync(space.Id, null, "Link", "https://example.com/");

        Assert.True(await spaces.DeleteAsync(space.Id));

        Assert.Empty(await groups.ListBySpaceAsync(space.Id));
        Assert.Empty(await pins.ListBySpaceAsync(space.Id));
    }
}

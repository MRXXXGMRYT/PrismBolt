using PrismBolt.Core.Models;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class DownloadRepositoryTests
{
    private static DownloadRecord Record(string name, int minute, DownloadState state = DownloadState.InProgress) => new()
    {
        Url = $"https://example.com/{name}",
        FileName = name + ".bin",
        TargetPath = $@"C:\Downloads\{name}.bin",
        TotalBytes = 100,
        ReceivedBytes = 0,
        State = state,
        StartedAt = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000 + minute * 60_000L),
    };

    [Fact]
    public async Task Add_UpdateProgress_Complete_AndList()
    {
        using var db = new TestDatabase();
        var repo = new DownloadRepository(db.Database);
        var first = await repo.AddAsync(Record("first", 0));
        var second = await repo.AddAsync(Record("second", 1));
        Assert.True(first.Id > 0);
        Assert.Equal(0, first.ProgressPercent);

        await repo.UpdateProgressAsync(first.Id, 40, 100);
        var mid = await repo.GetAsync(first.Id);
        Assert.Equal(40, mid!.ReceivedBytes);
        Assert.Equal(100, mid.TotalBytes);
        Assert.Equal(40, mid.ProgressPercent);

        await repo.CompleteAsync(first.Id, success: true);
        var done = await repo.GetAsync(first.Id);
        Assert.Equal(DownloadState.Completed, done!.State);
        Assert.Equal(100, done.ProgressPercent);
        Assert.NotNull(done.CompletedAt);

        await repo.CompleteAsync(second.Id, success: false);
        Assert.Equal(DownloadState.Failed, (await repo.GetAsync(second.Id))!.State);

        var list = await repo.ListAsync();
        Assert.Equal([second.Id, first.Id], list.Select(d => d.Id));
    }

    [Fact]
    public async Task Cancel_OnlyAffectsInProgress_AndClearFinishedKeepsActive()
    {
        using var db = new TestDatabase();
        var repo = new DownloadRepository(db.Database);
        var active = await repo.AddAsync(Record("active", 0));
        var done = await repo.AddAsync(Record("done", 1));
        var cancel = await repo.AddAsync(Record("cancel", 2));
        await repo.CompleteAsync(done.Id, success: true);

        await repo.CancelAsync(cancel.Id);
        Assert.Equal(DownloadState.Cancelled, (await repo.GetAsync(cancel.Id))!.State);
        Assert.NotNull((await repo.GetAsync(cancel.Id))!.CompletedAt);

        await repo.CancelAsync(done.Id);
        Assert.Equal(DownloadState.Completed, (await repo.GetAsync(done.Id))!.State);

        Assert.Equal(2, await repo.ClearFinishedAsync());
        var remaining = await repo.ListAsync();
        Assert.Single(remaining);
        Assert.Equal(active.Id, remaining[0].Id);

        Assert.True(await repo.RemoveAsync(active.Id));
        Assert.False(await repo.RemoveAsync(active.Id));
        Assert.Empty(await repo.ListAsync());
    }

    [Fact]
    public async Task Add_BlankUrlThrows()
    {
        using var db = new TestDatabase();
        var repo = new DownloadRepository(db.Database);

        await Assert.ThrowsAsync<ArgumentException>(() => repo.AddAsync(new DownloadRecord()));
    }
}

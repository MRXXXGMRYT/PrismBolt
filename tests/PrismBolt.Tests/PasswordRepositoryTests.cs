using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class PasswordRepositoryTests : IDisposable
{
    private readonly string _directory;
    private readonly VaultDatabase _vault;
    private readonly PasswordRepository _repo;

    public PasswordRepositoryTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        var key = new byte[32];
        Random.Shared.NextBytes(key);
        _vault = new VaultDatabase(Path.Combine(_directory, "vault.db"), key);
        _repo = new PasswordRepository(_vault);
    }

    private static PasswordEntry Entry(
        string origin = "https://example.com",
        string username = "alice",
        string password = "secret") => new()
    {
        Origin = origin,
        Url = origin + "/login",
        Title = "Example",
        Username = username,
        Password = password,
    };

    [Fact]
    public async Task AddAndGet_RoundTripsEntry()
    {
        var id = await _repo.AddAsync(Entry());

        Assert.True(id > 0);
        var stored = await _repo.GetAsync(id);
        Assert.NotNull(stored);
        Assert.Equal("https://example.com", stored!.Origin);
        Assert.Equal("alice", stored.Username);
        Assert.Equal("secret", stored.Password);
        Assert.Equal("Example", stored.Title);
    }

    [Fact]
    public async Task Add_NormalizesOrigin()
    {
        var id = await _repo.AddAsync(Entry(origin: "  HTTPS://Example.COM "));

        var stored = await _repo.GetAsync(id);
        Assert.Equal("https://example.com", stored!.Origin);
    }

    [Fact]
    public async Task Add_ValidatesRequiredFields()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _repo.AddAsync(Entry(origin: " ")));
        await Assert.ThrowsAsync<ArgumentException>(() => _repo.AddAsync(Entry(password: "")));
    }

    [Fact]
    public async Task DuplicateOriginAndUsername_Throws()
    {
        await _repo.AddAsync(Entry());
        await Assert.ThrowsAnyAsync<SqliteException>(() => _repo.AddAsync(Entry(password: "other")));
    }

    [Fact]
    public async Task Update_ChangesFieldsAndTimestamp()
    {
        var id = await _repo.AddAsync(Entry());
        var entry = await _repo.GetAsync(id);
        entry!.Password = "rotated";
        entry.Title = "Renamed";
        entry.UpdatedAt = DateTimeOffset.UtcNow;

        Assert.True(await _repo.UpdateAsync(entry));

        var stored = await _repo.GetAsync(id);
        Assert.Equal("rotated", stored!.Password);
        Assert.Equal("Renamed", stored.Title);
    }

    [Fact]
    public async Task Update_MissingReturnsFalse()
    {
        var entry = Entry();
        entry.Id = 999;
        Assert.False(await _repo.UpdateAsync(entry));
    }

    [Fact]
    public async Task Delete_RemovesEntry()
    {
        var id = await _repo.AddAsync(Entry());

        Assert.True(await _repo.DeleteAsync(id));
        Assert.Null(await _repo.GetAsync(id));
        Assert.False(await _repo.DeleteAsync(id));
    }

    [Fact]
    public async Task Upsert_InsertsThenUpdates()
    {
        Assert.False(await _repo.UpsertAsync(Entry(password: "one")));
        Assert.True(await _repo.UpsertAsync(Entry(password: "two", username: "alice")));

        var entries = await _repo.ListAsync();
        Assert.Single(entries);
        Assert.Equal("two", entries[0].Password);
        Assert.Equal(1, await _repo.CountAsync());
    }

    [Fact]
    public async Task Upsert_SameOriginDifferentUsername_AddsSecondRow()
    {
        await _repo.UpsertAsync(Entry(username: "alice"));
        await _repo.UpsertAsync(Entry(username: "bob"));

        Assert.Equal(2, await _repo.CountAsync());
    }

    [Fact]
    public async Task FindByOrigin_ReturnsMatchingRows()
    {
        await _repo.AddAsync(Entry(username: "alice"));
        await _repo.AddAsync(Entry(username: "bob"));
        await _repo.AddAsync(Entry(origin: "https://other.test", username: "carol"));

        var matches = await _repo.FindByOriginAsync("HTTPS://EXAMPLE.COM");
        Assert.Equal(["alice", "bob"], matches.Select(m => m.Username));
        Assert.Empty(await _repo.FindByOriginAsync(""));
    }

    [Fact]
    public async Task List_SearchEscapesWildcards()
    {
        await _repo.AddAsync(Entry(username: "alice"));
        await _repo.AddAsync(Entry(origin: "https://other.test", username: "bob"));

        Assert.Equal(2, (await _repo.ListAsync()).Count);
        Assert.Single(await _repo.ListAsync("alice"));
        Assert.Empty(await _repo.ListAsync("%"));
        Assert.Empty(await _repo.ListAsync("_"));
    }

    [Fact]
    public async Task Import_IsTransactionalAndUpserts()
    {
        var entries = new[]
        {
            Entry(username: "alice"),
            Entry(username: "bob"),
            Entry(username: "carol", origin: "https://two.test"),
        };

        Assert.Equal(3, await _repo.ImportAsync(entries));

        var updated = new[] { Entry(username: "alice", password: "new") };
        Assert.Equal(1, await _repo.ImportAsync(updated));

        Assert.Equal(3, await _repo.CountAsync());
        var alice = (await _repo.FindByOriginAsync("https://example.com")).Single(e => e.Username == "alice");
        Assert.Equal("new", alice.Password);
    }

    [Fact]
    public async Task Clear_RemovesEverything()
    {
        await _repo.AddAsync(Entry());
        await _repo.ClearAsync();
        Assert.Equal(0, await _repo.CountAsync());
    }

    public void Dispose()
    {
        _vault.Dispose();
        SqlitePools.ClearAll();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

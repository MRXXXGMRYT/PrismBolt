using PrismBolt.Core.Sync;

namespace PrismBolt.Tests;

public sealed class SyncStoreTests : IDisposable
{
    private readonly string _tempDirectory;

    public SyncStoreTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", "sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void FolderSyncStore_WriteRead_RoundTripsAndKeepsBackup()
    {
        var folder = Path.Combine(_tempDirectory, "sync-folder");
        Assert.False(FolderSyncStore.Exists(folder));
        Assert.Null(FolderSyncStore.TryRead(folder));

        var first = "{\"first\":true}";
        var second = "{\"second\":true}";
        FolderSyncStore.Write(folder, first);
        Assert.True(FolderSyncStore.Exists(folder));
        Assert.Equal(first, FolderSyncStore.TryRead(folder));
        Assert.False(File.Exists(FolderSyncStore.BundlePath(folder) + FolderSyncStore.BackupSuffix));

        FolderSyncStore.Write(folder, second);
        Assert.Equal(second, FolderSyncStore.TryRead(folder));
        Assert.Equal(
            first,
            File.ReadAllText(FolderSyncStore.BundlePath(folder) + FolderSyncStore.BackupSuffix));
    }

    [Fact]
    public void FolderSyncStore_StatusDescribesEachState()
    {
        Assert.Contains("Choose a folder", FolderSyncStore.GetFolderStatus(""));
        Assert.Contains("does not exist", FolderSyncStore.GetFolderStatus(Path.Combine(_tempDirectory, "missing")), StringComparison.OrdinalIgnoreCase);

        Directory.CreateDirectory(_tempDirectory);
        Assert.Contains("ready", FolderSyncStore.GetFolderStatus(_tempDirectory), StringComparison.OrdinalIgnoreCase);

        FolderSyncStore.Write(_tempDirectory, "{\"bundle\":1}");
        var status = FolderSyncStore.GetFolderStatus(_tempDirectory);
        Assert.Contains("Encrypted bundle found", status);
        Assert.Contains("bytes", status);
    }

    [Fact]
    public void FolderSyncStore_RejectsBlankArguments()
    {
        Assert.Throws<ArgumentException>(() => FolderSyncStore.BundlePath(" "));
        Assert.Throws<ArgumentException>(() => FolderSyncStore.Write(" ", "{}"));
        Assert.Throws<ArgumentException>(() => FolderSyncStore.Write(_tempDirectory, " "));
    }

    [Fact]
    public void DeviceStore_CreatesStableIdentity_AndRecoversFromCorruption()
    {
        var path = Path.Combine(_tempDirectory, "device.json");

        var first = SyncDeviceStore.LoadOrCreate(path);
        Assert.NotEqual(Guid.Empty, Guid.ParseExact(first.Id, "N"));
        Assert.Equal(Environment.MachineName, first.Name);
        Assert.True(File.Exists(path));

        var second = SyncDeviceStore.LoadOrCreate(path);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.Name, second.Name);

        File.WriteAllText(path, "{broken");
        var recovered = SyncDeviceStore.LoadOrCreate(path);
        Assert.NotEqual(first.Id, recovered.Id);
        Assert.False(string.IsNullOrWhiteSpace(recovered.Name));
    }

    [Fact]
    public void StateStore_LoadMissingReturnsDefault_AndRoundTrips()
    {
        var path = Path.Combine(_tempDirectory, "state.json");

        var missing = SyncStateStore.Load(path);
        Assert.Empty(missing.SpaceIds);
        Assert.Empty(missing.TabKeys);
        Assert.Equal(0, missing.Revision);

        var state = new SyncLocalState
        {
            DeviceId = "device-1",
            SpaceIds = ["default", "work"],
            TabKeys = [SyncTombstones.TabKey("default", "https://example.com/")],
            Revision = 9,
            LastSyncUtc = new DateTimeOffset(2025, 5, 1, 12, 0, 0, TimeSpan.Zero),
        };
        state.Deleted.Pins.Add("pin-1");

        SyncStateStore.Save(path, state);
        var loaded = SyncStateStore.Load(path);

        Assert.Equal("device-1", loaded.DeviceId);
        Assert.Equal(["default", "work"], loaded.SpaceIds);
        Assert.Equal(state.TabKeys, loaded.TabKeys);
        Assert.Equal(9, loaded.Revision);
        Assert.Equal(state.LastSyncUtc, loaded.LastSyncUtc);
        Assert.Equal(["pin-1"], loaded.Deleted.Pins);

        File.WriteAllText(path, "not json");
        var corrupt = SyncStateStore.Load(path);
        Assert.Empty(corrupt.SpaceIds);
    }

    [Fact]
    public void GoogleDriveSyncProvider_IsExplicitlyUnwired()
    {
        var provider = new GoogleDriveSyncProvider();

        Assert.Equal("google-drive-api", provider.Id);
        Assert.False(provider.IsWired);
        Assert.Contains("not wired", provider.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("folder", provider.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TabKey_IsCaseInsensitiveOnSpaceAndTrimsInput()
    {
        var left = SyncTombstones.TabKey(" Default ", "https://example.com/");
        var right = SyncTombstones.TabKey("default", "https://example.com/");

        Assert.Equal(left, right);
        Assert.NotEqual(left, SyncTombstones.TabKey("work", "https://example.com/"));
        Assert.NotEqual(left, SyncTombstones.TabKey("default", "https://example.com/other"));
    }
}

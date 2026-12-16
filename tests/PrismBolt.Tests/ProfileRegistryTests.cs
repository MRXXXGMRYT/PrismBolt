using PrismBolt.Core.Services;

namespace PrismBolt.Tests;

public sealed class ProfileRegistryTests : IDisposable
{
    private readonly string _directory;
    private readonly string _file;

    public ProfileRegistryTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _file = Path.Combine(_directory, "profiles.json");
    }

    public void Dispose()
    {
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

    [Fact]
    public void NewRegistry_SeedsDefaultProfile()
    {
        var registry = new ProfileRegistry(_file);

        Assert.Single(registry.Profiles);
        Assert.Equal("default", registry.ActiveProfileId);
        Assert.Equal("Default", registry.ActiveProfile.Name);
    }

    [Fact]
    public void Create_Rename_SetActive_Delete_PersistAcrossReload()
    {
        var registry = new ProfileRegistry(_file);
        var work = registry.Create("Work", "#FF3366FF");
        Assert.StartsWith("p-", work.Id);
        registry.Save();

        var reloaded = new ProfileRegistry(_file);
        Assert.Equal(2, reloaded.Profiles.Count);
        Assert.Contains(reloaded.Profiles, p => p.Name == "Work" && p.Color == "#FF3366FF");

        Assert.True(reloaded.Rename(work.Id, "Work Stuff", "#FF00AA00"));
        Assert.True(reloaded.SetActive(work.Id));
        reloaded.Save();

        var second = new ProfileRegistry(_file);
        Assert.Equal(work.Id, second.ActiveProfileId);
        Assert.Equal("Work Stuff", second.ActiveProfile.Name);
        Assert.Equal("#FF00AA00", second.ActiveProfile.Color);

        Assert.True(second.Delete(work.Id));
        Assert.Equal("default", second.ActiveProfileId);
        second.Save();

        var third = new ProfileRegistry(_file);
        Assert.Single(third.Profiles);
    }

    [Fact]
    public void Mutations_DoNotAutoSave()
    {
        var registry = new ProfileRegistry(_file);
        registry.Create("Temp");
        Assert.False(File.Exists(_file));

        registry.Save();
        Assert.True(File.Exists(_file));
    }

    [Fact]
    public void Create_RejectsEmptyAndDuplicateNames()
    {
        var registry = new ProfileRegistry(_file);
        registry.Create("Work");

        Assert.Throws<ArgumentException>(() => registry.Create("   "));
        Assert.Throws<InvalidOperationException>(() => registry.Create("work"));
        Assert.Throws<InvalidOperationException>(() => registry.Create("Default"));
    }

    [Fact]
    public void Rename_RejectsDuplicateButAllowsSameName()
    {
        var registry = new ProfileRegistry(_file);
        var work = registry.Create("Work");
        Assert.True(registry.Rename("default", "Default"));
        Assert.Throws<InvalidOperationException>(() => registry.Rename(work.Id, "DEFAULT"));
    }

    [Fact]
    public void Delete_LastProfileThrows_AndMissingReturnsFalse()
    {
        var registry = new ProfileRegistry(_file);

        Assert.Throws<InvalidOperationException>(() => registry.Delete("default"));
        Assert.False(registry.Delete("missing"));
        Assert.False(registry.Rename("missing", "X"));
        Assert.False(registry.SetActive("missing"));
    }

    [Fact]
    public void Load_CorruptFile_FallsBackToDefault()
    {
        File.WriteAllText(_file, "{ corrupt json");
        var registry = new ProfileRegistry(_file);

        Assert.Single(registry.Profiles);
        Assert.Equal("default", registry.ActiveProfileId);
    }

    [Fact]
    public void Load_UnknownActiveProfile_FallsBackToFirst()
    {
        File.WriteAllText(_file, """
            {
              "schemaVersion": 1,
              "activeProfileId": "nope",
              "profiles": [
                { "id": "p-1", "name": "One", "color": "#FFFFFFFF" }
              ]
            }
            """);
        var registry = new ProfileRegistry(_file);

        Assert.Equal("p-1", registry.ActiveProfileId);
    }
}

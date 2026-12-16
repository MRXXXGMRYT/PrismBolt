using System.IO;

namespace PrismBolt.Core.Sync;

/// <summary>Stable per-install identity used to label bundles written by this device.</summary>
public sealed class SyncDeviceIdentity
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public static class SyncDeviceStore
{
    public static SyncDeviceIdentity LoadOrCreate(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            if (File.Exists(path))
            {
                var identity = SyncJson.Deserialize<SyncDeviceIdentity>(File.ReadAllText(path));
                if (identity is not null && !string.IsNullOrWhiteSpace(identity.Id))
                {
                    if (string.IsNullOrWhiteSpace(identity.Name))
                    {
                        identity.Name = Environment.MachineName;
                    }

                    return identity;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Regenerate below.
        }

        var created = new SyncDeviceIdentity
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = Environment.MachineName,
        };

        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, SyncJson.Serialize(created));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Identity still works for this session.
        }

        return created;
    }
}

public static class SyncStateStore
{
    public static SyncLocalState Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var state = SyncJson.Deserialize<SyncLocalState>(File.ReadAllText(path));
                if (state is not null)
                {
                    return state;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
        }

        return new SyncLocalState();
    }

    public static void Save(string path, SyncLocalState state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(state);

        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = path + ".tmp";
            File.WriteAllText(temp, SyncJson.Serialize(state));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Callers log this; a missing state file only weakens deletion detection.
        }
    }
}

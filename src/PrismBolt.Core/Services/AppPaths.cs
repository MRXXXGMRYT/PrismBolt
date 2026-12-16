namespace PrismBolt.Core.Services;

/// <summary>
/// Resolves all on-disk locations. Everything is per-user under %LocalAppData%\PrismBolt
/// unless PRISMBOLT_DATA_DIR overrides the root (tests, portable runs).
/// </summary>
public sealed class AppPaths
{
    public const string DataDirEnvironmentVariable = "PRISMBOLT_DATA_DIR";

    public string DataRoot { get; }

    public AppPaths(string? dataRoot = null)
    {
        var root = dataRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Environment.GetEnvironmentVariable(DataDirEnvironmentVariable);
        }

        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismBolt");
        }

        DataRoot = Path.GetFullPath(root);
    }

    public string ProfilesFile => Path.Combine(DataRoot, "profiles.json");
    public string ProfilesDirectory => Path.Combine(DataRoot, "profiles");
    public string WebViewRoot => Path.Combine(DataRoot, "webview2");
    public string FontsDirectory => Path.Combine(DataRoot, "fonts");
    public string FontCacheDirectory => Path.Combine(DataRoot, "fontcache");
    public string FaviconsDirectory => Path.Combine(DataRoot, "favicons");
    public string LogsDirectory => Path.Combine(DataRoot, "logs");
    public string SyncDeviceFile => Path.Combine(DataRoot, "sync-device.json");
    public string McpConnectionFile => Path.Combine(DataRoot, "mcp.json");
    public string UpdaterConfigFile => Path.Combine(DataRoot, "updater.json");

    public string ProfileDirectory(string profileId) => Path.Combine(ProfilesDirectory, Sanitize(profileId));
    public string SettingsFile(string profileId) => Path.Combine(ProfileDirectory(profileId), "settings.json");
    public string BrowserDatabaseFile(string profileId) => Path.Combine(ProfileDirectory(profileId), "browser.db");
    public string VaultDatabaseFile(string profileId) => Path.Combine(ProfileDirectory(profileId), "vault.db");
    public string SyncStateFile(string profileId) => Path.Combine(ProfileDirectory(profileId), "sync-state.json");
    public string WebViewDataFolder(string profileId) => Path.Combine(WebViewRoot, Sanitize(profileId));
    public string PrivateWebViewRoot => Path.Combine(WebViewRoot, "private");
    public string PrivateWebViewProfileFolder(string profileId) => Path.Combine(PrivateWebViewRoot, Sanitize(profileId));
    public string PrivateWebViewDataFolder(string profileId, string? sessionKey = null) =>
        Path.Combine(PrivateWebViewProfileFolder(profileId), Sanitize(sessionKey ?? "shared"));

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(ProfilesDirectory);
        Directory.CreateDirectory(WebViewRoot);
        Directory.CreateDirectory(FontsDirectory);
        Directory.CreateDirectory(FontCacheDirectory);
        Directory.CreateDirectory(FaviconsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }

    private static string Sanitize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "default";
        }

        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}

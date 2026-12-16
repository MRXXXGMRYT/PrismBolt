using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismBolt.Core.Updater;

public static class UpdateDefaults
{
    /// <summary>Placeholder GitHub Releases feed until the first public release exists.</summary>
    public const string DefaultFeedUrl =
        "https://api.github.com/repos/MRXXXGMRYT/PrismBolt/releases/latest";

    public const string FeedEnvironmentVariable = "PRISMBOLT_UPDATE_FEED";
    public const string TokenEnvironmentVariable = "PRISMBOLT_UPDATE_TOKEN";
    public const string GitHubTokenEnvironmentVariable = "GITHUB_TOKEN";
}

/// <summary>Optional per-user updater configuration stored at %LocalAppData%\PrismBolt\updater.json.</summary>
public sealed class UpdaterConfig
{
    public string FeedUrl { get; set; } = string.Empty;
    public string? Token { get; set; }
}

public static class UpdaterConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static UpdaterConfig Load(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                var config = JsonSerializer.Deserialize<UpdaterConfig>(json, SerializerOptions);
                if (config is not null)
                {
                    return config;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Fall back to defaults; feed problems surface when the update check runs.
        }

        return new UpdaterConfig();
    }

    public static void Save(string filePath, UpdaterConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(config);
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = filePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, SerializerOptions));
        File.Move(temp, filePath, overwrite: true);
    }

    /// <summary>
    /// Resolves the feed URL: explicit argument, then environment variable, then updater.json,
    /// then the placeholder default feed.
    /// </summary>
    public static string ResolveFeedUrl(string? fromArgument, string configPath, string? fromEnvironment = null)
    {
        if (!string.IsNullOrWhiteSpace(fromArgument))
        {
            return fromArgument.Trim();
        }

        var env = fromEnvironment ?? Environment.GetEnvironmentVariable(UpdateDefaults.FeedEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Trim();
        }

        var config = Load(configPath);
        return string.IsNullOrWhiteSpace(config.FeedUrl) ? UpdateDefaults.DefaultFeedUrl : config.FeedUrl.Trim();
    }

    public static string? ResolveToken(string configPath, string? explicitToken = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitToken))
        {
            return explicitToken.Trim();
        }

        var configured = Load(configPath);
        if (!string.IsNullOrWhiteSpace(configured.Token))
        {
            return configured.Token.Trim();
        }

        var dedicated = Environment.GetEnvironmentVariable(UpdateDefaults.TokenEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(dedicated))
        {
            return dedicated.Trim();
        }

        var github = Environment.GetEnvironmentVariable(UpdateDefaults.GitHubTokenEnvironmentVariable);
        return string.IsNullOrWhiteSpace(github) ? null : github.Trim();
    }
}

public sealed class GitHubReleaseAsset
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("browser_download_url")]
    public string DownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

public sealed class GitHubRelease
{
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;

    [JsonPropertyName("assets")]
    public List<GitHubReleaseAsset> Assets { get; set; } = new();
}

public sealed record UpdateDownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double? Percent => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0, 100)
        : null;
}

public sealed class UpdateCheckResult
{
    public required SemVer CurrentVersion { get; init; }
    public required SemVer LatestVersion { get; init; }
    public required GitHubRelease Release { get; init; }
    public bool IsUpdateAvailable => LatestVersion.CompareTo(CurrentVersion) > 0;
}

public sealed class UpdateException : Exception
{
    public UpdateException(string message) : base(message)
    {
    }

    public UpdateException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Semantic version with optional pre-release tag, tolerant of a leading "v".</summary>
public sealed class SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    private readonly string[] _prerelease;

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public int Revision { get; }
    public string Prerelease { get; }

    public SemVer(int major, int minor, int patch, string? prerelease = null, int revision = 0)
    {
        if (major < 0 || minor < 0 || patch < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(major), "Version parts cannot be negative.");
        }

        Major = major;
        Minor = minor;
        Patch = patch;
        Revision = Math.Max(0, revision);
        Prerelease = (prerelease ?? string.Empty).Trim();
        _prerelease = Prerelease.Length == 0
            ? Array.Empty<string>()
            : Prerelease.Split('.', StringSplitOptions.RemoveEmptyEntries);
    }

    public static bool TryParse(string? input, out SemVer version)
    {
        version = new SemVer(0, 0, 0);
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var text = input.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            text = text[..plus];
        }

        string? prerelease = null;
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = text[(dash + 1)..];
            text = text[..dash];
            if (prerelease.Length == 0)
            {
                return false;
            }
        }

        var parts = text.Split('.');
        if (parts.Length is < 1 or > 4)
        {
            return false;
        }

        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 0)
            {
                return false;
            }

            numbers[i] = parsed;
        }

        version = new SemVer(numbers[0], numbers[1], numbers[2], prerelease, numbers[3]);
        return true;
    }

    public static SemVer Parse(string input) =>
        TryParse(input, out var version)
            ? version
            : throw new FormatException($"'{input}' is not a valid version.");

    public int CompareTo(SemVer? other)
    {
        if (other is null)
        {
            return 1;
        }

        var numeric = Major.CompareTo(other.Major);
        if (numeric != 0) return numeric;
        numeric = Minor.CompareTo(other.Minor);
        if (numeric != 0) return numeric;
        numeric = Patch.CompareTo(other.Patch);
        if (numeric != 0) return numeric;
        numeric = Revision.CompareTo(other.Revision);
        if (numeric != 0) return numeric;

        // A stable release outranks a pre-release with the same numeric version.
        if (_prerelease.Length == 0 && other._prerelease.Length == 0) return 0;
        if (_prerelease.Length == 0) return 1;
        if (other._prerelease.Length == 0) return -1;

        var count = Math.Min(_prerelease.Length, other._prerelease.Length);
        for (var i = 0; i < count; i++)
        {
            var left = _prerelease[i];
            var right = other._prerelease[i];
            var leftNumeric = int.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out var l);
            var rightNumeric = int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var r);
            int result;
            if (leftNumeric && rightNumeric)
            {
                result = l.CompareTo(r);
            }
            else if (leftNumeric)
            {
                result = -1; // Numeric identifiers have lower precedence than alphanumeric ones.
            }
            else if (rightNumeric)
            {
                result = 1;
            }
            else
            {
                result = string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
            }

            if (result != 0)
            {
                return result;
            }
        }

        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    public bool Equals(SemVer? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemVer other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Revision, StringComparer.OrdinalIgnoreCase.GetHashCode(Prerelease));

    public override string ToString()
    {
        var core = Revision > 0
            ? $"{Major}.{Minor}.{Patch}.{Revision}"
            : $"{Major}.{Minor}.{Patch}";
        return Prerelease.Length == 0 ? core : core + "-" + Prerelease;
    }
}

public static class GitHubReleaseParser
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static GitHubRelease Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new UpdateException("The update feed returned an empty response.");
        }

        try
        {
            var release = JsonSerializer.Deserialize<GitHubRelease>(json, SerializerOptions)
                ?? throw new UpdateException("The update feed returned no release information.");
            release.Assets ??= new List<GitHubReleaseAsset>();
            return release;
        }
        catch (JsonException ex)
        {
            throw new UpdateException("The update feed response was not valid JSON.", ex);
        }
    }

    public static bool TryGetVersion(GitHubRelease release, out SemVer version)
    {
        if (SemVer.TryParse(release.TagName, out version)
            || SemVer.TryParse(release.Name, out version))
        {
            return true;
        }

        // Fall back to individual tokens for values like "PrismBolt 2.3.4" or "Release v2.3.4".
        foreach (var candidate in new[] { release.TagName, release.Name })
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            foreach (var token in candidate.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = token.Trim('(', ')', '[', ']', ',', ';', ':', '"', '\'');
                if (SemVer.TryParse(trimmed, out version))
                {
                    return true;
                }
            }
        }

        version = default!;
        return false;
    }

    /// <summary>Selects the setup executable asset (PrismBolt-Setup-*.exe, then installer.exe).</summary>
    public static GitHubReleaseAsset? SelectInstallerAsset(GitHubRelease release)
    {
        var candidates = release.Assets
            .Where(a => !string.IsNullOrWhiteSpace(a.DownloadUrl)
                        && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Helper executables named after the app (for example PrismBoltUpdater.exe) may be
        // published alongside the setup executable; never mistake them for the installer.
        var preferred = candidates
            .Where(a => !a.Name.Contains("updater", StringComparison.OrdinalIgnoreCase)
                        && !a.Name.Contains("mcp", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (preferred.Count == 0)
        {
            preferred = candidates;
        }

        return preferred.FirstOrDefault(a => a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase))
            ?? preferred.FirstOrDefault(a => a.Name.Contains("installer", StringComparison.OrdinalIgnoreCase))
            ?? preferred.FirstOrDefault();
    }

    /// <summary>Selects the SHA-256 manifest asset published alongside the installer, if any.</summary>
    public static GitHubReleaseAsset? SelectChecksumAsset(GitHubRelease release)
    {
        return release.Assets.FirstOrDefault(a =>
            !string.IsNullOrWhiteSpace(a.DownloadUrl)
            && (a.Name.Contains("sha256", StringComparison.OrdinalIgnoreCase)
                || a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                || a.Name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Parses lines of "&lt;hex sha256&gt;  &lt;filename&gt;" (sha256sum format) into a
    /// case-insensitive filename lookup.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseChecksumManifest(string manifestText)
    {
        var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(manifestText))
        {
            return results;
        }

        foreach (var rawLine in manifestText.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOfAny([' ', '\t']);
            if (separator <= 0)
            {
                continue;
            }

            var hash = line[..separator].Trim().ToLowerInvariant();
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            {
                continue;
            }

            var name = line[separator..].Trim();
            if (name.StartsWith('*'))
            {
                name = name[1..];
            }

            // Some manifests prefix paths; match on the file name.
            var slash = name.LastIndexOfAny(['/', '\\']);
            if (slash >= 0)
            {
                name = name[(slash + 1)..];
            }

            if (name.Length > 0)
            {
                results[name] = hash;
            }
        }

        return results;
    }

    public static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

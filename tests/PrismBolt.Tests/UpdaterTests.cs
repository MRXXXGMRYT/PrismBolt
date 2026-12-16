using System.Security.Cryptography;
using System.Text;
using PrismBolt.Core.Updater;

namespace PrismBolt.Tests;

public sealed class SemVerTests
{
    [Fact]
    public void TryParse_AcceptsCommonVersionForms()
    {
        Assert.True(SemVer.TryParse("1.2.3", out var basic));
        Assert.Equal(1, basic.Major);
        Assert.Equal(2, basic.Minor);
        Assert.Equal(3, basic.Patch);
        Assert.Equal(0, basic.Revision);
        Assert.Equal("1.2.3", basic.ToString());

        Assert.True(SemVer.TryParse("v2.0.1", out var prefixed));
        Assert.Equal("2.0.1", prefixed.ToString());

        Assert.True(SemVer.TryParse("  V3.4.5-rc.1+build.9  ", out var full));
        Assert.Equal("3.4.5-rc.1", full.ToString());
        Assert.Equal("rc.1", full.Prerelease);

        Assert.True(SemVer.TryParse("1.2.3.4", out var fourPart));
        Assert.Equal(4, fourPart.Revision);
        Assert.Equal("1.2.3.4", fourPart.ToString());

        Assert.True(SemVer.TryParse("1", out var single));
        Assert.Equal("1.0.0", single.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("1.2.x")]
    [InlineData("1.-2.3")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3.4.5")]
    [InlineData("abc")]
    public void TryParse_RejectsInvalidInput(string? input)
    {
        Assert.False(SemVer.TryParse(input, out _));
    }

    [Fact]
    public void Parse_ThrowsFormatExceptionForInvalid()
    {
        Assert.Throws<FormatException>(() => SemVer.Parse("nope"));
        Assert.Equal("1.0.0", SemVer.Parse("1.0.0").ToString());
    }

    [Fact]
    public void CompareTo_OrdersStableAndPrereleaseVersions()
    {
        Assert.True(SemVer.Parse("2.0.0").CompareTo(SemVer.Parse("1.9.9")) > 0);
        Assert.True(SemVer.Parse("1.10.0").CompareTo(SemVer.Parse("1.9.0")) > 0);
        Assert.True(SemVer.Parse("1.0.1").CompareTo(SemVer.Parse("1.0.0")) > 0);
        Assert.True(SemVer.Parse("1.0.0.1").CompareTo(SemVer.Parse("1.0.0")) > 0);

        Assert.True(SemVer.Parse("1.0.0-alpha").CompareTo(SemVer.Parse("1.0.0")) < 0);
        Assert.True(SemVer.Parse("1.0.0-alpha").CompareTo(SemVer.Parse("1.0.0-alpha.1")) < 0);
        Assert.True(SemVer.Parse("1.0.0-alpha.1").CompareTo(SemVer.Parse("1.0.0-alpha.beta")) < 0);
        Assert.True(SemVer.Parse("1.0.0-alpha.beta").CompareTo(SemVer.Parse("1.0.0-beta")) < 0);
        Assert.True(SemVer.Parse("1.0.0-beta.2").CompareTo(SemVer.Parse("1.0.0-beta.11")) < 0);
        Assert.True(SemVer.Parse("1.0.0-rc.1").CompareTo(SemVer.Parse("1.0.0")) < 0);
        Assert.True(SemVer.Parse("1.0.0-1").CompareTo(SemVer.Parse("1.0.0-alpha")) < 0);

        Assert.Equal(0, SemVer.Parse("1.2.3+build").CompareTo(SemVer.Parse("1.2.3")));
        Assert.Equal(0, SemVer.Parse("v1.2.3").CompareTo(SemVer.Parse("1.2.3")));
        Assert.True(SemVer.Parse("1.2.3").Equals(SemVer.Parse("V1.2.3")));
    }

    [Fact]
    public void SemVer_ValidatesConstructorArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemVer(-1, 0, 0));
        var version = new SemVer(1, 2, 3, null, -5);
        Assert.Equal(0, version.Revision);
    }
}

public sealed class GitHubReleaseParserTests
{
    private const string ReleaseJson = """
        {
          "tag_name": "v1.2.0",
          "name": "PrismBolt 1.2.0",
          "draft": false,
          "prerelease": false,
          "published_at": "2025-06-01T10:00:00Z",
          "html_url": "https://github.com/MRXXXGMRYT/PrismBolt/releases/tag/v1.2.0",
          "body": "Notes here",
          "assets": [
            { "name": "PrismBolt-win-x64.zip", "browser_download_url": "https://example.test/PrismBolt-win-x64.zip", "size": 100 },
            { "name": "PrismBoltUpdater.exe", "browser_download_url": "https://example.test/PrismBoltUpdater.exe", "size": 10 },
            { "name": "PrismBolt.Mcp.exe", "browser_download_url": "https://example.test/PrismBolt.Mcp.exe", "size": 10 },
            { "name": "PrismBolt-Setup-1.2.0.exe", "browser_download_url": "https://example.test/PrismBolt-Setup-1.2.0.exe", "size": 200 },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.test/SHA256SUMS.txt", "size": 50 }
          ]
        }
        """;

    [Fact]
    public void Parse_ReadsReleaseFieldsAndAssets()
    {
        var release = GitHubReleaseParser.Parse(ReleaseJson);

        Assert.Equal("v1.2.0", release.TagName);
        Assert.Equal("PrismBolt 1.2.0", release.Name);
        Assert.Equal("Notes here", release.Body);
        Assert.Equal(5, release.Assets.Count);
        Assert.True(GitHubReleaseParser.TryGetVersion(release, out var version));
        Assert.Equal("1.2.0", version.ToString());
    }

    [Fact]
    public void TryGetVersion_FallsBackToReleaseName()
    {
        var release = new GitHubRelease { TagName = "latest", Name = "PrismBolt 2.3.4" };

        Assert.True(GitHubReleaseParser.TryGetVersion(release, out var version));
        Assert.Equal("2.3.4", version.ToString());

        var invalid = new GitHubRelease { TagName = "nightly", Name = "Nightly build" };
        Assert.False(GitHubReleaseParser.TryGetVersion(invalid, out _));
    }

    [Fact]
    public void Parse_RejectsEmptyAndInvalidJson()
    {
        Assert.Throws<UpdateException>(() => GitHubReleaseParser.Parse(""));
        Assert.Throws<UpdateException>(() => GitHubReleaseParser.Parse("{nope"));
        Assert.Throws<UpdateException>(() => GitHubReleaseParser.Parse("null"));
    }

    [Fact]
    public void SelectInstallerAsset_PrefersSetup_AndIgnoresHelpersAndZips()
    {
        var release = GitHubReleaseParser.Parse(ReleaseJson);

        var asset = GitHubReleaseParser.SelectInstallerAsset(release);

        Assert.NotNull(asset);
        Assert.Equal("PrismBolt-Setup-1.2.0.exe", asset!.Name);
    }

    [Fact]
    public void SelectInstallerAsset_FallsBackToInstallerThenAnyExe()
    {
        var installer = new GitHubRelease
        {
            Assets =
            [
                new GitHubReleaseAsset { Name = "PrismBoltUpdater.exe", DownloadUrl = "https://example.test/u.exe" },
                new GitHubReleaseAsset { Name = "installer.exe", DownloadUrl = "https://example.test/installer.exe" },
            ],
        };
        Assert.Equal("installer.exe", GitHubReleaseParser.SelectInstallerAsset(installer)?.Name);

        var anyExe = new GitHubRelease
        {
            Assets =
            [
                new GitHubReleaseAsset { Name = "PrismBolt-win-x64.zip", DownloadUrl = "https://example.test/app.zip" },
                new GitHubReleaseAsset { Name = "PrismBolt-1.2.0.exe", DownloadUrl = "https://example.test/app.exe" },
            ],
        };
        Assert.Equal("PrismBolt-1.2.0.exe", GitHubReleaseParser.SelectInstallerAsset(anyExe)?.Name);

        var noExe = new GitHubRelease
        {
            Assets = [new GitHubReleaseAsset { Name = "app.zip", DownloadUrl = "https://example.test/app.zip" }],
        };
        Assert.Null(GitHubReleaseParser.SelectInstallerAsset(noExe));

        var missingUrl = new GitHubRelease
        {
            Assets = [new GitHubReleaseAsset { Name = "PrismBolt-Setup.exe", DownloadUrl = "" }],
        };
        Assert.Null(GitHubReleaseParser.SelectInstallerAsset(missingUrl));
    }

    [Fact]
    public void SelectChecksumAsset_FindsManifest()
    {
        var release = GitHubReleaseParser.Parse(ReleaseJson);
        Assert.Equal("SHA256SUMS.txt", GitHubReleaseParser.SelectChecksumAsset(release)?.Name);

        var withHashName = new GitHubRelease
        {
            Assets = [new GitHubReleaseAsset { Name = "PrismBolt-SHA256.txt", DownloadUrl = "https://example.test/h" }],
        };
        Assert.Equal("PrismBolt-SHA256.txt", GitHubReleaseParser.SelectChecksumAsset(withHashName)?.Name);

        Assert.Null(GitHubReleaseParser.SelectChecksumAsset(new GitHubRelease()));
    }

    [Fact]
    public void ParseChecksumManifest_ReadsSha256SumFormat()
    {
        var hashA = new string('a', 64);
        var hashB = new string('B', 64);
        var hashC = new string('c', 64);
        var manifest = $"""
            # comment line
            {hashA}  PrismBolt-Setup-1.2.0.exe
            {hashB} *bin/PrismBolt-win-x64.zip

            nothex {new string('d', 64)} ignored.exe
            {hashC}too-short
            short  file.exe
            """;

        var parsed = GitHubReleaseParser.ParseChecksumManifest(manifest);

        Assert.Equal(2, parsed.Count);
        Assert.Equal(hashA, parsed["PrismBolt-Setup-1.2.0.exe"]);
        Assert.Equal(hashB.ToLowerInvariant(), parsed["PrismBolt-win-x64.zip"]);
        Assert.Empty(GitHubReleaseParser.ParseChecksumManifest(""));
    }

    [Fact]
    public void ComputeSha256_MatchesKnownDigest()
    {
        var temp = Path.Combine(Path.GetTempPath(), "PrismBoltTests", "sha-" + Guid.NewGuid().ToString("N") + ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("abc"))).ToLowerInvariant();
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", expected);

            File.WriteAllText(temp, "abc", new UTF8Encoding(false));
            Assert.Equal(expected, GitHubReleaseParser.ComputeSha256(temp));
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

public sealed class UpdaterConfigStoreTests : IDisposable
{
    private readonly string _tempDirectory;
    private readonly string _configPath;

    public UpdaterConfigStoreTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", "updater-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
        _configPath = Path.Combine(_tempDirectory, "nested", "updater.json");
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
    public void SaveAndLoad_RoundTripsConfiguration()
    {
        UpdaterConfigStore.Save(_configPath, new UpdaterConfig
        {
            FeedUrl = "https://updates.example.test/latest",
            Token = "secret-token",
        });

        Assert.True(File.Exists(_configPath));
        Assert.False(File.Exists(_configPath + ".tmp"));

        var loaded = UpdaterConfigStore.Load(_configPath);
        Assert.Equal("https://updates.example.test/latest", loaded.FeedUrl);
        Assert.Equal("secret-token", loaded.Token);
    }

    [Fact]
    public void Load_MissingOrInvalidFile_ReturnsEmptyConfig()
    {
        var missing = UpdaterConfigStore.Load(_configPath);
        Assert.Equal(string.Empty, missing.FeedUrl);
        Assert.Null(missing.Token);

        Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
        File.WriteAllText(_configPath, "{not json");
        var corrupt = UpdaterConfigStore.Load(_configPath);
        Assert.Equal(string.Empty, corrupt.FeedUrl);
        Assert.Null(corrupt.Token);
    }

    [Fact]
    public void ResolveFeedUrl_UsesArgumentThenEnvironmentThenConfigThenDefault()
    {
        Assert.Equal(
            "https://arg.example.test/",
            UpdaterConfigStore.ResolveFeedUrl("https://arg.example.test/", _configPath, "https://env.example.test/"));

        Assert.Equal(
            "https://env.example.test/",
            UpdaterConfigStore.ResolveFeedUrl(null, _configPath, "https://env.example.test/"));

        Assert.Equal(
            UpdateDefaults.DefaultFeedUrl,
            UpdaterConfigStore.ResolveFeedUrl(null, _configPath, ""));

        UpdaterConfigStore.Save(_configPath, new UpdaterConfig { FeedUrl = "https://file.example.test/" });
        Assert.Equal(
            "https://file.example.test/",
            UpdaterConfigStore.ResolveFeedUrl(null, _configPath, ""));

        Assert.Equal(
            "https://arg.example.test/",
            UpdaterConfigStore.ResolveFeedUrl(" https://arg.example.test/ ", _configPath, "https://env.example.test/"));
    }

    [Fact]
    public void ResolveFeedUrl_FallsBackToEnvironmentVariable()
    {
        var previous = Environment.GetEnvironmentVariable(UpdateDefaults.FeedEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(UpdateDefaults.FeedEnvironmentVariable, "https://ambient.example.test/");
            Assert.Equal("https://ambient.example.test/", UpdaterConfigStore.ResolveFeedUrl(null, _configPath));

            Environment.SetEnvironmentVariable(UpdateDefaults.FeedEnvironmentVariable, null);
            Assert.Equal(UpdateDefaults.DefaultFeedUrl, UpdaterConfigStore.ResolveFeedUrl(null, _configPath));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateDefaults.FeedEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResolveToken_UsesExplicitThenConfigThenEnvironment()
    {
        var previousDedicated = Environment.GetEnvironmentVariable(UpdateDefaults.TokenEnvironmentVariable);
        var previousGitHub = Environment.GetEnvironmentVariable(UpdateDefaults.GitHubTokenEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(UpdateDefaults.TokenEnvironmentVariable, null);
            Environment.SetEnvironmentVariable(UpdateDefaults.GitHubTokenEnvironmentVariable, null);

            Assert.Null(UpdaterConfigStore.ResolveToken(_configPath));

            Environment.SetEnvironmentVariable(UpdateDefaults.GitHubTokenEnvironmentVariable, "gh-token");
            Assert.Equal("gh-token", UpdaterConfigStore.ResolveToken(_configPath));

            Environment.SetEnvironmentVariable(UpdateDefaults.TokenEnvironmentVariable, "dedicated-token");
            Assert.Equal("dedicated-token", UpdaterConfigStore.ResolveToken(_configPath));

            UpdaterConfigStore.Save(_configPath, new UpdaterConfig { Token = "config-token" });
            Assert.Equal("config-token", UpdaterConfigStore.ResolveToken(_configPath));

            Assert.Equal("explicit-token", UpdaterConfigStore.ResolveToken(_configPath, " explicit-token "));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateDefaults.TokenEnvironmentVariable, previousDedicated);
            Environment.SetEnvironmentVariable(UpdateDefaults.GitHubTokenEnvironmentVariable, previousGitHub);
        }
    }
}

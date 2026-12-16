using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Microsoft.Win32;
using PrismBolt.Core.Services;
using PrismBolt.Core.Updater;

namespace PrismBolt.Updater;

public sealed record UpdaterEnvironment(string AppDir, string FeedUrl, string? Token, string ConfigPath);

/// <summary>
/// Non-UI updater operations shared by the interactive window and the silent/check modes.
/// </summary>
public static class UpdaterEngine
{
    public const string AppExeName = "PrismBolt.exe";
    private const string AppRegistryKey = @"Software\PrismBolt";
    private const string UninstallRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt";

    public static UpdaterEnvironment CreateEnvironment(UpdaterArguments arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var paths = new AppPaths();
        return new UpdaterEnvironment(
            ResolveAppDirectory(arguments.AppDir),
            UpdaterConfigStore.ResolveFeedUrl(arguments.FeedUrl, paths.UpdaterConfigFile),
            UpdaterConfigStore.ResolveToken(paths.UpdaterConfigFile),
            paths.UpdaterConfigFile);
    }

    public static string DefaultInstallDir => Path.GetFullPath(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "PrismBolt"));

    public static string ResolveAppDirectory(string? explicitDir)
    {
        if (!string.IsNullOrWhiteSpace(explicitDir))
        {
            return Path.GetFullPath(explicitDir.Trim());
        }

        var processDir = Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(processDir)
            && File.Exists(Path.Combine(processDir, AppExeName)))
        {
            return Path.GetFullPath(processDir);
        }

        var registered = ReadRegisteredInstallDir();
        if (!string.IsNullOrWhiteSpace(registered))
        {
            try
            {
                return Path.GetFullPath(registered);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
            }
        }

        return DefaultInstallDir;
    }

    public static string? ReadRegisteredInstallDir()
    {
        try
        {
            using var appKey = Registry.CurrentUser.OpenSubKey(AppRegistryKey);
            if (appKey?.GetValue("InstallDir") is string dir && !string.IsNullOrWhiteSpace(dir))
            {
                return dir;
            }

            using var uninstallKey = Registry.CurrentUser.OpenSubKey(UninstallRegistryKey);
            if (uninstallKey?.GetValue("InstallLocation") is string location && !string.IsNullOrWhiteSpace(location))
            {
                return location;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }

        return null;
    }

    public static string? ReadInstalledVersion(string appDir)
    {
        var installManifest = Path.Combine(appDir, "install.json");
        if (File.Exists(installManifest))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(installManifest));
                if (document.RootElement.TryGetProperty("version", out var versionElement)
                    && versionElement.ValueKind == JsonValueKind.String)
                {
                    var text = versionElement.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        return text;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
        }

        var versionFile = Path.Combine(appDir, "version.txt");
        if (File.Exists(versionFile))
        {
            try
            {
                var text = File.ReadAllText(versionFile).Trim();
                if (text.Length > 0)
                {
                    return text;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var exe = Path.Combine(appDir, AppExeName);
        if (File.Exists(exe))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                foreach (var candidate in new[] { info.ProductVersion, info.FileVersion })
                {
                    if (!string.IsNullOrWhiteSpace(candidate) && SemVer.TryParse(candidate, out var parsed))
                    {
                        return parsed.ToString();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    public static async Task<UpdateCheckResult> CheckAsync(
        UpdaterEnvironment environment,
        GitHubReleaseClient client,
        CancellationToken cancellationToken)
    {
        var exe = Path.Combine(environment.AppDir, AppExeName);
        if (!Directory.Exists(environment.AppDir) || !File.Exists(exe))
        {
            throw new UpdateException(
                $"PrismBolt.exe was not found in {environment.AppDir}. Use --app-dir to point at the PrismBolt install folder.");
        }

        var currentText = ReadInstalledVersion(environment.AppDir)
            ?? throw new UpdateException("The installed PrismBolt version could not be determined.");
        if (!SemVer.TryParse(currentText, out var currentVersion))
        {
            throw new UpdateException($"The installed version '{currentText}' is not a valid version.");
        }

        var updaterVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        var release = await client.GetLatestReleaseAsync(
            environment.FeedUrl,
            environment.Token,
            "PrismBoltUpdater/" + updaterVersion,
            cancellationToken).ConfigureAwait(false);

        if (!GitHubReleaseParser.TryGetVersion(release, out var latestVersion))
        {
            throw new UpdateException($"The latest release tag '{release.TagName}' is not a valid version.");
        }

        return new UpdateCheckResult
        {
            CurrentVersion = currentVersion,
            LatestVersion = latestVersion,
            Release = release,
        };
    }

    public static string GetDownloadPath(GitHubReleaseAsset asset, SemVer version)
    {
        var safeName = Path.GetFileName((asset.Name ?? string.Empty).Trim());
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = $"PrismBolt-Setup-{version}.exe";
        }

        var invalid = Path.GetInvalidFileNameChars();
        safeName = new string(safeName.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return Path.Combine(Path.GetTempPath(), "PrismBoltUpdate", version.ToString(), safeName);
    }

    /// <summary>
    /// Downloads the installer asset and verifies it against the published SHA-256 manifest
    /// when the release includes one. Returns the local path; deletes the file on failure.
    /// </summary>
    public static async Task<string> DownloadAndVerifyAsync(
        GitHubReleaseClient client,
        GitHubRelease release,
        GitHubReleaseAsset asset,
        SemVer version,
        string? token,
        IProgress<UpdateDownloadProgress>? progress,
        IProgress<string>? status,
        CancellationToken cancellationToken)
    {
        var destination = GetDownloadPath(asset, version);
        try
        {
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (File.Exists(destination))
            {
                File.Delete(destination);
            }

            status?.Report("Downloading installer…");
            await client.DownloadInstallerAsync(
                asset.DownloadUrl,
                destination,
                token,
                progress,
                cancellationToken).ConfigureAwait(false);

            var checksumAsset = GitHubReleaseParser.SelectChecksumAsset(release);
            if (checksumAsset is not null)
            {
                status?.Report("Verifying SHA-256 checksum…");
                var manifest = await client.DownloadStringAsync(
                    checksumAsset.DownloadUrl,
                    token,
                    cancellationToken).ConfigureAwait(false);
                var checksums = GitHubReleaseParser.ParseChecksumManifest(manifest);
                var fileName = Path.GetFileName(asset.Name);
                if (!checksums.TryGetValue(fileName, out var expected))
                {
                    throw new UpdateException($"The checksum manifest does not list {fileName}.");
                }

                var actual = await Task.Run(
                    () => GitHubReleaseParser.ComputeSha256(destination),
                    cancellationToken).ConfigureAwait(false);
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UpdateException(
                        "The downloaded installer did not match the published SHA-256 checksum. The update was stopped.");
                }
            }

            return destination;
        }
        catch
        {
            TryDeleteFile(destination);
            throw;
        }
    }

    public static void DeleteDownloadedInstaller(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        TryDeleteFile(path);
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (!Directory.Exists(directory))
                {
                    return;
                }

                if (Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    return;
                }

                Directory.Delete(directory);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return;
                }

                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 19)
                {
                    return;
                }

                Thread.Sleep(100);
            }
        }
    }

    public static async Task CloseRunningAppAsync(
        string appDir,
        IProgress<string>? status,
        CancellationToken cancellationToken)
    {
        var expectedExe = Path.GetFullPath(Path.Combine(appDir, AppExeName));
        var matches = new List<Process>();
        foreach (var process in Process.GetProcessesByName("PrismBolt"))
        {
            try
            {
                string? path = null;
                try
                {
                    path = process.MainModule?.FileName;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }

                if (path is null
                    || string.Equals(Path.GetFullPath(path), expectedExe, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(process);
                }
                else
                {
                    process.Dispose();
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                process.Dispose();
            }
        }

        if (matches.Count == 0)
        {
            return;
        }

        try
        {
            status?.Report("Closing PrismBolt…");
            foreach (var process in matches)
            {
                if (!HasExited(process))
                {
                    try
                    {
                        process.CloseMainWindow();
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                    }
                }
            }

            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline && matches.Any(process => !HasExited(process)))
            {
                await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }

            foreach (var process in matches)
            {
                if (HasExited(process))
                {
                    continue;
                }

                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                }

                try
                {
                    process.WaitForExit(3000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                }
            }
        }
        finally
        {
            foreach (var process in matches)
            {
                process.Dispose();
            }
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return true;
        }
    }

    /// <summary>Runs the embedded-payload installer silently for the same install folder.</summary>
    public static async Task RunInstallerAsync(
        string installerPath,
        string appDir,
        IProgress<string>? status,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(installerPath))
        {
            throw new UpdateException("The update installer was not found: " + installerPath);
        }

        status?.Report("Installing PrismBolt…");
        var startInfo = new ProcessStartInfo(installerPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(installerPath)) ?? appDir,
        };
        startInfo.ArgumentList.Add("--silent");
        startInfo.ArgumentList.Add("--update");
        startInfo.ArgumentList.Add("--dir");
        startInfo.ArgumentList.Add(appDir);
        startInfo.ArgumentList.Add("--launch");

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            throw new UpdateException("The update installer could not be started: " + ex.Message, ex);
        }

        if (process is null)
        {
            throw new UpdateException("The update installer could not be started.");
        }

        using (process)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new UpdateException(
                    $"The installer exited with code {process.ExitCode}. Close PrismBolt and try again.");
            }
        }
    }

    public static void LaunchApp(string appDir)
    {
        var exe = Path.Combine(appDir, AppExeName);
        if (!File.Exists(exe))
        {
            throw new UpdateException("PrismBolt.exe was not found in " + appDir + ".");
        }

        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = appDir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            throw new UpdateException("PrismBolt could not be started: " + ex.Message, ex);
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024L * 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB");
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.0} MB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):0.00} GB");
    }
}

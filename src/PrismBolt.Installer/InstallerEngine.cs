using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PrismBolt.Installer;

public static class InstallerPaths
{
    public const string AppName = "PrismBolt";
    public const string AppExeName = "PrismBolt.exe";
    public const string UpdaterExeName = "PrismBoltUpdater.exe";
    public const string UninstallExeName = "uninstall.exe";
    public const string PayloadResourceName = "PrismBolt.Payload.zip";
    public const string UninstallRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt";
    public const string AppRegistryKey = @"Software\PrismBolt";
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";
    public const string StartMenuInternetKey = @"Software\Clients\StartMenuInternet\PrismBolt";
    public const string HtmlProgId = "PrismBoltHTML";
    public const string UrlProgId = "PrismBolt.URL";

    public static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "PrismBolt");

    public static string InstallerVersion
    {
        get
        {
            var assembly = Assembly.GetExecutingAssembly();
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                var plus = informational.IndexOf('+');
                return plus > 0 ? informational[..plus] : informational;
            }

            return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        }
    }
}

public sealed class InstallerOptions
{
    /// <summary>Empty means resolve from the registry, then the default per-user location.</summary>
    public string InstallDir { get; set; } = string.Empty;
    public bool Silent { get; set; }
    public bool Update { get; set; }
    public bool Uninstall { get; set; }
    public bool LaunchApp { get; set; }
    public bool CreateDesktopShortcut { get; set; } = true;
    public bool CreateStartMenuShortcut { get; set; } = true;
    public string? PayloadPath { get; set; }
    public string FallbackVersion { get; set; } = InstallerPaths.InstallerVersion;
}

public sealed record InstallerResult(bool Success, string Message, string? InstallDir = null, string? Version = null);

public sealed class InstallerException : Exception
{
    public InstallerException(string message) : base(message)
    {
    }

    public InstallerException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Per-user install and uninstall engine. Everything is written under HKCU and the chosen
/// install folder (default %LocalAppData%\Programs\PrismBolt) so no elevation is required.
/// User profiles, history, settings, and the vault remain in the separate data folder.
/// </summary>
public static class InstallerEngine
{
    public static string? ReadInstalledVersion()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InstallerPaths.UninstallRegistryKey);
            return key?.GetValue("DisplayVersion") as string;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public static string? ReadInstallLocation()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InstallerPaths.UninstallRegistryKey);
            var location = key?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(location))
            {
                return location;
            }

            using var appKey = Registry.CurrentUser.OpenSubKey(InstallerPaths.AppRegistryKey);
            return appKey?.GetValue("InstallDir") as string;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public static bool IsPayloadAvailable(string? payloadPath)
    {
        if (!string.IsNullOrWhiteSpace(payloadPath))
        {
            return File.Exists(payloadPath);
        }

        using var stream = typeof(InstallerEngine).Assembly.GetManifestResourceStream(InstallerPaths.PayloadResourceName);
        return stream is not null;
    }

    /// <summary>Returns true when a PrismBolt.exe from the target install directory is running.</summary>
    public static bool IsInstalledAppRunning(string installDir)
    {
        try
        {
            var expected = Path.GetFullPath(Path.Combine(installDir, InstallerPaths.AppExeName));
            foreach (var process in Process.GetProcessesByName("PrismBolt"))
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path)
                        && string.Equals(Path.GetFullPath(path), expected, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        return false;
    }

    public static async Task<InstallerResult> InstallAsync(
        InstallerOptions options,
        Action<string>? status = null,
        Action<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        string installDir;
        try
        {
            installDir = Path.GetFullPath(string.IsNullOrWhiteSpace(options.InstallDir)
                ? InstallerPaths.DefaultInstallDir
                : options.InstallDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return new InstallerResult(false, "The install folder path is not valid: " + ex.Message);
        }

        if (IsInstalledAppRunning(installDir))
        {
            return new InstallerResult(
                false,
                "PrismBolt is currently running. Close it, then run the installer again.");
        }

        var staging = Path.Combine(Path.GetTempPath(), "PrismBoltSetup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var quarantined = new List<string>();
        try
        {
            status?.Invoke("Preparing files…");
            progress?.Invoke(0);

            await Task.Run(
                () => ExtractPayload(options.PayloadPath, staging, status, progress, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            var stagedExe = Path.Combine(staging, InstallerPaths.AppExeName);
            if (!File.Exists(stagedExe))
            {
                throw new InstallerException("The installer payload does not contain PrismBolt.exe.");
            }

            var version = ReadStagedVersion(staging, options.FallbackVersion);
            status?.Invoke("Installing PrismBolt…");
            progress?.Invoke(72);

            await Task.Run(() =>
            {
                quarantined = PrepareInstallDirectory(installDir);
                CopyDirectory(staging, installDir, progress, cancellationToken);
                InstallUninstaller(installDir);
                WriteInstallManifest(installDir, version);
            }, cancellationToken).ConfigureAwait(false);

            progress?.Invoke(86);
            status?.Invoke("Registering with Windows…");
            WriteRegistry(installDir, version);

            status?.Invoke("Creating shortcuts…");
            CreateShortcuts(installDir, options);

            progress?.Invoke(100);
            ScheduleFileRemovals(quarantined);

            if (options.LaunchApp)
            {
                LaunchApp(installDir);
            }

            status?.Invoke("Installation complete.");
            return new InstallerResult(
                true,
                "PrismBolt is installed." + (options.LaunchApp ? " Starting PrismBolt…" : string.Empty),
                installDir,
                version);
        }
        catch (OperationCanceledException)
        {
            return new InstallerResult(false, "Installation was cancelled.");
        }
        catch (InstallerException ex)
        {
            return new InstallerResult(false, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException)
        {
            return new InstallerResult(false, "Installation failed: " + ex.Message);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A leftover temp folder is harmless.
            }
        }
    }

    public static InstallerResult Uninstall(InstallerOptions options, Action<string>? status = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        string installDir;
        try
        {
            installDir = Path.GetFullPath(
                string.IsNullOrWhiteSpace(options.InstallDir)
                    ? ReadInstallLocation() ?? InstallerPaths.DefaultInstallDir
                    : options.InstallDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return new InstallerResult(false, "The install folder path is not valid: " + ex.Message);
        }

        if (IsInstalledAppRunning(installDir))
        {
            return new InstallerResult(
                false,
                "PrismBolt is currently running. Close it, then try uninstalling again.",
                installDir);
        }

        try
        {
            status?.Invoke("Removing shortcuts…");
            RemoveShortcuts(options.CreateDesktopShortcut, options.CreateStartMenuShortcut);

            status?.Invoke("Removing registry entries…");
            RemoveRegistry();

            status?.Invoke("Removing program files…");
            RemoveInstallDirectory(installDir);

            status?.Invoke("PrismBolt has been removed.");
            const string message =
                "PrismBolt was uninstalled. Your profiles, history, and settings were kept in the PrismBolt data folder.";
            return new InstallerResult(true, message, installDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new InstallerResult(false, "Uninstall failed: " + ex.Message, installDir);
        }
    }

    private static void ExtractPayload(
        string? payloadPath,
        string staging,
        Action<string>? status,
        Action<double>? progress,
        CancellationToken cancellationToken)
    {
        Stream stream;
        if (!string.IsNullOrWhiteSpace(payloadPath))
        {
            if (!File.Exists(payloadPath))
            {
                throw new InstallerException("The payload file could not be found: " + payloadPath);
            }

            stream = File.OpenRead(payloadPath);
        }
        else
        {
            stream = typeof(InstallerEngine).Assembly.GetManifestResourceStream(InstallerPaths.PayloadResourceName)
                ?? throw new InstallerException(
                    "No installer payload is embedded in this build. Build the installer with -p:PayloadZip=<zip>.");
        }

        using (stream)
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false))
        {
            var entries = archive.Entries;
            var total = Math.Max(1, entries.Count);
            var stagingRoot = Path.GetFullPath(staging);
            if (!stagingRoot.EndsWith(Path.DirectorySeparatorChar))
            {
                stagingRoot += Path.DirectorySeparatorChar;
            }

            for (var i = 0; i < entries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[i];
                if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/'))
                {
                    continue;
                }

                var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                var target = Path.GetFullPath(Path.Combine(stagingRoot, relative));
                if (!target.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InstallerException("The installer payload contains an invalid path.");
                }

                var directory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                entry.ExtractToFile(target, overwrite: true);
                progress?.Invoke(70.0 * (i + 1) / total);
            }
        }
    }

    private static string ReadStagedVersion(string staging, string fallback)
    {
        try
        {
            var versionFile = Path.Combine(staging, "version.txt");
            if (File.Exists(versionFile))
            {
                var text = File.ReadAllText(versionFile).Trim();
                if (text.Length > 0)
                {
                    return text;
                }
            }

            var exe = Path.Combine(staging, InstallerPaths.AppExeName);
            var info = FileVersionInfo.GetVersionInfo(exe);
            var product = info.ProductVersion ?? info.FileVersion;
            if (!string.IsNullOrWhiteSpace(product))
            {
                var plus = product.IndexOf('+');
                return plus > 0 ? product[..plus] : product;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return string.IsNullOrWhiteSpace(fallback) ? "1.0.0" : fallback;
    }

    private static List<string> PrepareInstallDirectory(string installDir)
    {
        var quarantined = new List<string>();
        try
        {
            if (!Directory.Exists(installDir))
            {
                Directory.CreateDirectory(installDir);
                return quarantined;
            }

            foreach (var file in Directory.GetFiles(installDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Running executables and loaded libraries cannot be deleted, but Windows lets
                    // them be renamed aside so the new payload can take their original names. The
                    // renamed files are removed after the processes holding them have exited.
                    var quarantine = Path.Combine(
                        installDir,
                        ".prismbolt-old-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Move(file, quarantine);
                        quarantined.Add(quarantine);
                    }
                    catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                    {
                        throw new InstallerException(
                            "The existing PrismBolt files could not be replaced. Close PrismBolt (and any open uninstall or update window), then try again.",
                            moveEx);
                    }
                }
            }

            foreach (var directory in Directory.GetDirectories(installDir, "*", SearchOption.AllDirectories)
                         .OrderByDescending(path => path.Length))
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Leave anything that could not be removed; the payload copy recreates what it needs.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstallerException(
                "The existing PrismBolt files could not be replaced. Close PrismBolt (and any open uninstall or update window), then try again.",
                ex);
        }

        return quarantined;
    }

    private static void CopyDirectory(
        string source,
        string destination,
        Action<double>? progress,
        CancellationToken cancellationToken)
    {
        var files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
        var total = Math.Max(1, files.Length);
        var sourceRoot = Path.GetFullPath(source);
        for (var i = 0; i < files.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[i];
            var relative = Path.GetRelativePath(sourceRoot, file);
            var target = Path.Combine(destination, relative);
            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.Copy(file, target, overwrite: true);
            progress?.Invoke(72 + 14.0 * (i + 1) / total);
        }
    }

    private static void InstallUninstaller(string installDir)
    {
        var current = Environment.ProcessPath;
        var target = Path.Combine(installDir, InstallerPaths.UninstallExeName);
        if (string.IsNullOrWhiteSpace(current) || !File.Exists(current))
        {
            return;
        }

        try
        {
            if (string.Equals(Path.GetFullPath(current), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            File.Copy(current, target, overwrite: true);

            // In a single-file publish the copied executable is the whole uninstaller. In a
            // framework-dependent build the managed entry assembly, its dependency manifest,
            // runtimeconfig, and local dependency assemblies are needed beside uninstall.exe.
            // AppContext.BaseDirectory (not Assembly.Location) keeps single-file publish clean.
            var sourceDir = AppContext.BaseDirectory;
            var stem = typeof(InstallerEngine).Assembly.GetName().Name;
            if (string.IsNullOrWhiteSpace(sourceDir) || string.IsNullOrWhiteSpace(stem))
            {
                return;
            }

            var mainAssemblyName = stem + ".dll";
            if (!File.Exists(Path.Combine(sourceDir, mainAssemblyName)))
            {
                return;
            }
            var companions = new List<string>
            {
                mainAssemblyName,
                stem + ".deps.json",
                stem + ".runtimeconfig.json",
                stem + ".runtimeconfig.dev.json",
            };

            foreach (var companion in companions)
            {
                var source = Path.Combine(sourceDir, companion);
                if (File.Exists(source))
                {
                    File.Copy(source, Path.Combine(installDir, companion), overwrite: true);
                }
            }

            foreach (var dll in Directory.EnumerateFiles(sourceDir, "*.dll"))
            {
                var name = Path.GetFileName(dll);
                if (string.Equals(name, mainAssemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Copy(dll, Path.Combine(installDir, name), overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstallerException("The uninstaller could not be copied into the install folder: " + ex.Message, ex);
        }
    }

    private static void WriteInstallManifest(string installDir, string version)
    {
        var manifest = new
        {
            version,
            installedAtUtc = DateTimeOffset.UtcNow,
            installDir,
        };
        File.WriteAllText(
            Path.Combine(installDir, "install.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
    }

    private static void WriteRegistry(string installDir, string version)
    {
        var exe = Path.Combine(installDir, InstallerPaths.AppExeName);
        var uninstaller = Path.Combine(installDir, InstallerPaths.UninstallExeName);
        var estimatedKb = EstimateSizeKb(installDir);

        using var appKey = Registry.CurrentUser.CreateSubKey(InstallerPaths.AppRegistryKey);
        appKey.SetValue("InstallDir", installDir);
        appKey.SetValue("Version", version);

        using var capabilities = Registry.CurrentUser.CreateSubKey(InstallerPaths.AppRegistryKey + @"\Capabilities");
        capabilities.SetValue("ApplicationName", InstallerPaths.AppName);
        capabilities.SetValue("ApplicationDescription", "Fast, lightweight, private browsing for Windows.");
        capabilities.SetValue("ApplicationIcon", exe + ",0");

        using (var urlAssociations = Registry.CurrentUser.CreateSubKey(InstallerPaths.AppRegistryKey + @"\Capabilities\URLAssociations"))
        {
            urlAssociations.SetValue("http", InstallerPaths.HtmlProgId);
            urlAssociations.SetValue("https", InstallerPaths.HtmlProgId);
            urlAssociations.SetValue("prismbolt", InstallerPaths.UrlProgId);
        }

        using (var fileAssociations = Registry.CurrentUser.CreateSubKey(InstallerPaths.AppRegistryKey + @"\Capabilities\FileAssociations"))
        {
            fileAssociations.SetValue(".htm", InstallerPaths.HtmlProgId);
            fileAssociations.SetValue(".html", InstallerPaths.HtmlProgId);
        }

        // Register as a browser candidate only. The user's default browser choice is never
        // rewritten: no UserChoice / DefaultBrowser changes are made.
        using (var registered = Registry.CurrentUser.CreateSubKey(InstallerPaths.RegisteredApplicationsKey))
        {
            registered.SetValue(InstallerPaths.AppName, InstallerPaths.AppRegistryKey + @"\Capabilities");
        }

        using (var startMenuInternet = Registry.CurrentUser.CreateSubKey(InstallerPaths.StartMenuInternetKey))
        {
            startMenuInternet.SetValue(string.Empty, InstallerPaths.AppName);
            using var openCommand = startMenuInternet.CreateSubKey(@"shell\open\command");
            openCommand.SetValue(string.Empty, $"\"{exe}\"");
            using var smiCapabilities = startMenuInternet.CreateSubKey("Capabilities");
            smiCapabilities.SetValue("ApplicationName", InstallerPaths.AppName);
            smiCapabilities.SetValue("ApplicationDescription", "Fast, lightweight, private browsing for Windows.");
            smiCapabilities.SetValue("ApplicationIcon", exe + ",0");
            using var smiUrls = smiCapabilities.CreateSubKey("URLAssociations");
            smiUrls.SetValue("http", InstallerPaths.HtmlProgId);
            smiUrls.SetValue("https", InstallerPaths.HtmlProgId);
            smiUrls.SetValue("prismbolt", InstallerPaths.UrlProgId);
            using var smiFiles = smiCapabilities.CreateSubKey("FileAssociations");
            smiFiles.SetValue(".htm", InstallerPaths.HtmlProgId);
            smiFiles.SetValue(".html", InstallerPaths.HtmlProgId);
        }

        WriteProgId(InstallerPaths.HtmlProgId, "PrismBolt HTML Document", exe, isProtocol: false);
        WriteProgId(InstallerPaths.UrlProgId, "PrismBolt URL", exe, isProtocol: true);
        WriteProgId("prismbolt", "PrismBolt URL", exe, isProtocol: true);

        using (var application = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\" + InstallerPaths.AppExeName))
        {
            application.SetValue("FriendlyAppName", InstallerPaths.AppName);
            using var command = application.CreateSubKey(@"shell\open\command");
            command.SetValue(string.Empty, $"\"{exe}\" \"%1\"");
            using var supported = application.CreateSubKey("SupportedTypes");
            supported.SetValue(".htm", string.Empty);
            supported.SetValue(".html", string.Empty);
        }

        using var uninstall = Registry.CurrentUser.CreateSubKey(InstallerPaths.UninstallRegistryKey);
        uninstall.SetValue("DisplayName", InstallerPaths.AppName);
        uninstall.SetValue("DisplayVersion", version);
        uninstall.SetValue("Publisher", "PrismBolt");
        uninstall.SetValue("DisplayIcon", exe + ",0");
        uninstall.SetValue("InstallLocation", installDir);
        uninstall.SetValue("UninstallString", $"\"{uninstaller}\" --uninstall");
        uninstall.SetValue("QuietUninstallString", $"\"{uninstaller}\" --uninstall --silent");
        uninstall.SetValue("NoModify", 1, RegistryValueKind.DWord);
        uninstall.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        uninstall.SetValue("EstimatedSize", estimatedKb, RegistryValueKind.DWord);
    }

    private static void WriteProgId(string progId, string displayName, string exe, bool isProtocol)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId);
        key.SetValue(string.Empty, displayName);
        if (isProtocol)
        {
            key.SetValue("URL Protocol", string.Empty);
        }
        else
        {
            key.SetValue("FriendlyTypeName", displayName);
        }

        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue(string.Empty, $"\"{exe}\" \"%1\"");

        if (!isProtocol)
        {
            using var application = key.CreateSubKey("Application");
            application.SetValue("ApplicationName", InstallerPaths.AppName);
            application.SetValue("ApplicationIcon", exe + ",0");
        }
    }

    private static int EstimateSizeKb(string installDir)
    {
        try
        {
            var bytes = Directory.EnumerateFiles(installDir, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length);
            return (int)Math.Clamp(bytes / 1024, 0, int.MaxValue);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void CreateShortcuts(string installDir, InstallerOptions options)
    {
        // The shortcuts are named after the app but launch the updater, which checks for an
        // update and then starts PrismBolt.exe. Keeping PrismBolt.exe as the shortcut target
        // would bypass the updater entirely.
        var launcher = Path.Combine(installDir, InstallerPaths.UpdaterExeName);
        if (options.CreateStartMenuShortcut)
        {
            var startMenu = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                InstallerPaths.AppName + ".lnk");
            TryCreateShortcut(startMenu, launcher, installDir, "PrismBolt");
        }

        if (options.CreateDesktopShortcut)
        {
            var desktop = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                InstallerPaths.AppName + ".lnk");
            TryCreateShortcut(desktop, launcher, installDir, "PrismBolt");
        }
    }

    private static void RemoveShortcuts(bool removeDesktop, bool removeStartMenu)
    {
        if (removeStartMenu)
        {
            TryDeleteFile(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                InstallerPaths.AppName + ".lnk"));
        }

        if (removeDesktop)
        {
            TryDeleteFile(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                InstallerPaths.AppName + ".lnk"));
        }
    }

    private static void TryCreateShortcut(string linkPath, string targetPath, string workingDirectory, string description)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InstallerException("Windows Script Host is not available, so shortcuts could not be created.");
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType)
                ?? throw new InstallerException("Shortcut creation is not available.");
            var createShortcut = shellType.InvokeMember(
                "CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { linkPath });
            if (createShortcut is null)
            {
                throw new InstallerException("Shortcut creation failed.");
            }

            var shortcutType = createShortcut.GetType();
            shortcutType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, createShortcut, new object[] { targetPath });
            shortcutType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, createShortcut, new object[] { workingDirectory });
            shortcutType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, createShortcut, new object[] { description });
            shortcutType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, createShortcut, new object[] { targetPath + ",0" });
            shortcutType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, createShortcut, null);
            Marshal.FinalReleaseComObject(createShortcut);
        }
        catch (Exception ex) when (ex is COMException or System.Reflection.TargetInvocationException or UnauthorizedAccessException or IOException)
        {
            throw new InstallerException("A shortcut could not be created: " + ex.Message, ex);
        }
        finally
        {
            if (shell is not null)
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    private static void RemoveRegistry()
    {
        TryDeleteKey(InstallerPaths.UninstallRegistryKey);
        TryDeleteKey(InstallerPaths.AppRegistryKey);
        TryDeleteKey(InstallerPaths.StartMenuInternetKey);
        TryDeleteKey(@"Software\Classes\" + InstallerPaths.HtmlProgId);
        TryDeleteKey(@"Software\Classes\" + InstallerPaths.UrlProgId);
        TryDeleteKey(@"Software\Classes\prismbolt");
        TryDeleteKey(@"Software\Classes\Applications\" + InstallerPaths.AppExeName);
        try
        {
            using var registered = Registry.CurrentUser.OpenSubKey(InstallerPaths.RegisteredApplicationsKey, writable: true);
            registered?.DeleteValue(InstallerPaths.AppName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
        }
    }

    private static void TryDeleteKey(string subKey)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
        }
    }

    /// <summary>Deletes the install folder; if the running uninstaller lives there, moves it aside first.</summary>
    private static bool RemoveInstallDirectory(string installDir)
    {
        var current = Environment.ProcessPath;
        var normalizedDir = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar);
        var currentInDir = !string.IsNullOrWhiteSpace(current)
            && Path.GetFullPath(current).StartsWith(normalizedDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        if (!Directory.Exists(installDir))
        {
            return false;
        }

        try
        {
            if (!currentInDir)
            {
                Directory.Delete(installDir, recursive: true);
                return false;
            }

            // A running executable cannot be deleted, but on Windows its file can be renamed.
            // Move the uninstaller to %TEMP%, delete the install folder, and queue the
            // temporary copy for deletion once this process exits.
            string? moved = null;
            try
            {
                moved = Path.Combine(
                    Path.GetTempPath(),
                    "PrismBolt-uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Move(current!, moved);
                Directory.Delete(installDir, recursive: true);
                ScheduleFileRemovals(new[] { moved });
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (moved is not null && File.Exists(moved) && !File.Exists(current!))
                {
                    try
                    {
                        File.Move(moved, current!);
                    }
                    catch (Exception restoreEx) when (restoreEx is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                // Renaming was not possible: remove everything except the running file and
                // schedule folder cleanup after this process exits.
                foreach (var file in Directory.EnumerateFiles(installDir))
                {
                    if (!string.Equals(Path.GetFullPath(file), Path.GetFullPath(current!), StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteFile(file);
                    }
                }

                foreach (var directory in Directory.EnumerateDirectories(installDir))
                {
                    try
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                    catch (Exception deleteEx) when (deleteEx is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                ScheduleDirectoryRemoval(installDir);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw;
        }
    }

    private static void ScheduleFileRemovals(IReadOnlyCollection<string> files)
    {
        var targets = files
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (targets.Count == 0)
        {
            return;
        }

        try
        {
            // A small hidden script retries while the updater or uninstaller that owns a
            // renamed file is still shutting down, then removes itself.
            var scriptPath = Path.Combine(
                Path.GetTempPath(),
                "PrismBolt-cleanup-" + Guid.NewGuid().ToString("N") + ".cmd");
            var builder = new StringBuilder();
            builder.AppendLine("@echo off");
            builder.AppendLine("setlocal EnableExtensions");
            builder.AppendLine("ping 127.0.0.1 -n 3 >nul");
            builder.AppendLine("for /L %%I in (1,1,30) do (");
            builder.AppendLine("  call :attempt");
            builder.Append("  ");
            foreach (var target in targets)
            {
                builder.Append("if not exist \"").Append(EscapeBatchPath(target)).Append("\" ");
            }

            builder.AppendLine("goto done");
            builder.AppendLine("  ping 127.0.0.1 -n 1 >nul");
            builder.AppendLine(")");
            builder.AppendLine(":done");
            builder.AppendLine("del /f /q \"%~f0\" >nul 2>&1");
            builder.AppendLine("exit /b 0");
            builder.AppendLine(":attempt");
            foreach (var target in targets)
            {
                var escaped = EscapeBatchPath(target);
                builder.Append("if exist \"").Append(escaped).Append("\" del /f /q \"")
                    .Append(escaped).AppendLine("\" >nul 2>&1");
            }

            builder.AppendLine("exit /b 0");
            File.WriteAllText(scriptPath, builder.ToString(), new UTF8Encoding(false));

            var arguments = $"/c \"\"{scriptPath}\"\"";
            var startInfo = new ProcessStartInfo("cmd.exe", arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetTempPath(),
            };
            Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            // A leftover temporary copy is harmless.
        }
    }

    private static string EscapeBatchPath(string path) => path.Replace("%", "%%");

    private static void ScheduleDirectoryRemoval(string directory)
    {
        try
        {
            var quoted = directory.TrimEnd('\\') + "\\";
            var arguments = $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{quoted}\"";
            var startInfo = new ProcessStartInfo("cmd.exe", arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetTempPath(),
            };
            Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        {
            // If scheduling fails, the remaining folder only contains the running uninstaller.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void LaunchApp(string installDir)
    {
        var exe = Path.Combine(installDir, InstallerPaths.AppExeName);
        if (!File.Exists(exe))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(exe)
        {
            WorkingDirectory = installDir,
            UseShellExecute = true,
        });
    }
}

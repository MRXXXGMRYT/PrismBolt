using System.IO;

namespace PrismBolt.Installer;

public enum InstallerMode
{
    Install,
    Uninstall,
    Version,
}

public sealed class InstallerArguments
{
    public InstallerMode Mode { get; init; } = InstallerMode.Install;
    public InstallerOptions Options { get; init; } = new();
    public bool Silent { get; init; }
    public bool Update { get; init; }
    public bool Uninstall { get; init; }
    public bool InstallDirSpecified { get; init; }
    public string? ParseError { get; init; }
}

/// <summary>
/// Parses installer.exe arguments. Unknown switches are rejected so typos surface in
/// silent runs instead of being silently ignored.
/// </summary>
public static class InstallerCommandLine
{
    public static InstallerArguments Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new InstallerOptions();
        var silent = false;
        var update = false;
        var uninstall = false;
        var version = false;
        var dirSpecified = false;
        var launchSpecified = false;
        var launch = false;

        string? error = null;
        for (var i = 0; i < args.Length && error is null; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            switch (arg.ToLowerInvariant())
            {
                case "--silent":
                case "/silent":
                case "-s":
                    silent = true;
                    break;
                case "--update":
                    update = true;
                    break;
                case "--uninstall":
                    uninstall = true;
                    break;
                case "--launch":
                    launch = true;
                    launchSpecified = true;
                    break;
                case "--no-launch":
                    launch = false;
                    launchSpecified = true;
                    break;
                case "--no-desktop-shortcut":
                    options.CreateDesktopShortcut = false;
                    break;
                case "--no-start-menu-shortcut":
                    options.CreateStartMenuShortcut = false;
                    break;
                case "--no-shortcuts":
                    options.CreateDesktopShortcut = false;
                    options.CreateStartMenuShortcut = false;
                    break;
                case "--version":
                    version = true;
                    break;
                case "--dir":
                case "--install-dir":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        error = $"{arg} requires a folder path.";
                        break;
                    }

                    options.InstallDir = args[++i];
                    dirSpecified = true;
                    break;
                case "--payload":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        error = "--payload requires a zip file path.";
                        break;
                    }

                    options.PayloadPath = args[++i];
                    break;
                default:
                    if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                    {
                        options.InstallDir = arg[6..];
                        if (string.IsNullOrWhiteSpace(options.InstallDir))
                        {
                            error = "--dir requires a folder path.";
                        }

                        dirSpecified = true;
                    }
                    else if (arg.StartsWith("--install-dir=", StringComparison.OrdinalIgnoreCase))
                    {
                        options.InstallDir = arg[14..];
                        if (string.IsNullOrWhiteSpace(options.InstallDir))
                        {
                            error = "--install-dir requires a folder path.";
                        }

                        dirSpecified = true;
                    }
                    else if (arg.StartsWith("--payload=", StringComparison.OrdinalIgnoreCase))
                    {
                        options.PayloadPath = arg[10..];
                        if (string.IsNullOrWhiteSpace(options.PayloadPath))
                        {
                            error = "--payload requires a zip file path.";
                        }
                    }
                    else
                    {
                        error = $"Unknown argument '{arg}'.";
                    }

                    break;
            }
        }

        if (error is null && update && uninstall)
        {
            error = "--update and --uninstall cannot be combined.";
        }

        options.Silent = silent;
        options.Update = update;
        options.Uninstall = uninstall;
        // Interactive runs launch the browser unless the user unchecks the box; silent runs
        // launch only when explicitly requested (the updater passes --launch).
        options.LaunchApp = launchSpecified ? launch : !silent;
        options.FallbackVersion = InstallerPaths.InstallerVersion;

        if (error is null && !dirSpecified)
        {
            var existingLocation = InstallerEngine.ReadInstallLocation();
            if (string.IsNullOrWhiteSpace(existingLocation) && uninstall)
            {
                // The registry entry may already be gone (for example when uninstall.exe is
                // run from a moved install folder). Fall back to the folder containing the
                // running uninstaller if it still holds PrismBolt.exe.
                var processDir = Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(processDir)
                    && File.Exists(Path.Combine(processDir, InstallerPaths.AppExeName)))
                {
                    existingLocation = processDir;
                }
            }

            options.InstallDir = string.IsNullOrWhiteSpace(existingLocation)
                ? InstallerPaths.DefaultInstallDir
                : existingLocation;
        }

        var mode = version
            ? InstallerMode.Version
            : uninstall
                ? InstallerMode.Uninstall
                : InstallerMode.Install;

        return new InstallerArguments
        {
            Mode = mode,
            Options = options,
            Silent = silent,
            Update = update,
            Uninstall = uninstall,
            InstallDirSpecified = dirSpecified,
            ParseError = error,
        };
    }
}

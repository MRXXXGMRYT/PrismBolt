using System.IO;
using System.Windows;
using PrismBolt.Core.Updater;

namespace PrismBolt.Updater;

public partial class App : Application
{
    private const string Usage =
        "Usage: PrismBoltUpdater.exe [--check] [--silent] [--feed <url>] [--app-dir <folder>] [--installer <path>]";

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var args = UpdaterCommandLine.Parse(e.Args);
        if (args.ParseError is not null)
        {
            if (args.Silent || args.CheckOnly)
            {
                TryWriteError(args.ParseError);
                Shutdown(64);
                return;
            }

            MessageBox.Show(
                args.ParseError + "\n\n" + Usage,
                "PrismBolt Updater",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(64);
            return;
        }

        UpdaterEnvironment environment;
        try
        {
            environment = UpdaterEngine.CreateEnvironment(args);
        }
        catch (Exception ex) when (ex is ArgumentException
                                       or NotSupportedException
                                       or PathTooLongException
                                       or System.Security.SecurityException
                                       or IOException
                                       or UnauthorizedAccessException)
        {
            var message = "The updater could not resolve the PrismBolt install folder: " + ex.Message;
            if (args.Silent || args.CheckOnly)
            {
                TryWriteError(message);
                Shutdown(1);
                return;
            }

            MessageBox.Show(message, "PrismBolt Updater", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        if (args.CheckOnly)
        {
            Shutdown(await RunCheckAsync(environment));
            return;
        }

        if (args.Silent)
        {
            Shutdown(await RunSilentAsync(args, environment));
            return;
        }

        var window = new MainWindow(args, environment);
        MainWindow = window;
        window.Closed += (_, _) => Shutdown(window.ExitCode);
        window.Show();
    }

    private static async Task<int> RunCheckAsync(UpdaterEnvironment environment)
    {
        try
        {
            using var client = new GitHubReleaseClient();
            var result = await UpdaterEngine.CheckAsync(environment, client, CancellationToken.None).ConfigureAwait(false);
            if (!result.IsUpdateAvailable)
            {
                TryWriteOutput($"PrismBolt is up to date ({result.CurrentVersion}).");
                return 0;
            }

            TryWriteOutput($"Update available: {result.CurrentVersion} -> {result.LatestVersion}");
            var asset = GitHubReleaseParser.SelectInstallerAsset(result.Release);
            if (asset is not null)
            {
                TryWriteOutput($"Installer: {asset.Name}");
            }

            return 10;
        }
        catch (Exception ex)
        {
            TryWriteError("Update check failed: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunSilentAsync(UpdaterArguments args, UpdaterEnvironment environment)
    {
        string? downloaded = null;
        try
        {
            using var client = new GitHubReleaseClient();
            var result = await UpdaterEngine.CheckAsync(environment, client, CancellationToken.None).ConfigureAwait(false);
            if (!result.IsUpdateAvailable)
            {
                UpdaterEngine.LaunchApp(environment.AppDir);
                return 0;
            }

            string installerPath;
            if (!string.IsNullOrWhiteSpace(args.InstallerPath))
            {
                installerPath = Path.GetFullPath(args.InstallerPath);
                if (!File.Exists(installerPath))
                {
                    throw new UpdateException("The installer file was not found: " + installerPath);
                }
            }
            else
            {
                var asset = GitHubReleaseParser.SelectInstallerAsset(result.Release)
                    ?? throw new UpdateException("The latest release does not include a downloadable installer.");
                installerPath = await UpdaterEngine.DownloadAndVerifyAsync(
                    client,
                    result.Release,
                    asset,
                    result.LatestVersion,
                    environment.Token,
                    progress: null,
                    status: null,
                    CancellationToken.None).ConfigureAwait(false);
                downloaded = installerPath;
            }

            await UpdaterEngine.CloseRunningAppAsync(environment.AppDir, null, CancellationToken.None).ConfigureAwait(false);
            await UpdaterEngine.RunInstallerAsync(installerPath, environment.AppDir, null, CancellationToken.None)
                .ConfigureAwait(false);

            UpdaterEngine.DeleteDownloadedInstaller(downloaded);
            downloaded = null;
            return 0;
        }
        catch (Exception ex)
        {
            TryWriteError("Update failed: " + ex.Message);
            UpdaterEngine.DeleteDownloadedInstaller(downloaded);
            return 1;
        }
    }

    private static void TryWriteOutput(string line)
    {
        try
        {
            Console.Out.WriteLine(line);
        }
        catch (Exception)
        {
            // WinExe launches without a console have nowhere to write; the exit code still reports the result.
        }
    }

    private static void TryWriteError(string line)
    {
        try
        {
            Console.Error.WriteLine(line);
        }
        catch (Exception)
        {
        }
    }
}

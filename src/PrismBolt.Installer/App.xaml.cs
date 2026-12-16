using System.Windows;

namespace PrismBolt.Installer;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        InstallerArguments args;
        try
        {
            args = InstallerCommandLine.Parse(e.Args);
        }
        catch (Exception ex)
        {
            if (e.Args.Any(a => string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase)))
            {
                ExitProcess(64);
                return;
            }

            MessageBox.Show(
                "PrismBolt Setup could not read its arguments.\n\n" + ex.Message,
                "PrismBolt Setup",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            ExitProcess(64);
            return;
        }

        if (args.ParseError is not null)
        {
            if (args.Silent)
            {
                ExitProcess(64);
                return;
            }

            MessageBox.Show(
                args.ParseError,
                "PrismBolt Setup",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            ExitProcess(64);
            return;
        }

        if (args.Mode == InstallerMode.Version)
        {
            try
            {
                Console.WriteLine(InstallerPaths.InstallerVersion);
            }
            catch (Exception)
            {
                // There is no console attached for a WinExe launch; nothing else to report.
            }

            ExitProcess(0);
            return;
        }

        if (args.Silent)
        {
            var exitCode = 1;
            try
            {
                if (args.Mode == InstallerMode.Uninstall)
                {
                    var result = InstallerEngine.Uninstall(args.Options);
                    exitCode = result.Success ? 0 : 1;
                }
                else
                {
                    var result = await InstallerEngine.InstallAsync(args.Options).ConfigureAwait(true);
                    exitCode = result.Success ? 0 : 1;
                }
            }
            catch (Exception)
            {
                exitCode = 1;
            }

            ExitProcess(exitCode);
            return;
        }

        var window = new MainWindow(args);
        MainWindow = window;
        window.Closed += (_, _) => ExitProcess(window.ExitCode);
        window.Show();
    }

    /// <summary>
    /// Ends the process without running WPF's shutdown telemetry. A single-file uninstaller
    /// moves its running executable aside and deletes the install folder before exiting, so
    /// lazily loading WPF assemblies during Application.Shutdown can no longer find the bundle.
    /// </summary>
    private static void ExitProcess(int exitCode)
    {
        try
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
        catch (Exception)
        {
        }

        Environment.Exit(exitCode);
    }
}

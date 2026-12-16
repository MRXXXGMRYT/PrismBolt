namespace PrismBolt.Updater;

public sealed class UpdaterArguments
{
    public bool CheckOnly { get; init; }
    public bool Silent { get; init; }
    public string? FeedUrl { get; init; }
    public string? AppDir { get; init; }
    public string? InstallerPath { get; init; }
    public string? ParseError { get; init; }
}

public static class UpdaterCommandLine
{
    public static UpdaterArguments Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var checkOnly = false;
        var silent = false;
        string? feedUrl = null;
        string? appDir = null;
        string? installerPath = null;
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
                case "--check":
                    checkOnly = true;
                    break;
                case "--silent":
                case "/silent":
                case "-s":
                    silent = true;
                    break;
                case "--feed":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        error = "--feed requires a URL.";
                        break;
                    }

                    feedUrl = args[++i];
                    break;
                case "--app-dir":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        error = "--app-dir requires a folder path.";
                        break;
                    }

                    appDir = args[++i];
                    break;
                case "--installer":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        error = "--installer requires an executable path.";
                        break;
                    }

                    installerPath = args[++i];
                    break;
                default:
                    if (arg.StartsWith("--feed=", StringComparison.OrdinalIgnoreCase))
                    {
                        feedUrl = arg[7..];
                        if (string.IsNullOrWhiteSpace(feedUrl))
                        {
                            error = "--feed requires a URL.";
                        }
                    }
                    else if (arg.StartsWith("--app-dir=", StringComparison.OrdinalIgnoreCase))
                    {
                        appDir = arg[10..];
                        if (string.IsNullOrWhiteSpace(appDir))
                        {
                            error = "--app-dir requires a folder path.";
                        }
                    }
                    else if (arg.StartsWith("--installer=", StringComparison.OrdinalIgnoreCase))
                    {
                        installerPath = arg[12..];
                        if (string.IsNullOrWhiteSpace(installerPath))
                        {
                            error = "--installer requires an executable path.";
                        }
                    }
                    else
                    {
                        error = $"Unknown argument '{arg}'.";
                    }

                    break;
            }
        }

        return new UpdaterArguments
        {
            CheckOnly = checkOnly,
            Silent = silent,
            FeedUrl = feedUrl,
            AppDir = appDir,
            InstallerPath = installerPath,
            ParseError = error,
        };
    }
}

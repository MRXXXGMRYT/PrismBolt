using System.Windows.Media.Imaging;

namespace PrismBolt.App.ViewModels;

public sealed class HomeSiteViewModel
{
    public required string Url { get; init; }
    public required string Title { get; init; }
    public required string Host { get; init; }
    public required string Letter { get; init; }
    public BitmapImage? Icon { get; init; }

    public string AccessibleName => string.Equals(Title, Host, StringComparison.OrdinalIgnoreCase)
        ? $"Open {Title}"
        : $"Open {Title} ({Host})";

    public static HomeSiteViewModel Create(string url, string title, BitmapImage? icon)
    {
        var host = url;
        var label = title;
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            {
                host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
            }
        }
        catch
        {
        }

        if (string.IsNullOrWhiteSpace(label))
        {
            label = host;
        }

        var letter = "?";
        foreach (var ch in label)
        {
            if (char.IsLetterOrDigit(ch))
            {
                letter = char.ToUpperInvariant(ch).ToString();
                break;
            }
        }

        return new HomeSiteViewModel
        {
            Url = url,
            Title = label,
            Host = host,
            Letter = letter,
            Icon = icon,
        };
    }
}

namespace PrismBolt.Core.Services;

/// <summary>Normalizes web URLs to scheme://host[:port] origins for per-site settings.</summary>
public static class SiteOrigin
{
    public static bool TryGetOrigin(string? url, out string origin)
    {
        origin = string.Empty;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (string.IsNullOrEmpty(uri.Host))
        {
            return false;
        }

        origin = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        return true;
    }

    public static string GetOrigin(string? url) => TryGetOrigin(url, out var origin) ? origin : string.Empty;

    public static bool IsSameOrigin(string? left, string? right)
    {
        var a = GetOrigin(left);
        var b = GetOrigin(right);
        return a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}

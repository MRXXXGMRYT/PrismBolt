using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>Fetches favicons from WebView2 and caches them locally under favicons/.</summary>
public sealed class FaviconCacheService
{
    private static readonly TimeSpan MaxCacheAge = TimeSpan.FromDays(7);

    private readonly AppPaths _paths;
    private readonly FileLogger _log;
    private readonly ConcurrentDictionary<string, byte[]> _memory = new(StringComparer.Ordinal);

    public FaviconCacheService(AppPaths paths, FileLogger log)
    {
        _paths = paths;
        _log = log;
    }

    public async Task<BitmapImage?> GetFaviconAsync(string pageUrl, CoreWebView2 core, bool isPrivate = false)
    {
        if (string.IsNullOrWhiteSpace(pageUrl) || !Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        var key = Hash(pageUrl);
        var file = Path.Combine(_paths.FaviconsDirectory, key + ".png");

        try
        {
            if (!isPrivate)
            {
                if (_memory.TryGetValue(key, out var memoryBytes))
                {
                    return ToImage(memoryBytes);
                }

                if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < MaxCacheAge)
                {
                    var diskBytes = await File.ReadAllBytesAsync(file).ConfigureAwait(true);
                    if (diskBytes.Length > 0)
                    {
                        _memory[key] = diskBytes;
                        return ToImage(diskBytes);
                    }
                }
            }

            await using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png).ConfigureAwait(true);
            if (stream is null)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer).ConfigureAwait(true);
            var bytes = buffer.ToArray();
            if (bytes.Length == 0)
            {
                return null;
            }

            if (!isPrivate)
            {
                _memory[key] = bytes;
                Directory.CreateDirectory(_paths.FaviconsDirectory);
                await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(true);
            }

            return ToImage(bytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"Favicon fetch failed for '{pageUrl}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Returns a cached favicon synchronously if one exists; never performs network I/O.</summary>
    public BitmapImage? TryGetCached(string pageUrl, bool isPrivate = false)
    {
        if (isPrivate || string.IsNullOrWhiteSpace(pageUrl))
        {
            return null;
        }

        var key = Hash(pageUrl);
        if (_memory.TryGetValue(key, out var memoryBytes))
        {
            return ToImage(memoryBytes);
        }

        var file = Path.Combine(_paths.FaviconsDirectory, key + ".png");
        try
        {
            if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < MaxCacheAge)
            {
                var bytes = File.ReadAllBytes(file);
                if (bytes.Length > 0)
                {
                    _memory[key] = bytes;
                    return ToImage(bytes);
                }
            }
        }
        catch
        {
        }

        return null;
    }

    public static BitmapImage? ToImage(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }
}

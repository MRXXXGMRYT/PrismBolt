using System.Net.Http.Headers;
using System.Text;

namespace PrismBolt.Core.Updater;

/// <summary>Fetches GitHub Releases metadata and downloads assets over HTTPS.</summary>
public sealed class GitHubReleaseClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public GitHubReleaseClient(HttpClient? http = null)
    {
        if (http is null)
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            _ownsClient = true;
        }
        else
        {
            _http = http;
            _ownsClient = false;
        }
    }

    public async Task<GitHubRelease> GetLatestReleaseAsync(
        string feedUrl,
        string? token,
        string userAgent,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new UpdateException("The update feed URL must be an absolute http:// or https:// address.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd(userAgent);
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("The update feed request timed out.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateException("Could not reach the update feed: " + ex.Message, ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                var hint = status is 401 or 403 or 404
                    ? " No published release was found, or the repository is private and requires PRISMBOLT_UPDATE_TOKEN."
                    : string.Empty;
                throw new UpdateException($"The update feed returned HTTP {status}.{hint}");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return GitHubReleaseParser.Parse(json);
        }
    }

    public async Task DownloadInstallerAsync(
        string downloadUrl,
        string destinationPath,
        string? token = null,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new UpdateException("The installer download URL is not a valid http:// or https:// address.");
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("PrismBoltUpdater");
            request.Headers.Accept.ParseAdd("application/octet-stream");
            if (!string.IsNullOrWhiteSpace(token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            }

            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("The installer download timed out.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateException("Could not download the update installer: " + ex.Message, ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"The installer download returned HTTP {(int)response.StatusCode}.");
            }

            var total = response.Content.Headers.ContentLength;
            var buffer = new byte[64 * 1024];
            long received = 0;
            var lastReported = -1L;

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var destination = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                useAsync: true);

            progress?.Report(new UpdateDownloadProgress(0, total));
            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;

                // Report on ~64 KB steps or when a total is unknown to keep the UI responsive.
                if (received - lastReported >= 64 * 1024 || total is > 0 && received >= total.Value)
                {
                    lastReported = received;
                    progress?.Report(new UpdateDownloadProgress(received, total));
                }
            }

            progress?.Report(new UpdateDownloadProgress(received, total ?? received));
        }
    }

    public async Task<string> DownloadStringAsync(string url, string? token, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new UpdateException("The checksum manifest URL is not a valid http:// or https:// address.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("PrismBoltUpdater");
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("The checksum manifest request timed out.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateException("Could not download the checksum manifest: " + ex.Message, ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"The checksum manifest returned HTTP {(int)response.StatusCode}.");
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}

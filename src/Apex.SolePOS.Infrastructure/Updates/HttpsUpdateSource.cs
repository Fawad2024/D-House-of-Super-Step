using System.Net;
using System.Net.Http.Headers;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;

namespace Apex.SolePOS.Infrastructure.Updates;

/// <summary>
/// Reads updates over https. Used only when a person presses "Check for updates" or installs one, or by the daily check
/// and download, which an administrator can switch off. The request says nothing about the shop, the computer or the installed version, and
/// nothing received is ever run from here: <see cref="UpdateManager"/> checks the signature and the checksum.
/// </summary>
public sealed class HttpsUpdateSource : IUpdateSource, IDisposable
{
    private const int MostRedirects = 5;

    /// <summary>A download may take long, but not stand still.</summary>
    private static readonly TimeSpan Silence = TimeSpan.FromMinutes(1);

    private readonly HttpClient _client;

    /// <param name="handler">For tests; otherwise the normal https handler, which does not follow redirects by itself.</param>
    public HttpsUpdateSource(HttpMessageHandler? handler = null)
    {
        _client = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        })
        {
            Timeout = TimeSpan.FromMinutes(30),
        };
        _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ApexSolePOS", null));
    }

    public Task<string> ReadManifestAsync(Uri address, CancellationToken cancellationToken = default) => GuardAsync(address, async token =>
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new AppValidationException("No update has been published yet.");
        }

        response.EnsureSuccessStatusCode();
        using var text = new MemoryStream();
        await CopyAsync(response, text, SignedUpdate.MaxLength, null, limit.Token);
        return System.Text.Encoding.UTF8.GetString(text.ToArray());
    }, cancellationToken);

    public Task DownloadAsync(Uri address, Stream destination, long size, IProgress<double>? progress, CancellationToken cancellationToken = default) =>
        GuardAsync(address, async token =>
        {
            using var response = await GetPackageAsync(address, token);
            response.EnsureSuccessStatusCode();
            await CopyAsync(response, destination, size, progress, token);
            return true;
        }, cancellationToken);

    /// <summary>
    /// Download pages such as GitHub's hand the file over from another address. Following that is safe for the setup file
    /// only, because its size and checksum are in the signed description; every step must be https.
    /// </summary>
    private async Task<HttpResponseMessage> GetPackageAsync(Uri address, CancellationToken cancellationToken)
    {
        for (var i = 0; ; i++)
        {
            var response = await _client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } next)
            {
                return response;
            }

            response.Dispose();
            address = new Uri(address, next);
            if (i == MostRedirects || address.Scheme != Uri.UriSchemeHttps)
            {
                throw new HttpRequestException("The download address leads nowhere safe.");
            }
        }
    }

    public void Dispose() => _client.Dispose();

    private static async Task CopyAsync(HttpResponseMessage response, Stream destination, long most, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Silence);
        while ((read = await body.ReadAsync(buffer, limit.Token)) > 0)
        {
            limit.CancelAfter(Silence);
            total += read;
            if (total > most)
            {
                throw new AppValidationException("The update server sent more than expected. Nothing was installed. Contact support.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            progress?.Report((double)total / most);
        }
    }

    private static async Task<T> GuardAsync<T>(Uri address, Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            throw new AppValidationException("Updates are only read over a secure (https) connection.");
        }

        try
        {
            return await read(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AppValidationException("The update server could not be reached. Check the internet connection and try again later. The program works normally without it.", ex);
        }
    }
}

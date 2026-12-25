using System.Net.Http.Headers;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;

namespace Apex.SolePOS.Infrastructure.Updates;

/// <summary>
/// Reads updates over https. Used only when a person presses "Check for updates" or installs one, or by the daily check
/// an administrator switched on. The request says nothing about the shop, the computer or the installed version, and
/// nothing received is ever run from here: <see cref="UpdateManager"/> checks the signature and the checksum.
/// </summary>
public sealed class HttpsUpdateSource : IUpdateSource, IDisposable
{
    private readonly HttpClient _client;

    /// <param name="handler">For tests; otherwise the normal https handler, which does not follow redirects.</param>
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
        response.EnsureSuccessStatusCode();
        using var text = new MemoryStream();
        await CopyAsync(response, text, SignedUpdate.MaxLength, null, limit.Token);
        return System.Text.Encoding.UTF8.GetString(text.ToArray());
    }, cancellationToken);

    public Task DownloadAsync(Uri address, Stream destination, long size, IProgress<double>? progress, CancellationToken cancellationToken = default) =>
        GuardAsync(address, async token =>
        {
            using var response = await _client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await CopyAsync(response, destination, size, progress, token);
            return true;
        }, cancellationToken);

    public void Dispose() => _client.Dispose();

    private static async Task CopyAsync(HttpResponseMessage response, Stream destination, long most, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await body.ReadAsync(buffer, cancellationToken)) > 0)
        {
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
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AppValidationException("The update server could not be reached. Check the internet connection and try again later. The program works normally without it.", ex);
        }
    }
}

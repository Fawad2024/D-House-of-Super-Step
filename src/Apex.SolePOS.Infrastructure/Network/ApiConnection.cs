using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Remote;

namespace Apex.SolePOS.Infrastructure.Network;

/// <summary>What the server's /health answered.</summary>
public sealed record ServerHealth(bool Reachable, bool Healthy, string Message, string? Version = null, DateTime? ServerTimeUtc = null);

/// <summary>The result of "Test connection": what was found, and the certificate to accept when it is the shop's own.</summary>
public sealed record ConnectionTestResult(bool Succeeded, string Message, string? CertificateThumbprint, string? CertificateSubject, bool CertificateTrusted,
    string? ServerVersion);

/// <summary>
/// The desktop's connection to the shop's server in network mode. Every call carries the session token of the
/// signed-in person and this computer's name and key. A failure to reach the server becomes a
/// <see cref="ServerUnavailableException"/> with a plain message; nothing is ever saved anywhere else instead.
/// </summary>
public sealed class ApiConnection : IDisposable
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(3);

    private readonly HttpClient _client;
    private readonly Lock _gate = new();
    private string? _token;
    private string? _terminalKey;

    public ApiConnection(Uri server, string workstation, string? terminalKey, HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentException.ThrowIfNullOrWhiteSpace(workstation);
        Server = server;
        Workstation = workstation;
        _terminalKey = terminalKey;
        _client = new HttpClient(handler, disposeHandler: true) { BaseAddress = server, Timeout = Timeout.InfiniteTimeSpan };
    }

    public Uri Server { get; }
    public string Workstation { get; }

    /// <summary>The session token from the last sign-in (null when signed out).</summary>
    public string? Token
    {
        get { lock (_gate) { return _token; } }
        set { lock (_gate) { _token = value; } }
    }

    public string? TerminalKey
    {
        get { lock (_gate) { return _terminalKey; } }
        set { lock (_gate) { _terminalKey = value; } }
    }

    /// <summary>Raised when the server could not be reached, and again when a later call succeeds.</summary>
    public event EventHandler<bool>? ReachabilityChanged;

    private bool _lastReachable = true;

    /// <summary>The handler for a real server: short connect timeout and the certificate check (or the accepted shop certificate).</summary>
    public static HttpMessageHandler CreateHandler(string? acceptedThumbprint) => new SocketsHttpHandler
    {
        ConnectTimeout = ConnectTimeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = DecompressionMethods.All,
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                errors == SslPolicyErrors.None || (acceptedThumbprint is { Length: > 0 } && certificate is not null
                                                   && string.Equals(Thumbprint(certificate), acceptedThumbprint, StringComparison.OrdinalIgnoreCase)),
        },
    };

    /// <summary>SHA-256 of a certificate, as shown to the owner and stored when they accept it.</summary>
    public static string Thumbprint(X509Certificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    }

    /// <summary>
    /// Runs one service method on the server. <paramref name="body"/> is the JSON array of arguments. Returns the result
    /// element (when the method has one) and the file the server wrote (for export methods).
    /// </summary>
    public async Task<(JsonElement? Result, byte[]? Output)> CallAsync(string contract, string wireName, byte[] body, bool changesData,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/rpc/{contract}/{wireName}") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        AddHeaders(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CallTimeout);
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (Unreachable(ex, cancellationToken) is { } problem)
        {
            Report(false);
            throw problem(changesData);
        }

        using (response)
        {
            Report(true);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            using var document = TryParse(bytes);
            var root = document?.RootElement;
            if (response.IsSuccessStatusCode && root is { ValueKind: JsonValueKind.Object } ok)
            {
                JsonElement? result = ok.TryGetProperty("r", out var r) ? r.Clone() : null;
                var output = ok.TryGetProperty("o", out var o) && o.ValueKind == JsonValueKind.String ? o.GetBytesFromBase64() : null;
                return (result, output);
            }

            if (root is { ValueKind: JsonValueKind.Object } error && error.TryGetProperty("fault", out var faultElement)
                && faultElement.Deserialize<RemoteFault>(RemoteJson.Options) is { } fault)
            {
                throw fault.ToException();
            }

            throw response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new RemoteFault(RemoteFault.SignedOut, "Your session has ended. Please sign in again.").ToException(),
                HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout =>
                    new ServerUnavailableException("The server is not ready (its database may be stopped). Nothing was saved. Try again in a moment."),
                _ => new RemoteServerException(RemoteFault.GenericMessage),
            };
        }
    }

    /// <summary>Asks the server's /health (no sign-in needed).</summary>
    public async Task<ServerHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "health");
            AddHeaders(request);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await _client.SendAsync(request, timeout.Token).ConfigureAwait(false);
            using var document = TryParse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            var root = document?.RootElement;
            string? Text(string name) => root is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;
            var time = Text("serverTimeUtc") is { } t && DateTime.TryParse(t, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : (DateTime?)null;
            Report(true);
            return response.IsSuccessStatusCode
                ? new ServerHealth(true, true, "Connected to the server.", Text("version"), time)
                : new ServerHealth(true, false, "The server is running but cannot reach its database.", Text("version"), time);
        }
        catch (Exception ex) when (Unreachable(ex, cancellationToken) is not null)
        {
            Report(false);
            return new ServerHealth(false, false, "The server cannot be reached.");
        }
    }

    /// <summary>
    /// "Test connection" before saving: reaches /health and /api/version and reports the certificate, so the owner can
    /// accept the shop's own certificate by its fingerprint.
    /// </summary>
    public static async Task<ConnectionTestResult> TestAsync(Uri server, string? acceptedThumbprint, HttpMessageHandler? handler = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        string? thumbprint = null, subject = null;
        var trusted = false;
        handler ??= new SocketsHttpHandler
        {
            ConnectTimeout = ConnectTimeout,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                {
                    if (certificate is not null)
                    {
                        thumbprint = Thumbprint(certificate);
                        subject = certificate.Subject;
                    }

                    trusted = errors == SslPolicyErrors.None;
                    // An untrusted certificate is refused (nothing is sent); its fingerprint is shown so the owner can accept it.
                    return trusted || (thumbprint is not null && string.Equals(thumbprint, acceptedThumbprint, StringComparison.OrdinalIgnoreCase));
                },
            },
        };
        using var client = new HttpClient(handler, disposeHandler: true) { BaseAddress = server, Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            using var health = await client.GetAsync("health", cancellationToken).ConfigureAwait(false);
            using var document = TryParse(await health.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            var version = document?.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("version", out var v) ? v.GetString() : null;
            return health.IsSuccessStatusCode
                ? new ConnectionTestResult(true, $"Connected. The server and its database are working{(version is null ? "." : $" (version {version}).")}",
                    thumbprint, subject, trusted, version)
                : new ConnectionTestResult(false, "The server answered, but its database is not available. Ask the person who looks after the server.",
                    thumbprint, subject, trusted, version);
        }
        catch (HttpRequestException) when (thumbprint is not null && !trusted)
        {
            return new ConnectionTestResult(false, "The server answered with its own certificate. Check its fingerprint with the person who set up the server, then accept it.",
                thumbprint, subject, false, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return new ConnectionTestResult(false, "The server could not be reached. Check the address, that the server computer is on, and the network.",
                thumbprint, subject, trusted, null);
        }
    }

    public void Dispose() => _client.Dispose();

    private void AddHeaders(HttpRequestMessage request)
    {
        request.Headers.Add("X-Apex-Workstation", Workstation);
        if (TerminalKey is { Length: > 0 } key)
        {
            request.Headers.Add("X-Apex-Terminal-Key", key);
        }

        if (Token is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    private void Report(bool reachable)
    {
        if (reachable != _lastReachable)
        {
            _lastReachable = reachable;
            ReachabilityChanged?.Invoke(this, reachable);
        }
    }

    /// <summary>The exception to throw for a failure to talk to the server, or null when the failure is something else.</summary>
    private static Func<bool, Exception>? Unreachable(Exception ex, CancellationToken cancellationToken)
    {
        if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            return null; // the screen cancelled it
        }

        var notSent = ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError };
        if (ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
        {
            return _ => new ServerUnavailableException(
                "The server's certificate is not the one this computer accepted. Nothing was sent. Ask the person who set up the server.", false, ex);
        }

        if (ex is not (HttpRequestException or OperationCanceledException or IOException))
        {
            return null;
        }

        return changesData => notSent || !changesData
            ? new ServerUnavailableException(
                "The server cannot be reached. Nothing was saved. Check the network and that the server computer is on, then try again.", false, ex)
            : new ServerUnavailableException(
                "The server did not answer in time, so this may or may not have been saved. Try again: a sale or payment is never posted twice.", true, ex);
    }

    private static JsonDocument? TryParse(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

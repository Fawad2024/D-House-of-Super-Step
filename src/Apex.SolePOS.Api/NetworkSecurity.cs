using System.Net;
using Npgsql;

namespace Apex.SolePOS.Api;

/// <summary>
/// Refuses to start the API in an unsafe network setup. Plain HTTP is allowed only on this computer (localhost);
/// anything reachable from the network must be HTTPS. A PostgreSQL server on another computer must be reached over
/// TLS (SSL Mode Require, VerifyCA or VerifyFull), so passwords and data never cross the network in clear text.
/// </summary>
public static class NetworkSecurity
{
    /// <summary>The problems with the configured endpoints and database connection (empty when the setup is safe).</summary>
    public static IReadOnlyList<string> Check(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var problems = new List<string>();
        var networkReachable = false;
        foreach (var url in EndpointUrls(configuration))
        {
            if (!Uri.TryCreate(url.Replace("://*", "://0.0.0.0", StringComparison.Ordinal).Replace("://+", "://0.0.0.0", StringComparison.Ordinal),
                    UriKind.Absolute, out var uri))
            {
                problems.Add($"The address '{url}' is not valid.");
            }
            else if (!IsLoopback(uri.Host))
            {
                networkReachable = true;
                if (uri.Scheme == Uri.UriSchemeHttp)
                {
                    problems.Add($"'{url}' would serve the API over plain HTTP to the network. Use an https:// address with a certificate, or listen on localhost only.");
                }
            }
        }

        // Several computers never share one SQLite file: a server that other computers reach must use PostgreSQL.
        if (networkReachable && !(configuration["Database:Provider"] ?? "Sqlite").Equals("PostgreSql", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("A server that other computers connect to must use PostgreSQL (Database:Provider = PostgreSql). SQLite is only for one computer.");
        }

        if ((configuration["Database:Provider"] ?? "Sqlite").Equals("PostgreSql", StringComparison.OrdinalIgnoreCase)
            && configuration.GetConnectionString("Apex") is { } connectionString)
        {
            problems.AddRange(CheckDatabase(connectionString));
        }

        return problems;
    }

    /// <summary>A PostgreSQL server that is not on this computer must be reached with an encrypted (TLS) connection.</summary>
    public static IReadOnlyList<string> CheckDatabase(string connectionString)
    {
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            return ["The database connection string is not valid."];
        }

        var hosts = (builder.Host ?? "localhost").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(h => h.Split(':')[0]);
        var remote = hosts.Any(h => !IsLoopback(h) && !h.StartsWith('/'));
        return remote && builder.SslMode is not (SslMode.Require or SslMode.VerifyCA or SslMode.VerifyFull)
            ? ["The PostgreSQL server is on another computer but the connection is not encrypted. Add 'SSL Mode=VerifyFull' (or Require) to the connection string."]
            : [];
    }

    private static IEnumerable<string> EndpointUrls(IConfiguration configuration)
    {
        foreach (var endpoint in configuration.GetSection("Kestrel:Endpoints").GetChildren())
        {
            if (endpoint["Url"] is { Length: > 0 } url)
            {
                yield return url;
            }
        }

        // --urls, ASPNETCORE_URLS and the "urls" setting.
        foreach (var url in (configuration["urls"] ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            yield return url;
        }
    }

    private static bool IsLoopback(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
}

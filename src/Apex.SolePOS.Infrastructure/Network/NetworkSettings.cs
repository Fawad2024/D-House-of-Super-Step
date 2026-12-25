using System.Text.Json;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Infrastructure.Network;

public enum DeploymentMode
{
    /// <summary>One computer with its own SQLite database (the default).</summary>
    Standalone = 0,

    /// <summary>This computer works through the shop's server (API and central PostgreSQL database).</summary>
    Network = 1,
}

/// <param name="ServerAddress">The API's https address, e.g. https://shop-server:5443.</param>
/// <param name="CertificateThumbprint">
/// SHA-256 of the server certificate the owner accepted when the certificate is not issued by a trusted authority (a
/// shop's own certificate). Null means the normal Windows certificate check.
/// </param>
public sealed record NetworkSettings(DeploymentMode Mode, Uri? ServerAddress, string? CertificateThumbprint)
{
    public static NetworkSettings Standalone { get; } = new(DeploymentMode.Standalone, null, null);

    public bool IsNetwork => Mode == DeploymentMode.Network && ServerAddress is not null;

    /// <summary>
    /// <c>Installation:Role</c> in <c>installation.json</c>, written by the installer (Standalone, Client or Server):
    /// true when this computer is meant to work with the shop server.
    /// </summary>
    public static bool IsCounterRole(string? role) =>
        "Client".Equals(role, StringComparison.OrdinalIgnoreCase) || "Server".Equals(role, StringComparison.OrdinalIgnoreCase);

    /// <summary>The server address typed by a person, checked: https (plain http only for this computer itself).</summary>
    public static Uri ParseAddress(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            throw new AppValidationException("Type the server address, for example https://shop-server:5443.");
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "https://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(uri.Query) || uri.UserInfo.Length > 0)
        {
            throw new AppValidationException("The server address is not valid. Type it like https://shop-server:5443.");
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
        {
            throw new AppValidationException("The server must be reached with https:// so that passwords and sales cannot be read on the network.");
        }

        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
    }
}

/// <summary>
/// Keeps how this computer is deployed in <c>network.json</c> in the data folder (shared by every Windows user of the
/// PC). The computer key given at registration is stored encrypted for this computer (Windows DPAPI). No database
/// address, user name or password is ever stored here: in network mode only the server holds those.
/// </summary>
public sealed class NetworkSettingsStore(string dataRoot, ISecretProtector protector)
{
    public const string FileName = "network.json";

    private sealed record Stored(DeploymentMode Mode, string? ServerAddress, string? CertificateThumbprint, string? ProtectedTerminalKey);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private string FilePath => Path.Combine(dataRoot, FileName);

    public NetworkSettings Load()
    {
        var stored = Read();
        if (stored is null || stored.Mode != DeploymentMode.Network || !Uri.TryCreate(stored.ServerAddress, UriKind.Absolute, out var address))
        {
            return NetworkSettings.Standalone;
        }

        return new NetworkSettings(DeploymentMode.Network, address, stored.CertificateThumbprint);
    }

    /// <summary>This computer's key from its registration, or null when it is not registered with the server.</summary>
    public string? LoadTerminalKey()
    {
        var stored = Read();
        return stored?.ProtectedTerminalKey is { Length: > 0 } secret ? protector.Unprotect(secret) : null;
    }

    public void Save(NetworkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var previous = Read();
        // A different server means a different registration: the old key is not kept.
        var key = previous is not null && settings.ServerAddress is not null && previous.ServerAddress == settings.ServerAddress.ToString()
            ? previous.ProtectedTerminalKey
            : null;
        Write(new Stored(settings.Mode, settings.ServerAddress?.ToString(), settings.CertificateThumbprint, key));
    }

    public void SaveTerminalKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var stored = Read() ?? new Stored(DeploymentMode.Standalone, null, null, null);
        Write(stored with { ProtectedTerminalKey = protector.Protect(key) });
    }

    private Stored? Read()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Write(Stored stored)
    {
        Directory.CreateDirectory(dataRoot);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(stored, Indented));
        File.Move(temporary, FilePath, overwrite: true);
    }
}

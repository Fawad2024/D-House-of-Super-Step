using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;

namespace Apex.SolePOS.LicenseGenerator;

/// <summary>
/// Describes and signs a program update with the update key (ECDSA P-256, SHA-256). Like the licence signer, this exists
/// only in the developer's tool; the POS program can only verify.
/// </summary>
public static partial class UpdateSigner
{
    public const string Issuer = "Apex Integrated Services (Pvt.) Ltd.";

    /// <summary>The manifest of a finished setup file: size and checksum are read from the file itself.</summary>
    public static UpdateManifest Describe(string packagePath, string brandId, string version, string minimumVersion, DateOnly releasedOn,
        string? packageUrl, IReadOnlyList<string> migrations, IReadOnlyList<string> notes)
    {
        using var package = File.OpenRead(packagePath);
        return new UpdateManifest(UpdateManifest.CurrentFormat, UpdateManifest.UpdateKind, ProductInfo.EngineName, brandId, version, releasedOn, minimumVersion,
            Path.GetFileName(packagePath), packageUrl, package.Length, Convert.ToHexStringLower(SHA256.HashData(package)), migrations, notes, Issuer);
    }

    public static SignedUpdate Sign(UpdateManifest manifest, string keyId, ECDsa privateKey)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(privateKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        var problems = manifest.Problems();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException("The update is not valid: " + string.Join(" ", problems));
        }

        var payload = manifest.ToPayload();
        return new SignedUpdate(UpdateManifest.CurrentFormat, keyId, Convert.ToBase64String(payload),
            Convert.ToBase64String(privateKey.SignData(payload, HashAlgorithmName.SHA256)));
    }

    /// <summary>The database steps of a version, read from the file names of its SQLite Migrations folder.</summary>
    public static IReadOnlyList<string> ReadMigrations(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*.cs").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => MigrationName().IsMatch(n)).Order(StringComparer.Ordinal)];

    [GeneratedRegex(@"^\d{14}_\w+$", RegexOptions.CultureInvariant)]
    private static partial Regex MigrationName();
}

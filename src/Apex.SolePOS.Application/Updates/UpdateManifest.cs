using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Application.Updates;

/// <summary>
/// What a program update is, exactly as signed by the developer: for which brand, which version, the setup file's size
/// and SHA-256, what is new, and which databases it can take over.
/// </summary>
/// <param name="MinimumVersion">The oldest installed version that can update directly.</param>
/// <param name="PackageUrl">Where the setup file is downloaded from (https); null when it is only handed over as a file.</param>
/// <param name="Migrations">Every database step the new version knows. A database with a step that is not listed is refused.</param>
public sealed partial record UpdateManifest(
    int Format,
    string Kind,
    string Engine,
    string BrandId,
    string Version,
    DateOnly ReleasedOn,
    string MinimumVersion,
    string PackageFile,
    string? PackageUrl,
    long PackageSize,
    string PackageSha256,
    IReadOnlyList<string> Migrations,
    IReadOnlyList<string> Notes,
    string Issuer)
{
    public const int CurrentFormat = 1;

    /// <summary>Written into every manifest, so nothing else signed by the developer can be passed off as an update.</summary>
    public const string UpdateKind = "apex-solepos-update";

    public const long MaxPackageSize = 1024L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>The rules every manifest must meet (checked when signed and again when read).</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        void Check(bool good, string problem)
        {
            if (!good)
            {
                problems.Add(problem);
            }
        }

        Check(Format == CurrentFormat, $"Update format {Format} is not supported by this version.");
        Check(Kind == UpdateKind, "The file is not a program update.");
        Check(Engine == ProductInfo.EngineName, "The update is for another program.");
        Check(!string.IsNullOrWhiteSpace(BrandId), "The brand is missing.");
        Check(ParseVersion(Version) is not null, "The version must look like 1.2.3.");
        Check(ParseVersion(MinimumVersion) is not null, "The oldest supported version must look like 1.2.3.");
        Check(PackageFile is not null && SafeFileName().IsMatch(PackageFile), "The setup file name is not allowed.");
        Check(PackageUrl is null || (Uri.TryCreate(PackageUrl, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps),
            "The download address must be https.");
        Check(PackageSize is > 0 and <= MaxPackageSize, "The size of the setup file is not valid.");
        Check(PackageSha256 is not null && Sha256Text().IsMatch(PackageSha256), "The checksum is not valid.");
        Check(Migrations is { Count: > 0 } && Migrations.All(m => !string.IsNullOrWhiteSpace(m)), "The list of database steps is missing.");
        Check(Notes is { Count: > 0 } && Notes.All(n => !string.IsNullOrWhiteSpace(n)), "The release notes are missing.");
        Check(!string.IsNullOrWhiteSpace(Issuer), "The issuer is missing.");
        return problems;
    }

    public static Version? ParseVersion(string? text) =>
        text is not null && VersionText().IsMatch(text) && System.Version.TryParse(text, out var version) ? version : null;

    /// <summary>The bytes that are signed.</summary>
    public byte[] ToPayload() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    internal static UpdateManifest? FromPayload(byte[] payload) => JsonSerializer.Deserialize<UpdateManifest>(payload, Json);

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionText();

    // A plain name: no folders, no "..", no device or stream names.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_\-]*(\.[A-Za-z0-9_\-]+)*\.exe\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeFileName();

    [GeneratedRegex(@"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Text();
}

/// <summary>The update file (<c>.apexupdate</c>): the manifest's exact bytes and their ECDSA P-256 / SHA-256 signature, as JSON text.</summary>
public sealed record SignedUpdate(int Format, string KeyId, string Payload, string Signature)
{
    public const string Extension = ".apexupdate";
    public const int MaxLength = 256 * 1024;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };

    public string ToText() => JsonSerializer.Serialize(this, Json) + Environment.NewLine;

    public static SignedUpdate? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength)
        {
            return null;
        }

        try
        {
            var file = JsonSerializer.Deserialize<SignedUpdate>(text.Trim('\uFEFF', ' ', '\r', '\n', '\t'), Json);
            return file is { Format: >= 1 } && !string.IsNullOrWhiteSpace(file.KeyId) && !string.IsNullOrWhiteSpace(file.Payload)
                   && !string.IsNullOrWhiteSpace(file.Signature)
                ? file
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// The public keys program updates are checked with (ECDSA P-256), by key ID. They are separate from the licence keys, so
/// a licence key can never sign a program. The private key stays offline with the developer
/// (<c>apex-license new-key --key-id apex-updates-2026-1</c>); it is never in this repository or in the program.
/// Without any listed key the program refuses every update and says so.
/// </summary>
public static class UpdatePublicKeys
{
    public const string Updates2026Id = "apex-updates-2026-2";

    private const string Updates2026 = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEVjATvA3HcvNWYgO6sTCS2QPRThhr
        nvdMu+v905vAZs6oB16sPP3QczwST/9HobYlxcaSfowjWJ8rdfdSsp2GZA==
        -----END PUBLIC KEY-----
        """;

    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Updates2026Id] = Updates2026,
    };
}

/// <summary>The result of reading an update file: the manifest, or why it is refused.</summary>
public sealed record UpdateVerification(UpdateManifest? Manifest, string? Problem);

/// <summary>Checks the signature of an update file before anything in it is believed.</summary>
public sealed class UpdateVerifier(IReadOnlyDictionary<string, string> publicKeys)
{
    public const string TamperedMessage =
        "This update was changed or does not come from Apex Integrated Services. It was not installed. Ask support for a new file.";

    public static UpdateVerifier Production { get; } = new(UpdatePublicKeys.All);

    /// <summary>False while the program was built without an update key: then no update can be accepted at all.</summary>
    public bool IsSetUp => publicKeys.Count > 0;

    public UpdateVerification Verify(string? text)
    {
        if (SignedUpdate.TryParse(text) is not { } file)
        {
            return Refused("This is not an update file. Choose the .apexupdate file you received from support.");
        }

        if (file.Format != UpdateManifest.CurrentFormat)
        {
            return Refused("This update needs a newer version of the program first. Ask support for help.");
        }

        if (!publicKeys.TryGetValue(file.KeyId, out var publicKey))
        {
            return Refused(TamperedMessage);
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(file.Payload);
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKey);
            if (!key.VerifyData(payload, Convert.FromBase64String(file.Signature), HashAlgorithmName.SHA256))
            {
                return Refused(TamperedMessage);
            }
        }
        catch (FormatException)
        {
            return Refused(TamperedMessage);
        }

        try
        {
            return UpdateManifest.FromPayload(payload) is not { } manifest ? Refused(TamperedMessage)
                : manifest.Problems() is [var problem, ..] ? Refused("This update cannot be used: " + problem)
                : new UpdateVerification(manifest, null);
        }
        catch (JsonException)
        {
            return Refused("This update needs a newer version of the program first. Ask support for help.");
        }
    }

    private static UpdateVerification Refused(string problem) => new(null, problem);
}

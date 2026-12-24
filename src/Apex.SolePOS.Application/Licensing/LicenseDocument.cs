using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.SystemData;

namespace Apex.SolePOS.Application.Licensing;

/// <summary>Optional parts of the program a licence switches on.</summary>
public static class LicenseFeatures
{
    /// <summary>Billing counters working through a shop server (network mode).</summary>
    public const string Network = "network";

    /// <summary>More than one branch (prepared; branches are not added yet).</summary>
    public const string MultiBranch = "multi-branch";

    /// <summary>The optional FBR (Pakistan) integration.</summary>
    public const string Fbr = "fbr";

    public static IReadOnlyDictionary<string, string> Descriptions { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Network] = "Several billing counters with a shop server",
        [MultiBranch] = "Several branches",
        [Fbr] = "FBR integration",
    };
}

/// <summary>
/// What a licence says, exactly as signed by Apex Integrated Services. It names the registered customer and the
/// installation it is for (a random ID made by the program at setup, not a hardware fingerprint), so restoring a
/// backup on a replacement computer keeps the licence valid; a fresh installation needs a replacement licence
/// (<see cref="Replaces"/>).
/// </summary>
public sealed record LicenseDocument(
    int Format,
    string LicenseId,
    string Customer,
    Guid InstallationId,
    LicenseType Type,
    LicenseScope Scope,
    DateOnly IssuedOn,
    DateOnly ActivatesOn,
    DateOnly? ExpiresOn,
    int GraceDays,
    int MaxTerminals,
    int MaxBranches,
    IReadOnlyList<string> Features,
    string? Replaces,
    string Issuer)
{
    public const int CurrentFormat = 1;
    public const int MaxTrialDays = 90;

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public bool HasFeature(string feature) => Features.Contains(feature, StringComparer.Ordinal);

    /// <summary>The rules every licence must meet (checked when issued and again when read).</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (Format != CurrentFormat)
        {
            problems.Add($"Licence format {Format} is not supported by this version.");
        }

        if (string.IsNullOrWhiteSpace(LicenseId) || LicenseId.Length > Domain.SystemData.License.KeyMaxLength)
        {
            problems.Add("The licence ID is missing.");
        }

        if (string.IsNullOrWhiteSpace(Customer) || Customer.Length > Domain.SystemData.License.LicenseeMaxLength)
        {
            problems.Add("The registered customer is missing.");
        }

        if (InstallationId == Guid.Empty)
        {
            problems.Add("The installation ID is missing.");
        }

        if (!Enum.IsDefined(Type) || !Enum.IsDefined(Scope))
        {
            problems.Add("The licence type or scope is unknown.");
        }

        if (ActivatesOn < IssuedOn)
        {
            problems.Add("The activation date is before the issue date.");
        }

        switch (Type)
        {
            case LicenseType.Perpetual when ExpiresOn is not null:
                problems.Add("A perpetual licence has no expiry date.");
                break;
            case LicenseType.Annual or LicenseType.Trial when ExpiresOn is null:
                problems.Add("An annual or trial licence needs an expiry date.");
                break;
            case LicenseType.Trial when ExpiresOn is { } end && end.DayNumber - ActivatesOn.DayNumber > MaxTrialDays:
                problems.Add($"A trial runs for at most {MaxTrialDays} days.");
                break;
        }

        if (ExpiresOn is { } expires && expires < ActivatesOn)
        {
            problems.Add("The expiry date is before the activation date.");
        }

        if (GraceDays is < 0 or > 90)
        {
            problems.Add("The grace period is 0 to 90 days.");
        }

        if (MaxTerminals < 1 || MaxBranches < 1)
        {
            problems.Add("A licence allows at least one computer and one branch.");
        }

        if (Scope == LicenseScope.SinglePc && (MaxTerminals != 1 || MaxBranches != 1))
        {
            problems.Add("A single-PC licence is for one computer and one branch.");
        }

        if (Scope == LicenseScope.MultipleTerminals && MaxBranches != 1)
        {
            problems.Add("A multiple-terminal licence is for one branch.");
        }

        if (Features is null || Features.Any(f => !LicenseFeatures.Descriptions.ContainsKey(f)))
        {
            problems.Add("The licence names a feature this version does not know.");
        }

        if (string.IsNullOrWhiteSpace(Issuer))
        {
            problems.Add("The issuer is missing.");
        }

        return problems;
    }

    /// <summary>The bytes that are signed: the document as compact JSON.</summary>
    public byte[] ToPayload() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    internal static LicenseDocument? FromPayload(byte[] payload) => JsonSerializer.Deserialize<LicenseDocument>(payload, Json);
}

/// <summary>
/// The licence file (<c>.apexlic</c>): the document's exact bytes and their signature, as JSON text. The signature
/// (ECDSA P-256, SHA-256) covers the bytes, so changing any character of the licence makes it invalid.
/// </summary>
public sealed record LicenseFile(int Format, string KeyId, string Payload, string Signature)
{
    public const string Extension = ".apexlic";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public string ToText() => JsonSerializer.Serialize(this, Json) + Environment.NewLine;

    public static LicenseFile? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > Domain.SystemData.License.DocumentMaxLength)
        {
            return null;
        }

        try
        {
            var file = JsonSerializer.Deserialize<LicenseFile>(text.Trim('\uFEFF', ' ', '\r', '\n', '\t'), Json);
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
/// The request a shop sends to Apex Integrated Services to get a licence (offline: copied and sent by WhatsApp or
/// e-mail by a person). It holds only what is shown on the screen next to it; nothing is sent by the program.
/// </summary>
public sealed record ActivationRequest(Guid InstallationId, string Shop, string Computer, string Engine, string Version, DateOnly Date)
{
    public const string Prefix = "APEXREQ1-";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    public string ToCode() => Prefix + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this, Json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static ActivationRequest? TryParse(string code)
    {
        var text = code?.Trim() ?? string.Empty;
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var body = text[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            body = body.PadRight(body.Length + ((4 - (body.Length % 4)) % 4), '=');
            var request = JsonSerializer.Deserialize<ActivationRequest>(Encoding.UTF8.GetString(Convert.FromBase64String(body)), Json);
            return request is { InstallationId: var id } && id != Guid.Empty ? request : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    public static ActivationRequest For(Guid installationId, string shop, string computer, DateOnly date) =>
        new(installationId, shop, computer, ProductInfo.EngineName, ProductInfo.Version, date);
}

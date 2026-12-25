using System.Text.Json;
using System.Text.Json.Serialization;

namespace Apex.SolePOS.Application.Common;

/// <summary>Whether this build checks licences, and why not when it does not.</summary>
public sealed record BrandLicensing(bool Required, string? Reason);

/// <summary>The installer of this brand: its fixed AppId (upgrades), file name, pictures and the background colour of its logo.</summary>
public sealed record BrandInstaller(string AppId, string FileName, string? Images, string? LogoBackground = null);

/// <summary>Where this brand's signed update manifest is published (https). Without it, updates are installed from a file.</summary>
public sealed record BrandUpdates(string ManifestUrl);

/// <summary>
/// The customer this build is branded for (a brand pack under <c>Brands/</c>, chosen at build time with
/// <c>-p:ApexBrand=…</c> and embedded as <c>brand.json</c>). The engine itself names no customer: names, the
/// default address, the logo and whether licensing applies all come from here. The developer's details are fixed in
/// <see cref="ProductInfo"/> and always shown.
/// </summary>
public sealed record BrandInfo(
    string Id,
    string ApplicationName,
    string BusinessName,
    string BusinessAddress,
    string LogoDescription,
    BrandInstaller Installer,
    BrandLicensing Licensing,
    BrandUpdates? Updates = null)
{
    public const string ResourceName = "Apex.SolePOS.Brand.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly Lazy<BrandInfo> Embedded = new(() =>
    {
        using var stream = typeof(BrandInfo).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The brand pack (brand.json) is missing from the build.");
        return Parse(stream);
    });

    /// <summary>The brand this program was built for.</summary>
    public static BrandInfo Current => Embedded.Value;

    /// <summary>Reads and checks a brand.json (also used by the tests for every pack under Brands/).</summary>
    public static BrandInfo Parse(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var brand = JsonSerializer.Deserialize<BrandInfo>(json, Options) ?? throw new InvalidOperationException("brand.json is empty.");
        Require(brand.Id, "id");
        Require(brand.ApplicationName, "applicationName");
        Require(brand.BusinessName, "businessName");
        Require(brand.BusinessAddress, "businessAddress");
        Require(brand.LogoDescription, "logoDescription");
        if (brand.Installer is null || !Guid.TryParse(brand.Installer.AppId?.Trim('{', '}'), out _) || string.IsNullOrWhiteSpace(brand.Installer.FileName))
        {
            throw new InvalidOperationException("brand.json: installer.appId must be a GUID and installer.fileName is required.");
        }

        if (brand.Licensing is null || (!brand.Licensing.Required && string.IsNullOrWhiteSpace(brand.Licensing.Reason)))
        {
            throw new InvalidOperationException("brand.json: licensing is required, and a brand without licensing must say why (licensing.reason).");
        }

        if (brand.Updates is { } updates && !(Uri.TryCreate(updates.ManifestUrl, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("brand.json: updates.manifestUrl must be an https address.");
        }

        return brand;
    }

    private static void Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"brand.json: {name} is required.");
        }
    }
}

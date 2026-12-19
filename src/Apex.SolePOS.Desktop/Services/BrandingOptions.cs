using Microsoft.Extensions.Configuration;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Customer branding from appsettings.json. The business name and address entered during first-run setup
/// (stored in the database) take precedence; these values are the defaults offered at setup.
/// </summary>
public sealed class BrandingOptions
{
    public const string LogoResourceUri = "pack://application:,,,/Assets/d-house-of-super-steps-logo.jpg";

    public string ApplicationName { get; init; } = "Apex SolePOS";
    public string DefaultBusinessName { get; init; } = string.Empty;
    public string DefaultBusinessAddress { get; init; } = string.Empty;

    public static BrandingOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Branding");
        return new BrandingOptions
        {
            ApplicationName = string.IsNullOrWhiteSpace(section["ApplicationName"]) ? "Apex SolePOS" : section["ApplicationName"]!,
            DefaultBusinessName = section["DefaultBusinessName"] ?? string.Empty,
            DefaultBusinessAddress = section["DefaultBusinessAddress"] ?? string.Empty,
        };
    }
}

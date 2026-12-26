using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// The customer branding of this build, from its brand pack (<see cref="BrandInfo"/>). The business name and address
/// entered during first-run setup (stored in the database) take precedence; these values are the defaults offered at
/// setup and shown before it.
/// </summary>
public sealed class BrandingOptions
{
    public const string LogoResourceUri = "pack://application:,,,/Assets/brand-logo.jpg";

    public string ApplicationName { get; init; } = ProductInfo.EngineName;
    public string DefaultBusinessName { get; init; } = string.Empty;
    public string DefaultBusinessAddress { get; init; } = string.Empty;

    /// <summary>The start of invoice numbers offered at setup.</summary>
    public string DefaultInvoicePrefix { get; init; } = Domain.Settings.BusinessProfile.DefaultInvoicePrefix;

    /// <summary>What screen readers say for the logo, from the brand pack.</summary>
    public string LogoDescription { get; init; } = "Shop logo";

    public static BrandingOptions From(BrandInfo brand)
    {
        ArgumentNullException.ThrowIfNull(brand);
        return new BrandingOptions
        {
            ApplicationName = brand.ApplicationName,
            DefaultBusinessName = brand.BusinessName,
            DefaultBusinessAddress = brand.BusinessAddress,
            DefaultInvoicePrefix = brand.InvoicePrefix ?? Domain.Settings.BusinessProfile.DefaultInvoicePrefix,
            LogoDescription = brand.LogoDescription,
        };
    }
}

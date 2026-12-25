using System.Reflection;

namespace Apex.SolePOS.Application.Common;

/// <summary>Fixed identity of the software engine and its developer.</summary>
public static class ProductInfo
{
    public const string EngineName = "Apex SolePOS";
    public const string DeveloperName = "Apex Integrated Services (Pvt.) Ltd.";
    public const string DeveloperWhatsApp = "0371 2218055";
    public const string DeveloperWhatsAppInternational = "+92 371 2218055";
    public const string DeveloperWhatsAppUrl = "https://wa.me/923712218055";

    /// <summary>The optional prepared message for support. It names the program only, never the shop's data.</summary>
    public static string SupportMessage(string applicationName) => $"Hello Apex Support, I need assistance with {applicationName}.";

    /// <summary>The official WhatsApp link, with the prepared message when the person wants it (WhatsApp shows it, unsent).</summary>
    public static Uri SupportLink(string? message) =>
        new(string.IsNullOrWhiteSpace(message) ? DeveloperWhatsAppUrl : DeveloperWhatsAppUrl + "?text=" + Uri.EscapeDataString(message));

    public static string Version { get; } =
        typeof(ProductInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(ProductInfo).Assembly.GetName().Version?.ToString(3)
        ?? "1.0.0";
}

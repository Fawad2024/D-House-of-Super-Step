using System.Text.RegularExpressions;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Settings;

/// <summary>How the shop is registered with FBR (decides which tax numbers are required on receipts).</summary>
public enum TaxRegistrationStatus
{
    NotRegistered = 0,

    /// <summary>Has a National Tax Number (income tax) only.</summary>
    IncomeTax = 1,

    /// <summary>Registered for sales tax: has an NTN and a Sales Tax Registration Number (STRN).</summary>
    SalesTax = 2,
}

/// <summary>The editable business details, validated together by <see cref="BusinessProfile.Validate"/>.</summary>
public sealed record BusinessDetails(
    string BusinessName,
    string BranchName,
    string Address,
    string? Phone = null,
    string? WhatsApp = null,
    string? Email = null,
    TaxRegistrationStatus TaxStatus = TaxRegistrationStatus.NotRegistered,
    string? TaxNumber = null,
    string? SalesTaxNumber = null,
    string? ExchangePolicy = null,
    string? ReceiptFooter = null,
    int FinancialYearStartMonth = BusinessProfile.DefaultFinancialYearStartMonth,
    string InvoicePrefix = BusinessProfile.DefaultInvoicePrefix);

/// <summary>
/// Validation rules for the business details entered in setup and Settings. The details are stored in two records:
/// <c>Organization</c> (the business: name, tax registration, financial year) and <c>Branch</c> (the shop location:
/// contact details, invoice prefix, receipt texts). Shop contact details belong to the shop; the developer's support
/// contact is kept separately in <c>ProductInfo</c> and never stored here.
/// </summary>
public static partial class BusinessProfile
{
    public const int NameMaxLength = 150;
    public const int BranchNameMaxLength = 100;
    public const string DefaultBranchName = "Main Branch";
    public const int AddressMaxLength = 300;
    public const int PhoneMaxLength = 30;
    public const int EmailMaxLength = 150;
    public const int TaxNumberMaxLength = 50;
    public const int ReceiptFooterMaxLength = 500;
    public const int ExchangePolicyMaxLength = 500;
    public const int InvoicePrefixMaxLength = 10;
    public const string DefaultInvoicePrefix = "DH-";

    /// <summary>Pakistan's financial year starts on 1 July.</summary>
    public const int DefaultFinancialYearStartMonth = 7;

    /// <summary>Checks every field and returns the details in their stored form (trimmed, empty values as null).</summary>
    public static BusinessDetails Validate(BusinessDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (!Enum.IsDefined(details.TaxStatus))
        {
            throw new DomainException("Choose a tax registration status.");
        }

        var taxNumber = Check.Optional(details.TaxNumber, TaxNumberMaxLength, "NTN");
        var salesTaxNumber = Check.Optional(details.SalesTaxNumber, TaxNumberMaxLength, "STRN");
        if (details.TaxStatus != TaxRegistrationStatus.NotRegistered && taxNumber is null)
        {
            throw new DomainException("Enter the NTN, or set the tax registration status to 'Not registered'.");
        }

        if (details.TaxStatus == TaxRegistrationStatus.SalesTax && salesTaxNumber is null)
        {
            throw new DomainException("Enter the STRN (sales tax registration number) for a sales-tax registered business.");
        }

        if (details.FinancialYearStartMonth is < 1 or > 12)
        {
            throw new DomainException("The financial year must start in a month from January to December.");
        }

        return new BusinessDetails(
            Check.Required(details.BusinessName, NameMaxLength, "Business name"),
            Check.Required(details.BranchName, BranchNameMaxLength, "Branch name"),
            Check.Required(details.Address, AddressMaxLength, "Business address"),
            PhoneNumber(details.Phone, "shop telephone number"),
            PhoneNumber(details.WhatsApp, "shop WhatsApp number"),
            EmailAddress(details.Email),
            details.TaxStatus,
            taxNumber,
            details.TaxStatus == TaxRegistrationStatus.SalesTax ? salesTaxNumber : null,
            Check.Optional(details.ExchangePolicy, ExchangePolicyMaxLength, "Exchange policy"),
            Check.Optional(details.ReceiptFooter, ReceiptFooterMaxLength, "Receipt footer"),
            details.FinancialYearStartMonth,
            CheckInvoicePrefix(details.InvoicePrefix) is { } error ? throw new DomainException(error) : details.InvoicePrefix.Trim().ToUpperInvariant());
    }

    /// <summary>Null when the prefix is acceptable (1–10 letters, digits or '-'), otherwise a message for the user.</summary>
    public static string? CheckInvoicePrefix(string? prefix)
    {
        var value = prefix?.Trim() ?? string.Empty;
        return value.Length is 0 or > InvoicePrefixMaxLength || !InvoicePrefixPattern().IsMatch(value)
            ? $"Use 1-{InvoicePrefixMaxLength} letters, digits or '-' for the invoice prefix, e.g. INV-."
            : null;
    }

    /// <summary>Null when the phone number is acceptable (digits with optional +, spaces, '-' or brackets).</summary>
    public static string? CheckPhone(string? phone, string field)
    {
        var value = phone?.Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            return null;
        }

        var digits = value.Count(char.IsAsciiDigit);
        return value.Length > PhoneMaxLength || digits is < 7 or > 15 || !PhonePattern().IsMatch(value)
            ? $"Enter the {field} with 7-15 digits, for example 081 2345678 or +92 300 1234567."
            : null;
    }

    /// <summary>Null when the e-mail address is acceptable (or empty).</summary>
    public static string? CheckEmail(string? email)
    {
        var value = email?.Trim() ?? string.Empty;
        return value.Length == 0 || (value.Length <= EmailMaxLength && EmailPattern().IsMatch(value))
            ? null
            : "Enter a valid e-mail address, for example shop@example.com.";
    }

    private static string? PhoneNumber(string? value, string field) =>
        CheckPhone(value, field) is { } error ? throw new DomainException(error) : Normalize(value);

    private static string? EmailAddress(string? value) =>
        CheckEmail(value) is { } error ? throw new DomainException(error) : Normalize(value);

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^[A-Za-z0-9-]+$")]
    private static partial Regex InvoicePrefixPattern();

    [GeneratedRegex(@"^\+?[0-9][0-9 ()-]*$")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();
}

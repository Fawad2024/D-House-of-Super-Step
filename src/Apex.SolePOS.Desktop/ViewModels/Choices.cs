using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Hardware.Printing;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>An item of a drop-down list: the stored value and the text shown.</summary>
public sealed record Choice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>The drop-down lists shared by setup, Settings and Backup.</summary>
public static class Choices
{
    public static IReadOnlyList<Choice<TaxRegistrationStatus>> TaxStatuses { get; } =
    [
        new(TaxRegistrationStatus.NotRegistered, "Not registered for tax"),
        new(TaxRegistrationStatus.IncomeTax, "Registered for income tax (NTN)"),
        new(TaxRegistrationStatus.SalesTax, "Registered for sales tax (NTN and STRN)"),
    ];

    /// <summary>Financial years by starting month, e.g. "July – June". Pakistan's standard year starts in July.</summary>
    public static IReadOnlyList<Choice<int>> FinancialYears { get; } = Enumerable.Range(1, 12)
        .Select(m => new Choice<int>(m,
            $"{CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m)} – {CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m == 1 ? 12 : m - 1)}" +
            (m == BusinessProfile.DefaultFinancialYearStartMonth ? " (Pakistan standard)" : string.Empty)))
        .ToList();

    /// <summary>Backup times every half hour.</summary>
    public static IReadOnlyList<Choice<TimeOnly>> BackupTimes { get; } = Enumerable.Range(0, 48)
        .Select(i => new TimeOnly(i / 2, i % 2 * 30))
        .Select(t => new Choice<TimeOnly>(t, t.ToString("hh:mm tt", CultureInfo.InvariantCulture)))
        .ToList();

    public static IReadOnlyList<Choice<int>> BackupRetention { get; } =
    [
        new(7, "Keep the latest 7 backups"),
        new(14, "Keep the latest 14 backups"),
        new(30, "Keep the latest 30 backups"),
        new(60, "Keep the latest 60 backups"),
        new(90, "Keep the latest 90 backups"),
        new(365, "Keep the latest 365 backups"),
        new(0, "Keep all backups"),
    ];

    public static Choice<T> Find<T>(IReadOnlyList<Choice<T>> list, T value) =>
        list.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value)) ?? list[0];

    /// <summary>"None" followed by the printers installed in Windows; a saved printer that is missing stays listed.</summary>
    public static List<Choice<string?>> Printers(IEnumerable<InstalledPrinter> installed, params string?[] saved)
    {
        var list = new List<Choice<string?>> { new(null, "None") };
        list.AddRange(installed.Select(p => new Choice<string?>(p.Name, p.IsDefault ? $"{p.Name} (Windows default)" : p.Name)));
        foreach (var name in saved.Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            if (!list.Any(c => string.Equals(c.Value, name, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(new Choice<string?>(name, $"{name} (not found)"));
            }
        }

        return list;
    }
}

/// <summary>Reading money typed by the user: digits with optional thousands separators and up to 2 decimals.</summary>
public static class AmountText
{
    public static bool TryParse(string? text, out decimal amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true; // empty means zero
        }

        var cleaned = text.Trim().Replace("Rs", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("PKR", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        return decimal.TryParse(cleaned, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    /// <summary>The amount, or 0 when the text is not a valid amount (the field shows its own validation message).</summary>
    public static decimal ParseOrZero(string? text) => TryParse(text, out var amount) ? amount : 0m;

    /// <summary>An amount as shown to the user: thousands separators and always two decimals (25,000.50).</summary>
    public static string Format(decimal amount) => amount.ToString("#,0.00", CultureInfo.InvariantCulture);

    /// <summary>Validation for an amount field (0 to 999,999,999.99, at most 2 decimal places).</summary>
    public static ValidationResult? Validate(string? value, ValidationContext context)
    {
        if (!TryParse(value, out var amount))
        {
            return new ValidationResult("Enter an amount in rupees, for example 25000 or 25,000.50.");
        }

        if (amount > OpeningBalance.MaxAmount)
        {
            return new ValidationResult("This amount is too large.");
        }

        return decimal.Round(amount, 2) != amount ? new ValidationResult("Use at most 2 digits after the decimal point.") : ValidationResult.Success;
    }
}

/// <summary>Validation of shop contact fields with the same rules as the business profile.</summary>
public static class ContactRules
{
    public static ValidationResult? Phone(string? value, ValidationContext context) =>
        BusinessProfile.CheckPhone(value, "shop telephone number") is { } error ? new ValidationResult(error) : ValidationResult.Success;

    public static ValidationResult? WhatsApp(string? value, ValidationContext context) =>
        BusinessProfile.CheckPhone(value, "shop WhatsApp number") is { } error ? new ValidationResult(error) : ValidationResult.Success;

    public static ValidationResult? Email(string? value, ValidationContext context) =>
        BusinessProfile.CheckEmail(value) is { } error ? new ValidationResult(error) : ValidationResult.Success;

    public static ValidationResult? InvoicePrefix(string? value, ValidationContext context) =>
        BusinessProfile.CheckInvoicePrefix(value) is { } error ? new ValidationResult(error) : ValidationResult.Success;

    public static ValidationResult? BackupFolder(string? value, ValidationContext context) =>
        string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)
            ? new ValidationResult("Choose a full folder path, for example E:\\Backups.")
            : ValidationResult.Success;
}

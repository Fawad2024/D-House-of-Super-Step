using System.Globalization;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Application.Sales;

/// <summary>Arithmetic of the till screen that the cashier types (discounts as amounts or percentages, cash received).</summary>
public static class TillMath
{
    /// <summary>
    /// Reads a discount typed as an amount ("500") or a percentage ("10%") of <paramref name="of"/>. Empty is no discount.
    /// Returns null (with a message) when the text is not a valid discount.
    /// </summary>
    public static decimal? Discount(string? text, decimal of, out string? error)
    {
        error = null;
        var typed = (text ?? string.Empty).Trim().Replace(",", string.Empty, StringComparison.Ordinal);
        if (typed.Length == 0)
        {
            return 0m;
        }

        var percent = typed.EndsWith('%');
        if (!decimal.TryParse(percent ? typed[..^1].Trim() : typed, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            error = "Type the discount as an amount (500) or a percentage (10%).";
            return null;
        }

        if (percent && value > 100)
        {
            error = "A discount cannot be more than 100%.";
            return null;
        }

        var amount = percent ? Money.Round(of * value / 100) : value;
        if (decimal.Round(amount, 2) != amount)
        {
            error = "A discount can have at most 2 decimal places.";
            return null;
        }

        if (amount > of)
        {
            error = "The discount cannot be more than the price.";
            return null;
        }

        return amount;
    }

    /// <summary>Reads an amount of money typed by the cashier; null when empty or not a valid amount.</summary>
    public static decimal? Amount(string? text) =>
        decimal.TryParse((text ?? string.Empty).Trim().Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture,
            out var value) && value >= 0 && decimal.Round(value, 2) == value
            ? value
            : null;

    public static string Rs(decimal amount) =>
        (amount < 0 ? "-Rs " : "Rs ") + Math.Abs(amount).ToString(amount == decimal.Truncate(amount) ? "#,##0" : "#,##0.00", CultureInfo.InvariantCulture);
}

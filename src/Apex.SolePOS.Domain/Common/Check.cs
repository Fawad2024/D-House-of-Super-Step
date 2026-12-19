using System.Text;

namespace Apex.SolePOS.Domain.Common;

/// <summary>Small validation helpers used by entity constructors. Every failure is a <see cref="DomainException"/>.</summary>
public static class Check
{
    public static string Required(string? value, int maxLength, string field)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new DomainException($"{field} is required.");
        }

        return trimmed.Length > maxLength ? throw new DomainException($"{field} must be at most {maxLength} characters.") : trimmed;
    }

    public static string? Optional(string? value, int maxLength, string field)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > maxLength ? throw new DomainException($"{field} must be at most {maxLength} characters.") : trimmed;
    }

    public static Guid Id(Guid id, string what) =>
        id == Guid.Empty ? throw new DomainException($"The {what} is required.") : id;

    public static Guid? OptionalId(Guid? id) => id == Guid.Empty ? null : id;

    /// <summary>A money amount: at most 2 decimal places, not negative.</summary>
    public static decimal Amount(decimal amount, string field)
    {
        if (amount < 0)
        {
            throw new DomainException($"{field} cannot be negative.");
        }

        return SignedAmount(amount, field);
    }

    /// <summary>A money amount that may be negative (differences, adjustments, rounding).</summary>
    public static decimal SignedAmount(decimal amount, string field) =>
        decimal.Round(amount, Money.AmountDecimals) != amount
            ? throw new DomainException($"{field} must have at most {Money.AmountDecimals} decimal places.")
            : amount;

    /// <summary>A money amount greater than zero.</summary>
    public static decimal PositiveAmount(decimal amount, string field) =>
        amount <= 0 ? throw new DomainException($"{field} must be greater than zero.") : Amount(amount, field);

    /// <summary>A unit cost: at most 4 decimal places, not negative.</summary>
    public static decimal UnitCost(decimal cost, string field)
    {
        if (cost < 0)
        {
            throw new DomainException($"{field} cannot be negative.");
        }

        return decimal.Round(cost, Money.UnitCostDecimals) != cost
            ? throw new DomainException($"{field} must have at most {Money.UnitCostDecimals} decimal places.")
            : cost;
    }

    /// <summary>A percentage from 0 to 100 with at most 4 decimal places.</summary>
    public static decimal Percent(decimal percent, string field) =>
        percent is < 0 or > 100 || decimal.Round(percent, 4) != percent
            ? throw new DomainException($"{field} must be a percentage from 0 to 100.")
            : percent;

    public static int PositiveQuantity(int quantity, string field) =>
        quantity <= 0 ? throw new DomainException($"{field} must be at least 1.") : quantity;

    public static int NonZeroQuantity(int quantity, string field) =>
        quantity == 0 ? throw new DomainException($"{field} cannot be zero.") : quantity;

    public static T Defined<T>(T value, string field)
        where T : struct, Enum =>
        Enum.IsDefined(value) ? value : throw new DomainException($"Choose a valid {field}.");

    public static DateOnly? EndNotBeforeStart(DateOnly start, DateOnly? end, string field) =>
        end is { } e && e < start ? throw new DomainException($"{field} cannot end before it starts.") : end;

    /// <summary>Upper case with runs of white space collapsed to one space: the form used for unique names.</summary>
    public static string NormalizeKey(string value)
    {
        var builder = new StringBuilder(value.Length);
        var space = false;
        foreach (var c in value.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(char.ToUpperInvariant(c));
        }

        return builder.ToString();
    }
}

namespace Apex.SolePOS.Domain.Common;

/// <summary>
/// Money rules for the application. All monetary values are <see cref="decimal"/>; never float or double.
/// Amounts are rounded to 2 decimal places (paisa) using commercial rounding (half away from zero).
/// Unit costs may carry up to 4 decimal places before an amount is rounded.
/// </summary>
public static class Money
{
    public const string CurrencyCode = "PKR";
    public const int AmountDecimals = 2;
    public const int UnitCostDecimals = 4;

    /// <summary>Rounds a monetary amount to 2 decimal places, half away from zero.</summary>
    public static decimal Round(decimal amount) =>
        Math.Round(amount, AmountDecimals, MidpointRounding.AwayFromZero);

    /// <summary>Rounds a unit cost to 4 decimal places, half away from zero.</summary>
    public static decimal RoundUnitCost(decimal unitCost) =>
        Math.Round(unitCost, UnitCostDecimals, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Splits <paramref name="total"/> into parts proportional to <paramref name="weights"/> so that the
    /// rounded parts always add up exactly to the rounded total (largest-remainder method).
    /// Used for discount and expense allocation.
    /// </summary>
    public static decimal[] Allocate(decimal total, IReadOnlyList<decimal> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        if (weights.Count == 0)
        {
            return [];
        }

        if (weights.Any(w => w < 0))
        {
            throw new ArgumentException("Allocation weights cannot be negative.", nameof(weights));
        }

        var roundedTotal = Round(total);
        var weightSum = weights.Sum();
        if (weightSum == 0)
        {
            throw new ArgumentException("At least one allocation weight must be greater than zero.", nameof(weights));
        }

        var parts = new decimal[weights.Count];
        var remainders = new (int Index, decimal Remainder)[weights.Count];
        decimal allocated = 0;
        for (var i = 0; i < weights.Count; i++)
        {
            var exact = roundedTotal * weights[i] / weightSum;
            var truncated = Math.Truncate(exact * 100m) / 100m;
            parts[i] = truncated;
            remainders[i] = (i, Math.Abs(exact - truncated));
            allocated += truncated;
        }

        var cents = (int)((roundedTotal - allocated) * 100m);
        var step = cents >= 0 ? 0.01m : -0.01m;
        foreach (var (index, _) in remainders.OrderByDescending(r => r.Remainder).ThenBy(r => r.Index).Take(Math.Abs(cents)))
        {
            parts[index] += step;
        }

        return parts;
    }
}

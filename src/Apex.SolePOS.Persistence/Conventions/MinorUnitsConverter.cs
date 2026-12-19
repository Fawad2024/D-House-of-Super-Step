using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Apex.SolePOS.Persistence.Conventions;

/// <summary>
/// Stores a decimal as a whole number of minor units on SQLite: rupees with scale 2 become paisa (Rs 1,234.50 →
/// 123450), unit costs and rates with scale 4 become ten-thousandths. SQLite has no exact decimal type (its REAL is
/// a binary floating point number and its TEXT is compared and summed as text or floating point), while 64-bit
/// integers are exact: SUM, comparisons and ORDER BY in SQL are then exact as well.
/// <para>
/// A value with more decimals than the column's scale is refused (never silently rounded) and so is a value that does
/// not fit in 64 bits (about 92 trillion rupees at scale 2).
/// </para>
/// </summary>
public sealed class MinorUnitsConverter : ValueConverter<decimal, long>
{
    private static readonly decimal[] Factors = [1m, 10m, 100m, 1_000m, 10_000m, 100_000m, 1_000_000m];

    public MinorUnitsConverter(int scale)
        : base(v => ToMinorUnits(v, scale), v => FromMinorUnits(v, scale))
    {
        if (scale < 0 || scale >= Factors.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Scale must be 0 to 6.");
        }

        Scale = scale;
    }

    public int Scale { get; }

    public static long ToMinorUnits(decimal value, int scale)
    {
        var scaled = value * Factors[scale];
        if (scaled != decimal.Truncate(scaled))
        {
            throw new InvalidOperationException(
                $"The amount {value} has more than {scale} decimal places and cannot be stored exactly. Round it first (Money.Round).");
        }

        try
        {
            return decimal.ToInt64(scaled);
        }
        catch (OverflowException ex)
        {
            throw new InvalidOperationException($"The amount {value} is too large to store.", ex);
        }
    }

    /// <summary>Exact inverse of <see cref="ToMinorUnits"/>: 12345 at scale 2 is 123.45 (the scale is kept).</summary>
    public static decimal FromMinorUnits(long value, int scale)
    {
        var magnitude = value == long.MinValue ? (ulong)long.MaxValue + 1 : (ulong)Math.Abs(value);
        return new decimal((int)(uint)magnitude, (int)(uint)(magnitude >> 32), 0, value < 0, (byte)scale);
    }
}

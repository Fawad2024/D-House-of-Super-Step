using System.Globalization;

namespace Apex.SolePOS.Application.Dashboard;

/// <summary>The scale of an amount axis (pure, so it is unit-tested).</summary>
public static class ChartScale
{
    private static readonly decimal[] Steps = [1m, 2m, 2.5m, 5m, 10m];

    /// <summary>Round steps from at or below the smallest to at or above the largest amount; zero is always one of them.</summary>
    public static IReadOnlyList<decimal> Ticks(decimal smallest, decimal largest)
    {
        var (low, high) = (Math.Min(0m, smallest), Math.Max(0m, largest));
        if (low == high)
        {
            return [0m, 1_000m];
        }

        var rough = (high - low) / 4m;
        var size = 1m;
        while (size * 10m <= rough)
        {
            size *= 10m;
        }

        var step = Steps.Select(f => f * size).First(s => s >= rough || s == 10m * size);
        var ticks = new List<decimal>();
        for (var tick = Math.Floor(low / step) * step; ; tick += step)
        {
            ticks.Add(tick);
            if (tick >= high)
            {
                return ticks;
            }
        }
    }

    /// <summary>A short amount for the axis: 2.5k, 40k, 1.2M.</summary>
    public static string Compact(decimal amount) => Math.Abs(amount) switch
    {
        >= 1_000_000m => (amount / 1_000_000m).ToString("0.##", CultureInfo.InvariantCulture) + "M",
        >= 1_000m => (amount / 1_000m).ToString("0.##", CultureInfo.InvariantCulture) + "k",
        _ => amount.ToString("0.##", CultureInfo.InvariantCulture),
    };
}

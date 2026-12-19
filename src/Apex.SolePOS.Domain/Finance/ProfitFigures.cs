using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Finance;

/// <summary>
/// The profit of a period, worked out one way everywhere (dashboard, reports, statements):
/// <list type="bullet">
/// <item>Net revenue = gross sales − discounts − sales returns (sales tax is never part of any of them).</item>
/// <item>Gross profit = net revenue − cost of goods sold (already reduced by the cost of returned goods).</item>
/// <item>Operating profit = gross profit − operating expenses.</item>
/// <item>Profit before tax = operating profit + other income − other expenses.</item>
/// <item>Net profit = profit before tax − income tax.</item>
/// </list>
/// </summary>
public sealed record ProfitFigures(
    decimal GrossSales,
    decimal Discounts,
    decimal Returns,
    decimal CostOfGoodsSold,
    decimal OperatingExpenses,
    decimal OtherIncome = 0m,
    decimal OtherExpenses = 0m,
    decimal IncomeTax = 0m)
{
    public static ProfitFigures Zero { get; } = new(0m, 0m, 0m, 0m, 0m);

    public decimal NetRevenue => GrossSales - Discounts - Returns;
    public decimal GrossProfit => NetRevenue - CostOfGoodsSold;
    public decimal OperatingProfit => GrossProfit - OperatingExpenses;
    public decimal ProfitBeforeTax => OperatingProfit + OtherIncome - OtherExpenses;
    public decimal NetProfit => ProfitBeforeTax - IncomeTax;

    /// <summary>Gross profit as a percentage of net revenue; null when nothing was sold.</summary>
    public decimal? GrossMargin => Percent(GrossProfit, NetRevenue);

    /// <summary>Net profit as a percentage of net revenue; null when nothing was sold.</summary>
    public decimal? NetMargin => Percent(NetProfit, NetRevenue);

    public static ProfitFigures operator +(ProfitFigures left, ProfitFigures right) => Add(left, right);

    public static ProfitFigures Add(ProfitFigures left, ProfitFigures right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return new ProfitFigures(left.GrossSales + right.GrossSales, left.Discounts + right.Discounts, left.Returns + right.Returns,
            left.CostOfGoodsSold + right.CostOfGoodsSold, left.OperatingExpenses + right.OperatingExpenses, left.OtherIncome + right.OtherIncome,
            left.OtherExpenses + right.OtherExpenses, left.IncomeTax + right.IncomeTax);
    }

    /// <summary><paramref name="part"/> ÷ <paramref name="whole"/> × 100 with two decimals; null when the whole is zero or less.</summary>
    public static decimal? Percent(decimal part, decimal whole) => whole <= 0 ? null : Math.Round(part / whole * 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>The part of a tax-inclusive amount that is not tax.</summary>
    public static decimal WithoutTax(decimal amount, decimal taxRatePercent) =>
        taxRatePercent == 0 ? amount : Money.Round(amount * 100m / (100m + taxRatePercent));
}

using Apex.SolePOS.Domain.Customers;

namespace Apex.SolePOS.Application.Customers;

/// <summary>The shop's loyalty rules. Nothing is assumed: points are off until the owner switches them on.</summary>
/// <param name="RupeesPerPoint">What a member spends for one point.</param>
/// <param name="PointValue">What one point is worth when it is used.</param>
/// <param name="MinimumRedeem">The fewest points that can be used on one bill.</param>
/// <param name="ExpiryMonths">Months after which unused points expire; null = never.</param>
/// <param name="VipDiscountPercent">Discount of VIP customers on retail bills; 0 = none.</param>
public sealed record LoyaltySettings(bool PointsEnabled, decimal RupeesPerPoint, decimal PointValue, int MinimumRedeem, int? ExpiryMonths, decimal VipDiscountPercent)
{
    public const decimal MaxRupeesPerPoint = 1_000_000m;
    public const int MaxMinimumRedeem = 1_000_000;
    public const int MaxExpiryMonths = 120;

    public static LoyaltySettings Default { get; } = new(false, 100m, 1m, 1, null, 0m);

    /// <summary>Null when the rules make sense, otherwise a message for the user.</summary>
    public string? Check() =>
        RupeesPerPoint is < 1 or > MaxRupeesPerPoint || decimal.Round(RupeesPerPoint, 2) != RupeesPerPoint
            ? "Type how many rupees a member spends for one point (at least 1)."
            : PointValue <= 0 || decimal.Round(PointValue, 2) != PointValue
                ? "Type what one point is worth in rupees (more than 0, at most 2 decimal places)."
                : PointValue >= RupeesPerPoint
                    ? "A point cannot be worth as much as the customer spends to earn it."
                    : MinimumRedeem is < 1 or > MaxMinimumRedeem
                        ? "Type the fewest points that can be used at once (1 or more)."
                        : ExpiryMonths is < 1 or > MaxExpiryMonths
                            ? $"Points expire after 1 to {MaxExpiryMonths} months, or never (leave it empty)."
                            : VipDiscountPercent is < 0 or > 100 || decimal.Round(VipDiscountPercent, 2) != VipDiscountPercent
                                ? "Type the VIP discount as a percentage from 0 to 100."
                                : null;
}

public sealed record MembershipLevelItem(Guid Id, string Name, int MinimumPoints, decimal DiscountPercent, decimal PointsMultiplier, bool IsActive, int Members);

/// <param name="Id">Null for a new level.</param>
public sealed record SaveLevelRequest(Guid? Id, string? Name, int MinimumPoints, decimal DiscountPercent, decimal PointsMultiplier, bool IsActive = true);

/// <summary>What a customer gets as a member or VIP now.</summary>
/// <param name="DiscountName">As printed on the receipt: "Gold 5%".</param>
public sealed record MemberBenefit(string? Level, decimal DiscountPercent, string? DiscountName, decimal PointsMultiplier)
{
    public static MemberBenefit None { get; } = new(null, 0m, null, 1m);
}

/// <summary>The loyalty programme at a glance. <paramref name="PointsValue"/> is what the shop would give if everyone used their points today.</summary>
public sealed record LoyaltyOverview(LoyaltySettings Settings, int Members, int Points, decimal PointsValue, int PointsToExpire, int ExpiringSoon);

/// <param name="Points">Added (+) or used (−).</param>
public sealed record PointsHistoryRow(DateTime AtUtc, LoyaltyTransactionType Type, string What, int Points, int BalanceAfter, DateOnly? ExpiresOn, string? Document, string? By, string? Notes);

/// <summary>Plain names of what changes points, for the screens and reports.</summary>
public static class PointsText
{
    public static string Name(LoyaltyTransactionType type) => type switch
    {
        LoyaltyTransactionType.Earned => "Earned",
        LoyaltyTransactionType.Redeemed => "Used",
        LoyaltyTransactionType.Expired => "Expired",
        LoyaltyTransactionType.Adjusted => "Corrected by hand",
        LoyaltyTransactionType.Reversed => "Taken back (items returned)",
        LoyaltyTransactionType.GivenBack => "Given back (items returned)",
        _ => type.ToString(),
    };
}

/// <summary>
/// The points of one sale, to work out what goes back when items are returned. The screen's preview and the posted
/// return use the same arithmetic.
/// </summary>
/// <param name="UsedValue">What the used points had paid.</param>
/// <param name="Earned">Points the sale gave that can still be taken back (0 when they have expired).</param>
/// <param name="ReturnedBefore">The value of items returned earlier.</param>
public sealed record SalePoints(int Used, decimal UsedValue, int Earned, decimal SaleTotal, decimal ReturnedBefore)
{
    public static SalePoints None { get; } = new(0, 0m, 0, 0m, 0m);

    /// <summary>Points given back for items worth <paramref name="value"/>, and the part of the value they cover.</summary>
    public (int Points, decimal Value) Back(decimal value)
    {
        if (Used <= 0)
        {
            return (0, 0m);
        }

        var each = UsedValue / Used;
        var points = Math.Min(LoyaltyMath.Share(Used, SaleTotal, ReturnedBefore, value), (int)Math.Floor(value / each));
        return (points, points * each);
    }

    /// <summary>Earned points taken back for items worth <paramref name="value"/>.</summary>
    public int TakenBack(decimal value) => LoyaltyMath.Share(Earned, SaleTotal, ReturnedBefore, value);
}

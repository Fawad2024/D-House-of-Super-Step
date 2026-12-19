using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Customers;

public enum LoyaltyTransactionType
{
    /// <summary>Earned by buying.</summary>
    Earned = 0,

    /// <summary>Used to pay for a sale.</summary>
    Redeemed = 1,

    /// <summary>Not used in time.</summary>
    Expired = 2,

    /// <summary>Given or taken by hand, with a reason.</summary>
    Adjusted = 3,

    /// <summary>Earned points taken back because the items were returned.</summary>
    Reversed = 4,

    /// <summary>Used points given back because the items they paid for were returned.</summary>
    GivenBack = 5,
}

/// <summary>Loyalty points earned or spent (append-only ledger; the balance is the sum).</summary>
public sealed class LoyaltyTransaction : Entity, IAppendOnly
{
    public const int NotesMaxLength = 200;

    private LoyaltyTransaction()
    {
    }

    internal LoyaltyTransaction(Guid customerId, LoyaltyTransactionType type, int points, int balanceAfter, DateTime occurredAtUtc, DateOnly? expiresOn, Guid? saleId,
        Guid? saleReturnId, Guid? userId, string? notes, Guid? id)
    {
        Id = id ?? Id;
        CustomerId = Check.Id(customerId, "customer");
        Type = Check.Defined(type, "type");
        Points = points == 0 ? throw new DomainException("Points cannot be zero.") : points;
        if (type != LoyaltyTransactionType.Adjusted && points > 0 != type is LoyaltyTransactionType.Earned or LoyaltyTransactionType.GivenBack)
        {
            throw new DomainException("The points have the wrong sign.");
        }

        BalanceAfter = balanceAfter;
        OccurredAtUtc = occurredAtUtc;
        ExpiresOn = points > 0 ? expiresOn : null;
        SaleId = Check.OptionalId(saleId);
        SaleReturnId = Check.OptionalId(saleReturnId);
        UserId = userId;
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
    }

    public Guid CustomerId { get; private set; }
    public LoyaltyTransactionType Type { get; private set; }

    /// <summary>Points added (+) or used (−).</summary>
    public int Points { get; private set; }
    public int BalanceAfter { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    /// <summary>The last day points added here can be used; null when they do not expire.</summary>
    public DateOnly? ExpiresOn { get; private set; }
    public Guid? SaleId { get; private set; }
    public Guid? SaleReturnId { get; private set; }
    public Guid? UserId { get; private set; }
    public string? Notes { get; private set; }
}

/// <summary>A membership level (for example Silver, Gold): reached by earning points, it gives a discount and extra points.</summary>
public sealed class MembershipLevel : NamedMasterEntity
{
    public const int MaxMinimumPoints = 100_000_000;
    public const decimal MaxMultiplier = 10m;

    private MembershipLevel()
    {
    }

    public MembershipLevel(Guid organizationId, string name, int minimumPoints, decimal discountPercent, decimal pointsMultiplier)
        : base(organizationId, name) =>
        SetRules(minimumPoints, discountPercent, pointsMultiplier);

    /// <summary>Points a member must have earned by buying to reach the level (0 = every member).</summary>
    public int MinimumPoints { get; private set; }

    /// <summary>Discount on every retail bill, in percent.</summary>
    public decimal DiscountPercent { get; private set; }

    /// <summary>1 = the normal points, 2 = double points.</summary>
    public decimal PointsMultiplier { get; private set; }

    public void SetRules(int minimumPoints, decimal discountPercent, decimal pointsMultiplier)
    {
        MinimumPoints = minimumPoints is >= 0 and <= MaxMinimumPoints ? minimumPoints : throw new DomainException("Type the points needed for the level (0 or more).");
        DiscountPercent = Check.Percent(discountPercent, "The discount");
        PointsMultiplier = pointsMultiplier is >= 1 and <= MaxMultiplier && decimal.Round(pointsMultiplier, 2) == pointsMultiplier
            ? pointsMultiplier
            : throw new DomainException($"Points are multiplied by 1 to {MaxMultiplier:0} (for example 1.5).");
    }
}

/// <summary>The arithmetic of loyalty points, shared by the till, returns and the reports.</summary>
public static class LoyaltyMath
{
    /// <summary>Whole points for an amount paid: one for every <paramref name="rupeesPerPoint"/>, times the level's multiplier.</summary>
    public static int Earned(decimal amount, decimal rupeesPerPoint, decimal multiplier) =>
        amount <= 0 || rupeesPerPoint <= 0 ? 0 : (int)Math.Min(Math.Floor(amount * multiplier / rupeesPerPoint), int.MaxValue);

    /// <summary>The membership discount on an amount, to the whole rupee (cash has no paisa) and never more than the amount.</summary>
    public static decimal Discount(decimal amount, decimal percent) =>
        amount <= 0 || percent <= 0 ? 0 : Math.Min(decimal.Round(amount * percent / 100, 0, MidpointRounding.AwayFromZero), amount);

    /// <summary>
    /// The part of a sale's points that belongs to items returned now. Worked out from the value returned before and
    /// after, so the parts of several returns add up to exactly <paramref name="points"/> once everything is back.
    /// </summary>
    public static int Share(int points, decimal saleTotal, decimal returnedBefore, decimal returnedNow)
    {
        if (points <= 0 || saleTotal <= 0 || returnedNow <= 0)
        {
            return 0;
        }

        int Until(decimal returned) => returned >= saleTotal ? points : (int)Math.Floor(points * returned / saleTotal);
        return Until(returnedBefore + returnedNow) - Until(returnedBefore);
    }

    /// <summary>The last day points earned on <paramref name="day"/> can be used.</summary>
    public static DateOnly? ExpiresOn(DateOnly day, int? expiryMonths) => expiryMonths is { } months ? day.AddMonths(months) : null;
}

/// <summary>Points of one customer that came in together and are still (partly) there.</summary>
public sealed class PointsLot
{
    internal PointsLot(Guid? saleId, DateOnly? expiresOn, int remaining)
    {
        SaleId = saleId;
        ExpiresOn = expiresOn;
        Remaining = remaining;
    }

    public Guid? SaleId { get; }
    public DateOnly? ExpiresOn { get; }
    public int Remaining { get; internal set; }

    /// <summary>
    /// The lots left after everything that happened. Points that expire first are used first; points taken back for a
    /// return come from the points of that sale before any others. Points owed (taken back after they were spent) are
    /// settled by the next points that come in.
    /// </summary>
    public static IReadOnlyList<PointsLot> Open(IEnumerable<LoyaltyTransaction> ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        var lots = new List<PointsLot>();
        var owed = 0;
        foreach (var row in ledger.OrderBy(r => r.OccurredAtUtc).ThenBy(r => r.Points < 0).ThenBy(r => r.Id))
        {
            if (row.Points > 0)
            {
                var settled = Math.Min(owed, row.Points);
                owed -= settled;
                lots.Add(new PointsLot(row.SaleId, row.ExpiresOn, row.Points - settled));
                continue;
            }

            var take = -row.Points;
            var order = lots.Where(l => l.Remaining > 0)
                .OrderBy(l => row.Type != LoyaltyTransactionType.Reversed || l.SaleId is null || l.SaleId != row.SaleId)
                .ThenBy(l => l.ExpiresOn ?? DateOnly.MaxValue);
            foreach (var lot in order.ToList())
            {
                var part = Math.Min(take, lot.Remaining);
                lot.Remaining -= part;
                take -= part;
            }

            owed += take;
        }

        return [.. lots.Where(l => l.Remaining > 0)];
    }

    /// <summary>Points whose last day is before <paramref name="today"/>.</summary>
    public static int Expired(IEnumerable<PointsLot> lots, DateOnly today) => lots.Where(l => l.ExpiresOn < today).Sum(l => l.Remaining);
}

using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Customers;

/// <summary>
/// Reads the loyalty rules and posts points inside the transaction of the document that causes them. The value of all
/// points customers have always equals the Loyalty points account: every change of points is posted at the value of a
/// point now, and changing that value posts the difference.
/// </summary>
internal static class LoyaltyPosting
{
    private static readonly string[] Keys =
    [
        AppSettingKeys.LoyaltyPointsEnabled, AppSettingKeys.LoyaltyRupeesPerPoint, AppSettingKeys.LoyaltyPointValue, AppSettingKeys.LoyaltyMinimumRedeem,
        AppSettingKeys.LoyaltyExpiryMonths, AppSettingKeys.LoyaltyVipDiscount,
    ];

    public static async Task<LoyaltySettings> ReadAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var values = await AppSettingsStore.ReadAsync(db, Keys, cancellationToken);
        var fallback = LoyaltySettings.Default;
        decimal Number(string key, decimal other) =>
            decimal.TryParse(AppSettingsStore.ParseText(values, key), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : other;
        int? Whole(string key) => int.TryParse(AppSettingsStore.ParseText(values, key), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        var settings = new LoyaltySettings(AppSettingsStore.ParseBool(values, AppSettingKeys.LoyaltyPointsEnabled),
            Number(AppSettingKeys.LoyaltyRupeesPerPoint, fallback.RupeesPerPoint), Number(AppSettingKeys.LoyaltyPointValue, fallback.PointValue),
            Whole(AppSettingKeys.LoyaltyMinimumRedeem) ?? fallback.MinimumRedeem, Whole(AppSettingKeys.LoyaltyExpiryMonths),
            Number(AppSettingKeys.LoyaltyVipDiscount, 0m));
        return settings.Check() is null ? settings : fallback;
    }

    public static async Task WriteAsync(IAppDbContext db, LoyaltySettings settings, DateTime now, CancellationToken cancellationToken)
    {
        static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LoyaltyPointsEnabled, AppSettingsStore.Format(settings.PointsEnabled), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LoyaltyRupeesPerPoint, Text(settings.RupeesPerPoint), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LoyaltyPointValue, Text(settings.PointValue), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LoyaltyMinimumRedeem, Text(settings.MinimumRedeem), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LoyaltyExpiryMonths, settings.ExpiryMonths?.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LoyaltyVipDiscount, Text(settings.VipDiscountPercent), now, cancellationToken);
    }

    /// <summary>The levels in use, lowest first.</summary>
    public static async Task<List<MembershipLevel>> LevelsAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken) =>
        await db.MembershipLevels.AsNoTracking().Where(l => l.OrganizationId == organizationId && l.IsActive)
            .OrderBy(l => l.MinimumPoints).ThenBy(l => l.DiscountPercent).ToListAsync(cancellationToken);

    /// <summary>The highest level the member has reached, and the better of its discount and the VIP discount (never both).</summary>
    public static MemberBenefit Benefit(Customer customer, IReadOnlyList<MembershipLevel> levels, LoyaltySettings settings)
    {
        var level = customer.IsMember ? levels.LastOrDefault(l => l.MinimumPoints <= customer.PointsEarned) : null;
        var vip = customer.Category == CustomerCategory.Vip ? settings.VipDiscountPercent : 0m;
        var (name, percent) = vip > (level?.DiscountPercent ?? 0m) ? ("VIP", vip) : (level?.Name, level?.DiscountPercent ?? 0m);
        return new MemberBenefit(level?.Name, percent, percent > 0 ? $"{name} {percent.ToString("0.##", CultureInfo.InvariantCulture)}%" : null, level?.PointsMultiplier ?? 1m);
    }

    public static async Task<MemberBenefit> BenefitAsync(IAppDbContext db, Customer? customer, CancellationToken cancellationToken) =>
        customer is null || (!customer.IsMember && customer.Category != CustomerCategory.Vip)
            ? MemberBenefit.None
            : Benefit(customer, await LevelsAsync(db, customer.OrganizationId, cancellationToken), await ReadAsync(db, cancellationToken));

    /// <summary>Points that can be used today: the balance without points whose last day has passed (also when that is not posted yet).</summary>
    public static async Task<Dictionary<Guid, int>> UsableAsync(IAppDbContext db, IReadOnlyCollection<Customer> customers, DateOnly today, CancellationToken cancellationToken)
    {
        var expired = await ExpiredAsync(db, [.. customers.Where(c => c.PointsBalance > 0).Select(c => c.Id)], today, cancellationToken);
        return customers.ToDictionary(c => c.Id, c => Math.Max(c.PointsBalance - expired.GetValueOrDefault(c.Id), 0));
    }

    /// <summary>Points past their last day that were not taken off yet, for each customer that has any.</summary>
    public static async Task<Dictionary<Guid, int>> ExpiredAsync(IAppDbContext db, IReadOnlyCollection<Guid> customerIds, DateOnly today, CancellationToken cancellationToken)
    {
        if (customerIds.Count == 0)
        {
            return [];
        }

        var affected = await db.LoyaltyTransactions.AsNoTracking().Where(t => customerIds.Contains(t.CustomerId) && t.ExpiresOn != null && t.ExpiresOn < today)
            .Select(t => t.CustomerId).Distinct().ToListAsync(cancellationToken);
        var ledger = await db.LoyaltyTransactions.AsNoTracking().Where(t => affected.Contains(t.CustomerId)).ToListAsync(cancellationToken);
        return ledger.GroupBy(t => t.CustomerId).Select(g => (g.Key, Points: PointsLot.Expired(PointsLot.Open(g), today))).Where(g => g.Points > 0)
            .ToDictionary(g => g.Key, g => g.Points);
    }

    /// <summary>The customer, read again and tracked inside the transaction, with points past their last day taken off first.</summary>
    public static async Task<Customer> LockAsync(IAppDbContext db, Guid branchId, Guid customerId, LoyaltySettings settings, DateOnly today, DateTime now, Guid? userId,
        CancellationToken cancellationToken)
    {
        var customer = await db.Customers.IgnoreQueryFilters().SingleAsync(c => c.Id == customerId, cancellationToken);
        var expired = customer.PointsBalance <= 0 ? 0 : (await ExpiredAsync(db, [customerId], today, cancellationToken)).GetValueOrDefault(customerId);
        if (expired > 0)
        {
            await ExpireAsync(db, branchId, customer, expired, settings, today, now, userId, cancellationToken);
        }

        return customer;
    }

    /// <summary>Takes expired points off every customer (at start-up, or from the Loyalty tab). Returns how many customers and points.</summary>
    public static async Task<(int Customers, int Points)> ExpireAllAsync(IAppDbContext db, Guid organizationId, Guid branchId, DateOnly today, DateTime now, Guid? userId,
        CancellationToken cancellationToken)
    {
        var ids = await db.Customers.IgnoreQueryFilters().Where(c => c.OrganizationId == organizationId && c.PointsBalance > 0).Select(c => c.Id).ToListAsync(cancellationToken);
        var expired = await ExpiredAsync(db, ids, today, cancellationToken);
        var settings = await ReadAsync(db, cancellationToken);
        foreach (var (id, points) in expired)
        {
            var customer = await db.Customers.IgnoreQueryFilters().SingleAsync(c => c.Id == id, cancellationToken);
            await ExpireAsync(db, branchId, customer, points, settings, today, now, userId, cancellationToken);
        }

        return (expired.Count, expired.Values.Sum());
    }

    /// <summary>Whole points for a payment with points; throws a message for the user when the amount does not fit the rules.</summary>
    public static int PointsFor(decimal amount, LoyaltySettings settings, string customerName, int usable)
    {
        if (!settings.PointsEnabled)
        {
            throw new AppValidationException("Paying with loyalty points is switched off.");
        }

        var points = amount / settings.PointValue;
        if (points != decimal.Truncate(points))
        {
            throw new AppValidationException($"One point is worth {Accounts.Ledger.Rs(settings.PointValue)}: the amount paid with points must be a whole number of points.");
        }

        if (points > usable)
        {
            throw new AppValidationException($"{customerName} has only {Points(usable)}, worth {Accounts.Ledger.Rs(usable * settings.PointValue)}.");
        }

        return points >= settings.MinimumRedeem
            ? (int)points
            : throw new AppValidationException($"At least {Points(settings.MinimumRedeem)} must be used at once.");
    }

    /// <summary>The points a sale used and gave, for returning its items.</summary>
    public static async Task<SalePoints> OfSaleAsync(IAppDbContext db, Guid saleId, decimal saleTotal, decimal returnedBefore, DateOnly today, CancellationToken cancellationToken)
    {
        var rows = await db.LoyaltyTransactions.AsNoTracking().Where(t => t.SaleId == saleId && t.SaleReturnId == null).ToListAsync(cancellationToken);
        var used = -rows.Where(r => r.Type == LoyaltyTransactionType.Redeemed).Sum(r => r.Points);
        var usedValue = used == 0
            ? 0m
            : (await db.SalePayments.AsNoTracking().Where(p => p.SaleId == saleId && p.Kind == Domain.Sales.PaymentKind.LoyaltyPoints).Select(p => p.Amount)
                .ToListAsync(cancellationToken)).Sum();

        // Points that expired are already gone: they are not taken back a second time.
        var earned = rows.Where(r => r.Type == LoyaltyTransactionType.Earned && (r.ExpiresOn == null || r.ExpiresOn >= today)).Sum(r => r.Points);
        return new SalePoints(used, usedValue, earned, saleTotal, returnedBefore);
    }

    private static async Task ExpireAsync(IAppDbContext db, Guid branchId, Customer customer, int points, LoyaltySettings settings, DateOnly today, DateTime now, Guid? userId,
        CancellationToken cancellationToken)
    {
        var row = Guard.Domain(() => customer.RecordPoints(LoyaltyTransactionType.Expired, -points, now.AddMilliseconds(-1), null, null, null, userId, "Not used in time"));
        db.LoyaltyTransactions.Add(row);
        AuditTrail.Record(db, now, userId, null, AuditActions.PointsExpired, nameof(Customer), customer.Id.ToString(), $"{customer.Code} {customer.Name}: {Points(points)} expired.");
        await InventoryJournal.PostAsync(db, branchId, today, $"{Points(points)} of {customer.Name} expired", DocumentType.Loyalty, row.Id,
            [new InventoryJournalLine(SystemAccounts.LoyaltyPoints, SystemAccounts.LoyaltyCost, points * settings.PointValue)], now, userId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public static string Points(int points) => Math.Abs(points) == 1 ? $"{points} point" : $"{points.ToString("N0", CultureInfo.InvariantCulture)} points";
}

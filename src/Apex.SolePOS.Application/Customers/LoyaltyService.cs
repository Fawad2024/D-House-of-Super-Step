using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Customers;

/// <summary>The operations of <see cref="LoyaltyService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ILoyaltyService
{
    Task<LoyaltyOverview> GetOverviewAsync(CancellationToken cancellationToken = default);
    Task SaveSettingsAsync(LoyaltySettings settings, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MembershipLevelItem>> GetLevelsAsync(CancellationToken cancellationToken = default);
    Task SaveLevelAsync(SaveLevelRequest request, CancellationToken cancellationToken = default);
    Task<int> AdjustAsync(Guid customerId, int points, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default);
    Task<(int Customers, int Points)> ExpireDueAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PointsHistoryRow>> GetHistoryAsync(Guid customerId, CancellationToken cancellationToken = default);
}

/// <summary>The loyalty programme: its rules, the membership levels, corrections by hand, expiry and the history of points.</summary>
public sealed class LoyaltyService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<LoyaltyService> logger) : ILoyaltyService
{
    private const string Busy = "Someone else saved at the same moment. Nothing was recorded; please try again.";

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    public async Task<LoyaltyOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.CustomersView);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var settings = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        var customers = await db.Customers.IgnoreQueryFilters().AsNoTracking().Where(c => c.OrganizationId == organizationId && (c.MembershipNumber != null || c.PointsBalance != 0))
            .Select(c => new { c.Id, Member = c.MembershipNumber != null, c.PointsBalance }).ToListAsync(cancellationToken);
        List<Guid> withPoints = [.. customers.Where(c => c.PointsBalance > 0).Select(c => c.Id)];
        var expired = (await LoyaltyPosting.ExpiredAsync(db, withPoints, Today, cancellationToken)).Values.Sum();
        var soon = (await LoyaltyPosting.ExpiredAsync(db, withPoints, Today.AddDays(31), cancellationToken)).Values.Sum() - expired;
        var points = customers.Sum(c => c.PointsBalance);
        return new LoyaltyOverview(settings, customers.Count(c => c.Member), points, points * settings.PointValue, expired, soon);
    }

    /// <summary>
    /// Saves the rules. When the worth of a point changes, the points customers already have are worth more or less:
    /// the difference is posted to the accounts in the same transaction.
    /// </summary>
    public async Task SaveSettingsAsync(LoyaltySettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.CustomersLoyalty, cancellationToken);
        if (settings.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var now = Now;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var before = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        var revalued = string.Empty;
        if (before.PointValue != settings.PointValue)
        {
            var points = await db.Customers.IgnoreQueryFilters().Where(c => c.OrganizationId == context.Organization.Id).SumAsync(c => c.PointsBalance, cancellationToken);
            var difference = points * (settings.PointValue - before.PointValue);
            if (difference != 0)
            {
                var journal = await InventoryJournal.PostAsync(db, context.Branch.Id, Today,
                    $"A loyalty point is now worth {Ledger.Rs(settings.PointValue)} (was {Ledger.Rs(before.PointValue)})", DocumentType.Loyalty, Guid.CreateVersion7(),
                    [new InventoryJournalLine(SystemAccounts.LoyaltyCost, SystemAccounts.LoyaltyPoints, difference)], now, actor.User.Id, cancellationToken);
                revalued = $" The {LoyaltyPosting.Points(points)} customers have changed by {Ledger.Rs(difference)}; journal {journal}.";
            }
        }

        await LoyaltyPosting.WriteAsync(db, settings, now, cancellationToken);
        AuditTrail.Record(db, now, actor.Session, AuditActions.LoyaltyRulesChanged, details:
            (settings.PointsEnabled
                ? $"1 point for each {Ledger.Rs(settings.RupeesPerPoint)}, worth {Ledger.Rs(settings.PointValue)}, at least {settings.MinimumRedeem} at once, "
                  + (settings.ExpiryMonths is { } months ? $"expiring after {months} months" : "never expiring")
                : "Points are off")
            + $"; VIP discount {Percent(settings.VipDiscountPercent)}.{revalued}");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} changed the loyalty rules", actor.Session.Username);
    }

    // ------------------------------------------------------------------ levels

    public async Task<IReadOnlyList<MembershipLevelItem>> GetLevelsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.CustomersView);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var levels = await db.MembershipLevels.AsNoTracking().Where(l => l.OrganizationId == organizationId).OrderBy(l => l.MinimumPoints).ThenBy(l => l.Name)
            .ToListAsync(cancellationToken);
        var active = await LoyaltyPosting.LevelsAsync(db, organizationId, cancellationToken);
        var earned = await db.Customers.AsNoTracking().Where(c => c.OrganizationId == organizationId && c.IsActive && c.MembershipNumber != null).Select(c => c.PointsEarned)
            .ToListAsync(cancellationToken);
        var members = earned.Select(e => active.LastOrDefault(l => l.MinimumPoints <= e)?.Id).OfType<Guid>().GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        return [.. levels.Select(l => new MembershipLevelItem(l.Id, l.Name, l.MinimumPoints, l.DiscountPercent, l.PointsMultiplier, l.IsActive, members.GetValueOrDefault(l.Id)))];
    }

    public async Task SaveLevelAsync(SaveLevelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.CustomersLoyalty, cancellationToken);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var name = ExpenseService.Text(request.Name) ?? throw new AppValidationException("Type the name of the level (for example Silver).");
        var key = Check.NormalizeKey(name);
        var others = await db.MembershipLevels.Where(l => l.OrganizationId == organizationId && l.Id != request.Id).ToListAsync(cancellationToken);
        if (others.Any(l => l.NormalizedName == key))
        {
            throw new AppValidationException($"There is already a level called {name}.");
        }

        if (request.IsActive && others.FirstOrDefault(l => l.IsActive && l.MinimumPoints == request.MinimumPoints) is { } same)
        {
            throw new AppValidationException($"{same.Name} already starts at {LoyaltyPosting.Points(request.MinimumPoints)}. Choose another number.");
        }

        MembershipLevel level;
        if (request.Id is { } id)
        {
            level = await db.MembershipLevels.SingleOrDefaultAsync(l => l.Id == id && l.OrganizationId == organizationId, cancellationToken)
                ?? throw new NotFoundException("The level no longer exists.");
            Guard.Domain(() =>
            {
                level.Rename(name);
                level.SetRules(request.MinimumPoints, request.DiscountPercent, request.PointsMultiplier);
            });
        }
        else
        {
            level = Guard.Domain(() => new MembershipLevel(organizationId, name, request.MinimumPoints, request.DiscountPercent, request.PointsMultiplier));
            db.MembershipLevels.Add(level);
        }

        level.SetActive(request.IsActive);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.MembershipLevelSaved, nameof(MembershipLevel), level.Id.ToString(),
            $"{level.Name}: from {LoyaltyPosting.Points(level.MinimumPoints)}, discount {Percent(level.DiscountPercent)}, points × "
            + $"{level.PointsMultiplier.ToString("0.##", CultureInfo.InvariantCulture)}{(level.IsActive ? string.Empty : ", switched off")}.");
        await StockService.SaveAsync(db, cancellationToken);
    }

    // ------------------------------------------------------------------ points

    /// <summary>Gives a member points (for example from an old paper card) or takes some off, with a reason. The same key is recorded once.</summary>
    public async Task<int> AdjustAsync(Guid customerId, int points, string? reason, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        ExpenseService.CheckKey(idempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.CustomersLoyalty, cancellationToken);
        if (await db.LoyaltyTransactions.AsNoTracking().Where(t => t.Id == idempotencyKey).Select(t => (int?)t.BalanceAfter).FirstOrDefaultAsync(cancellationToken) is { } done)
        {
            return done;
        }

        var why = ExpenseService.Text(reason) ?? throw new AppValidationException("Say why the points change.");
        if (points is 0 or > MembershipLevel.MaxMinimumPoints or < -MembershipLevel.MaxMinimumPoints)
        {
            throw new AppValidationException("Type how many points to give (or take off, with a minus sign).");
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var settings = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        var now = Now;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.Customers.AnyAsync(c => c.Id == customerId && c.OrganizationId == context.Organization.Id, cancellationToken))
        {
            throw new NotFoundException("The customer no longer exists.");
        }

        try
        {
            var customer = await LoyaltyPosting.LockAsync(db, context.Branch.Id, customerId, settings, Today, now, actor.User.Id, cancellationToken);
            if (points > 0 && !customer.IsMember)
            {
                throw new AppValidationException($"{customer.Name} is not a member yet. Give them a membership number first.");
            }

            db.LoyaltyTransactions.Add(Guard.Domain(() => customer.RecordPoints(LoyaltyTransactionType.Adjusted, points, now,
                LoyaltyMath.ExpiresOn(Today, settings.ExpiryMonths), null, null, actor.User.Id, Short(why), idempotencyKey)));
            var journal = await InventoryJournal.PostAsync(db, context.Branch.Id, Today, $"Points of {customer.Name} corrected: {why}", DocumentType.Loyalty, idempotencyKey,
                [new InventoryJournalLine(SystemAccounts.LoyaltyCost, SystemAccounts.LoyaltyPoints, points * settings.PointValue)], now, actor.User.Id, cancellationToken);
            AuditTrail.Record(db, now, actor.Session, AuditActions.PointsAdjusted, nameof(Customer), customer.Id.ToString(),
                $"{customer.Code} {customer.Name}: {(points > 0 ? "+" : string.Empty)}{LoyaltyPosting.Points(points)}, now {customer.PointsBalance}: {why}; journal {journal}.");
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return customer.PointsBalance;
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            await using var fresh = dbFactory.CreateDbContext();
            return await fresh.LoyaltyTransactions.AsNoTracking().Where(t => t.Id == idempotencyKey).Select(t => (int?)t.BalanceAfter).FirstOrDefaultAsync(cancellationToken)
                ?? throw new AppValidationException(Busy, ex);
        }
    }

    /// <summary>Takes off every point that was not used in time (this also happens at each start and when a member buys).</summary>
    public async Task<(int Customers, int Points)> ExpireDueAsync(CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.CustomersLoyalty, cancellationToken);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var result = await LoyaltyPosting.ExpireAllAsync(db, context.Organization.Id, context.Branch.Id, Today, Now, actor.User.Id, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbUpdateException ex)
        {
            throw new AppValidationException(Busy, ex);
        }
    }

    /// <summary>Everything that changed a customer's points, latest first.</summary>
    public async Task<IReadOnlyList<PointsHistoryRow>> GetHistoryAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.CustomersView);
        await using var db = dbFactory.CreateDbContext();
        var rows = await db.LoyaltyTransactions.AsNoTracking().Where(t => t.CustomerId == customerId).OrderByDescending(t => t.OccurredAtUtc).ThenByDescending(t => t.Id).Take(1000)
            .Select(t => new
            {
                Row = t,
                Sale = db.Sales.Where(s => s.Id == t.SaleId).Select(s => s.Number).FirstOrDefault(),
                Return = db.SaleReturns.Where(r => r.Id == t.SaleReturnId).Select(r => r.Number).FirstOrDefault(),
                User = db.Users.Where(u => u.Id == t.UserId).Select(u => u.DisplayName).FirstOrDefault(),
            }).ToListAsync(cancellationToken);
        return [.. rows.Select(r => new PointsHistoryRow(r.Row.OccurredAtUtc, r.Row.Type, PointsText.Name(r.Row.Type), r.Row.Points, r.Row.BalanceAfter, r.Row.ExpiresOn,
            r.Return ?? r.Sale, r.User, r.Row.Notes))];
    }

    private static string Percent(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    private static string Short(string text) => text.Length <= LoyaltyTransaction.NotesMaxLength ? text : text[..(LoyaltyTransaction.NotesMaxLength - 1)] + "…";
}

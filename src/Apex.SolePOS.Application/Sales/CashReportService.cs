using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Sales;

/// <summary>The operations of <see cref="CashReportService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ICashReportService
{
    Task<CashReport> GetReportAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}

/// <summary>
/// Cash reports for a period: the shifts, the daily cash collection, the takings by way of paying, cashier performance
/// and cash differences. Everything is read from the posted sales, returns, cash movements and counts; nothing is stored.
/// </summary>
public sealed class CashReportService(IAppDbContextFactory dbFactory, IUserContext userContext) : ICashReportService
{
    public const int MaxDays = 366;

    public async Task<CashReport> GetReportAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SalesCashReports);
        if (to < from)
        {
            throw new AppValidationException("The end date must be on or after the start date.");
        }

        if (to.DayNumber - from.DayNumber >= MaxDays)
        {
            throw new AppValidationException($"Choose a period of at most {MaxDays} days.");
        }

        await using var db = dbFactory.CreateDbContext();
        var shifts = await db.CashierShifts.AsNoTracking().Where(s => s.BusinessDate >= from && s.BusinessDate <= to)
            .OrderBy(s => s.OpenedAtUtc).ThenBy(s => s.Number).ToListAsync(cancellationToken);
        var totals = await CashFigures.DrawerTotalsAsync(db, shifts, cancellationToken);
        var counterIds = shifts.Select(s => s.CounterId).Distinct().ToList();
        var counters = await db.Counters.AsNoTracking().IgnoreQueryFilters().Where(c => counterIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var approvalIds = shifts.Where(s => s.ApprovalId != null).Select(s => s.ApprovalId!.Value).ToList();
        var approvals = await db.ManagerApprovals.AsNoTracking().Where(a => approvalIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.ApprovedByName, cancellationToken);

        var takings = await CashFigures.TakingsAsync(db, db.Sales.Where(s => s.BusinessDate >= from && s.BusinessDate <= to),
            db.SaleReturns.Where(r => r.BusinessDate >= from && r.BusinessDate <= to), cancellationToken);
        var userIds = shifts.Select(s => s.CashierUserId).Concat(takings.Sales.Select(s => s.CashierUserId)).Concat(takings.Returns.Select(r => r.CashierUserId))
            .Distinct().ToList();
        var users = await db.Users.AsNoTracking().IgnoreQueryFilters().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        string User(Guid id) => users.GetValueOrDefault(id) ?? "Unknown";
        string Counter(Guid id) => counters.GetValueOrDefault(id) ?? "Counter";
        string? Approver(Guid? id) => id is { } a ? approvals.GetValueOrDefault(a) : null;

        var list = shifts.Select(s => new ShiftListItem(s.Id, s.Number, Counter(s.CounterId), User(s.CashierUserId), s.BusinessDate, s.OpenedAtUtc, s.ClosedAtUtc,
            s.Status, s.OpeningFloat, s.ExpectedCash ?? totals[s.Id].Expected, s.CountedCash, s.CashDifference, Approver(s.ApprovalId))).ToList();

        var daily = shifts.GroupBy(s => s.BusinessDate).OrderBy(g => g.Key).Select(g =>
        {
            var t = g.Select(s => totals[s.Id]).ToList();
            var closed = g.Where(s => !s.IsOpen).ToList();
            return new DailyCashLine(g.Key, g.Count(), g.Count(s => s.IsOpen), t.Sum(x => x.Opening), t.Sum(x => x.CashSales), t.Sum(x => x.CashRefunds),
                t.Sum(x => x.Receipts + x.Deposits + x.FromAccounts), t.Sum(x => x.Expenses + x.PettyCash + x.Withdrawals + x.BankDeposits + x.SupplierPayments),
                t.Sum(x => x.Expected), closed.Sum(s => s.CountedCash ?? 0m), closed.Sum(s => s.CashDifference ?? 0m));
        }).ToList();

        var cashiers = userIds.Select(id =>
        {
            var sales = takings.Sales.Where(s => s.CashierUserId == id).ToList();
            var returns = takings.Returns.Where(r => r.CashierUserId == id).ToList();
            var own = shifts.Where(s => s.CashierUserId == id).ToList();
            return new CashierPerformanceLine(id, User(id), own.Count, sales.Count, sales.Sum(s => s.Pieces), sales.Sum(s => s.GrandTotal), returns.Count,
                returns.Sum(r => r.RefundTotal), own.Where(s => s.CashDifference < 0).Sum(s => s.CashDifference!.Value),
                own.Where(s => s.CashDifference > 0).Sum(s => s.CashDifference!.Value));
        }).OrderByDescending(c => c.SalesTotal).ThenBy(c => c.Cashier, StringComparer.CurrentCultureIgnoreCase).ToList();

        var discrepancies = shifts.Where(s => s.OpeningDifference is { } d && d != 0)
            .Select(s => new CashDiscrepancyLine(s.Id, s.Number, Counter(s.CounterId), User(s.CashierUserId), s.OpenedAtUtc, AtOpening: true,
                s.OpeningFloat - s.OpeningDifference!.Value, s.OpeningFloat, null, s.OpeningNotes))
            .Concat(shifts.Where(s => s.CashDifference is { } d && d != 0)
                .Select(s => new CashDiscrepancyLine(s.Id, s.Number, Counter(s.CounterId), User(s.CashierUserId), s.ClosedAtUtc!.Value, AtOpening: false,
                    s.ExpectedCash!.Value, s.CountedCash!.Value, Approver(s.ApprovalId), s.Notes)))
            .OrderBy(d => d.CountedAtUtc).ToList();

        return new CashReport(from, to, list, daily, await CashFigures.PaymentMethodsAsync(db, takings, cancellationToken), cashiers, discrepancies);
    }
}

/// <summary>Figures read from the posted sales and returns, shared by the shift and cash reports.</summary>
internal static class CashFigures
{
    internal sealed record SaleFigure(Guid Id, Guid? ShiftId, Guid CashierUserId, decimal GrandTotal, decimal ChangeGiven, int Pieces);

    internal sealed record PaymentFigure(Guid SaleId, Guid? MethodId, PaymentKind Kind, decimal Amount);

    internal sealed record ReturnFigure(Guid Id, Guid? ShiftId, Guid CashierUserId, decimal RefundTotal, decimal RefundPaid, decimal PointsBack, RefundMethod Method, Guid? MethodId);

    private sealed class MethodTotal(string name, PaymentKind kind, int order)
    {
        public string Name { get; } = name;
        public PaymentKind Kind { get; } = kind;
        public int Order { get; } = order;
        public int Count { get; set; }
        public decimal Received { get; set; }
        public decimal Refunded { get; set; }
    }

    internal sealed record Takings(IReadOnlyList<SaleFigure> Sales, IReadOnlyList<PaymentFigure> Payments, IReadOnlyList<ReturnFigure> Returns);

    public static Task<Takings> TakingsAsync(IAppDbContext db, IReadOnlyCollection<Guid> shiftIds, CancellationToken cancellationToken) =>
        TakingsAsync(db, db.Sales.Where(s => s.CashierShiftId != null && shiftIds.Contains(s.CashierShiftId.Value)),
            db.SaleReturns.Where(r => r.CashierShiftId != null && shiftIds.Contains(r.CashierShiftId.Value)), cancellationToken);

    /// <summary>The posted sales (with their pieces and payments) and returns among <paramref name="sales"/> and <paramref name="returns"/>.</summary>
    public static async Task<Takings> TakingsAsync(IAppDbContext db, IQueryable<Sale> sales, IQueryable<SaleReturn> returns, CancellationToken cancellationToken)
    {
        var posted = sales.Where(s => s.Status == DocumentStatus.Posted);
        var rows = await posted.AsNoTracking()
            .Select(s => new { s.Id, s.CashierShiftId, s.CashierUserId, s.GrandTotal, s.ChangeGiven }).ToListAsync(cancellationToken);
        // Joined from the sales: asking of every line ever sold whether it belongs to them gets slower every year.
        var pieces = await posted.Join(db.SaleLines.AsNoTracking(), s => s.Id, l => l.SaleId, (_, l) => l)
            .GroupBy(l => l.SaleId).Select(g => new { g.Key, Pieces = g.Sum(l => l.Quantity) }).ToDictionaryAsync(g => g.Key, g => g.Pieces, cancellationToken);
        var payments = await posted.Join(db.SalePayments.AsNoTracking(), s => s.Id, p => p.SaleId, (_, p) => p)
            .Select(p => new PaymentFigure(p.SaleId, p.PaymentMethodId, p.Kind, p.Amount)).ToListAsync(cancellationToken);
        var returned = await returns.AsNoTracking().Where(r => r.Status == DocumentStatus.Posted)
            .Select(r => new ReturnFigure(r.Id, r.CashierShiftId, r.CashierUserId, r.RefundTotal, r.RefundPaid, r.PointsBackValue, r.RefundMethod, r.RefundPaymentMethodId))
            .ToListAsync(cancellationToken);
        return new Takings(
            [.. rows.Select(s => new SaleFigure(s.Id, s.CashierShiftId, s.CashierUserId, s.GrandTotal, s.ChangeGiven, pieces.GetValueOrDefault(s.Id)))],
            payments, returned);
    }

    /// <summary>What each drawer should hold: opening + cash sales (less change) + cash in − cash refunds − cash out.</summary>
    public static async Task<Dictionary<Guid, DrawerTotals>> DrawerTotalsAsync(IAppDbContext db, IReadOnlyCollection<CashierShift> shifts,
        CancellationToken cancellationToken)
    {
        var ids = shifts.Select(s => s.Id).ToList();
        var takings = await TakingsAsync(db, ids, cancellationToken);
        var movements = (await db.CashMovements.AsNoTracking().Where(m => ids.Contains(m.CashierShiftId)).ToListAsync(cancellationToken))
            .ToLookup(m => m.CashierShiftId);
        var shiftOfSale = takings.Sales.ToDictionary(s => s.Id, s => s.ShiftId);
        return shifts.ToDictionary(s => s.Id, s =>
        {
            var cashPaid = takings.Payments.Where(p => p.Kind == PaymentKind.Cash && shiftOfSale.GetValueOrDefault(p.SaleId) == s.Id).Sum(p => p.Amount);
            var change = takings.Sales.Where(x => x.ShiftId == s.Id).Sum(x => x.ChangeGiven);
            var refunds = takings.Returns.Where(r => r.ShiftId == s.Id && r.Method == RefundMethod.Cash).Sum(r => r.RefundPaid);
            return DrawerTotals.From(s.OpeningFloat, cashPaid - change, refunds, movements[s.Id]);
        });
    }

    /// <summary>
    /// Takings by way of paying: received for sales (cash less the change given) and paid back for returns. The
    /// exchange credit is left out: returned items paying for new ones is not money.
    /// </summary>
    public static async Task<IReadOnlyList<PaymentMethodLine>> PaymentMethodsAsync(IAppDbContext db, Takings takings, CancellationToken cancellationToken)
    {
        var methodIds = takings.Payments.Select(p => p.MethodId).Concat(takings.Returns.Select(r => r.MethodId)).OfType<Guid>().Distinct().ToList();
        var pointsBack = takings.Returns.Sum(r => r.PointsBack);
        var methods = await db.PaymentMethods.AsNoTracking().IgnoreQueryFilters().Where(m => methodIds.Contains(m.Id) || (pointsBack > 0 && m.Kind == PaymentKind.LoyaltyPoints))
            .ToDictionaryAsync(m => m.Id, m => new { m.Name, m.Kind, m.SortOrder }, cancellationToken);
        var change = takings.Sales.Sum(s => s.ChangeGiven);
        var lines = new Dictionary<Guid, MethodTotal>();
        MethodTotal Line(Guid id) =>
            lines.TryGetValue(id, out var line) ? line : lines[id] = new MethodTotal(methods[id].Name, methods[id].Kind, methods[id].SortOrder);
        foreach (var payment in takings.Payments.Where(p => p.Kind != PaymentKind.ExchangeCredit && p.MethodId is not null))
        {
            var line = Line(payment.MethodId!.Value);
            line.Count++;
            line.Received += payment.Amount;
        }

        foreach (var refund in takings.Returns.Where(r => r.RefundPaid > 0 && r.MethodId is not null))
        {
            Line(refund.MethodId!.Value).Refunded += refund.RefundPaid;
        }

        // What was paid with loyalty points goes back as points.
        if (pointsBack > 0)
        {
            Line(methods.First(m => m.Value.Kind == PaymentKind.LoyaltyPoints).Key).Refunded += pointsBack;
        }

        // Change is given in cash: the cash line shows the cash kept.
        if (lines.Values.FirstOrDefault(l => l.Kind == PaymentKind.Cash) is { } cash)
        {
            cash.Received -= change;
        }

        return [.. lines.Values.OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(l => new PaymentMethodLine(l.Name, l.Kind, l.Count, l.Received, l.Refunded))];
    }
}

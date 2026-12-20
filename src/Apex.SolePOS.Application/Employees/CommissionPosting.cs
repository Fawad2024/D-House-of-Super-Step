using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Employees;

/// <summary>First and last days of months.</summary>
internal static class Months
{
    public static DateOnly Start(DateOnly day) => new(day.Year, day.Month, 1);

    public static DateOnly End(DateOnly day) => Start(day).AddMonths(1).AddDays(-1);

    public static string Name(DateOnly month) => month.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Sold (or, with negative figures, returned) items credited to the salesperson of the sale. Amounts are without sales tax.</summary>
internal sealed record StaffSale(Guid? EmployeeId, DateOnly Date, Guid SaleId, int Pieces, decimal Amount);

/// <summary>A target bonus that the next commission approval gives.</summary>
internal sealed record BonusDue(DateOnly Month, Guid RuleId, decimal Amount);

/// <summary>What an employee earned up to the end of a month, less what was approved.</summary>
internal sealed record CommissionDue(decimal Earned, decimal Approved, IReadOnlyList<BonusDue> Bonuses)
{
    public static readonly CommissionDue None = new(0, 0, []);

    public decimal Bonus => Bonuses.Sum(b => b.Amount);

    /// <summary>Negative when more was returned than sold since the last approval: it is carried to the next month.</summary>
    public decimal Payable => Earned + Bonus - Approved;
}

/// <summary>
/// The commission ledger: earned in the same transaction as the sale, taken back in the same transaction as the return,
/// always for the salesperson of the sale and at the rates of that day.
/// </summary>
internal static class CommissionPosting
{
    /// <summary>A target reached longer ago than this gives no bonus any more.</summary>
    private const int BonusMonths = 12;

    /// <summary>The people who can be chosen as salesperson in a branch.</summary>
    public static IQueryable<Employee> Salespeople(IAppDbContext db, Guid branchId) =>
        db.Employees.AsNoTracking().Where(e => e.IsActive && e.BranchId == branchId);

    public static async Task CheckSalespersonAsync(IAppDbContext db, Guid branchId, Guid? employeeId, CancellationToken cancellationToken)
    {
        if (employeeId is { } id && !await Salespeople(db, branchId).AnyAsync(e => e.Id == id, cancellationToken))
        {
            throw new AppValidationException("The chosen salesperson no longer works in this shop. Choose another one.");
        }
    }

    /// <summary>Adds the commission of a sale that was saved; the caller saves.</summary>
    public static async Task EarnAsync(IAppDbContext db, Sale sale, Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (sale.SalespersonEmployeeId is not { } employeeId
            || await db.Employees.AsNoTracking().Where(e => e.Id == employeeId).Select(e => e.CommissionRuleId).SingleAsync(cancellationToken) is not { } ruleId)
        {
            return;
        }

        var rule = await db.CommissionRules.AsNoTracking().Include(r => r.Categories).SingleAsync(r => r.Id == ruleId, cancellationToken);
        var variants = sale.Lines.Select(l => l.ProductVariantId).Distinct().ToList();
        var categories = await (from v in db.ProductVariants.IgnoreQueryFilters().AsNoTracking()
                                join p in db.Products.IgnoreQueryFilters().AsNoTracking() on v.ProductId equals p.Id
                                where variants.Contains(v.Id)
                                select new { v.Id, p.CategoryId }).ToDictionaryAsync(v => v.Id, v => v.CategoryId, cancellationToken);
        foreach (var line in sale.Lines)
        {
            db.CommissionTransactions.Add(Guard.Domain(() => CommissionTransaction.ForSale(rule, employeeId, sale.Id, line.Id, categories[line.ProductVariantId], line.Quantity,
                line.NetAmount - line.TaxAmount, sale.BusinessDate, nowUtc, userId)));
        }
    }

    /// <summary>Takes back the commission of returned pieces, on the day of the return; the caller saves.</summary>
    public static async Task TakeBackAsync(IAppDbContext db, SaleReturn saleReturn, Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var lines = saleReturn.Lines.Select(l => l.OriginalSaleLineId).ToList();
        var entries = (await db.CommissionTransactions.AsNoTracking().Where(c => c.SaleLineId != null && lines.Contains(c.SaleLineId.Value)).ToListAsync(cancellationToken))
            .ToLookup(c => c.SaleLineId);
        var added = new List<CommissionTransaction>();
        foreach (var line in saleReturn.Lines)
        {
            if (entries[line.OriginalSaleLineId].SingleOrDefault(e => e.Kind == CommissionKind.Sale) is { } earned)
            {
                var before = entries[line.OriginalSaleLineId].Where(e => e.Kind == CommissionKind.Return).Concat(added.Where(a => a.SaleLineId == line.OriginalSaleLineId)).ToList();
                added.Add(Guard.Domain(() => CommissionTransaction.ForReturn(earned, before, saleReturn.Id, line.Id, line.Quantity, saleReturn.BusinessDate, nowUtc, userId)));
            }
        }

        db.CommissionTransactions.AddRange(added);
    }

    /// <summary>Sales and returns of some days, each credited to the salesperson of the sale (null: none was chosen).</summary>
    public static async Task<List<StaffSale>> SalesAsync(IAppDbContext db, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var sold = await (from l in db.SaleLines.AsNoTracking()
                          join s in db.Sales.AsNoTracking() on l.SaleId equals s.Id
                          where s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to
                          select new { s.SalespersonEmployeeId, s.BusinessDate, s.Id, l.Quantity, l.NetAmount, l.TaxAmount }).ToListAsync(cancellationToken);
        var back = await (from l in db.SaleReturnLines.AsNoTracking()
                          join r in db.SaleReturns.AsNoTracking() on l.SaleReturnId equals r.Id
                          join s in db.Sales.AsNoTracking() on r.OriginalSaleId equals s.Id
                          where r.Status == DocumentStatus.Posted && r.BusinessDate >= @from && r.BusinessDate <= to
                          select new { s.SalespersonEmployeeId, r.BusinessDate, s.Id, l.Quantity, l.RefundAmount, l.TaxAmount }).ToListAsync(cancellationToken);
        return
        [
            .. sold.Select(l => new StaffSale(l.SalespersonEmployeeId, l.BusinessDate, l.Id, l.Quantity, l.NetAmount - l.TaxAmount)),
            .. back.Select(l => new StaffSale(l.SalespersonEmployeeId, l.BusinessDate, l.Id, -l.Quantity, l.TaxAmount - l.RefundAmount)),
        ];
    }

    /// <summary>The target of each employee in a month: the latest one set for that month or before.</summary>
    public static async Task<ILookup<Guid, SalesTarget>> TargetsAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        (await db.SalesTargets.AsNoTracking().Where(t => t.EmployeeId != null).ToListAsync(cancellationToken)).ToLookup(t => t.EmployeeId!.Value);

    public static decimal TargetOf(IEnumerable<SalesTarget> targets, DateOnly month) =>
        targets.Where(t => t.PeriodStart <= month).MaxBy(t => t.PeriodStart)?.TargetAmount ?? 0;

    /// <summary>What can be approved for each employee for sales up to the end of <paramref name="month"/>. Employees without any entry are left out.</summary>
    public static async Task<Dictionary<Guid, CommissionDue>> DueAsync(IAppDbContext db, DateOnly month, DateOnly today, Guid? employeeId, CancellationToken cancellationToken)
    {
        var end = Months.End(month);
        var ledger = db.CommissionTransactions.AsNoTracking().Where(c => c.BusinessDate <= end && (employeeId == null || c.EmployeeId == employeeId));
        var earned = await ledger.GroupBy(c => c.EmployeeId).Select(g => new { g.Key, Amount = g.Sum(c => c.CommissionAmount) })
            .ToDictionaryAsync(g => g.Key, g => g.Amount, cancellationToken);
        var approved = (await Effective(db).Where(p => p.Kind == EmployeePayKind.Commission && (employeeId == null || p.EmployeeId == employeeId))
            .Select(p => new { p.EmployeeId, p.Amount }).ToListAsync(cancellationToken)).ToLookup(p => p.EmployeeId, p => p.Amount);

        var first = Months.Start(month).AddMonths(1 - BonusMonths);
        var months = await ledger.Where(c => c.BusinessDate >= first && c.Kind != CommissionKind.Correction && c.Kind != CommissionKind.Return)
            .Select(c => new { c.EmployeeId, c.Kind, c.BusinessDate, c.OccurredAtUtc, c.CommissionRuleId, c.CommissionAmount }).ToListAsync(cancellationToken);
        var rules = await db.CommissionRules.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.TargetBonus, cancellationToken);
        var targets = await TargetsAsync(db, cancellationToken);
        var candidates = months.GroupBy(c => (c.EmployeeId, Month: Months.Start(c.BusinessDate)))
            .Where(g => Months.End(g.Key.Month) < today && g.Where(c => c.Kind != CommissionKind.Sale).Sum(c => c.CommissionAmount) == 0)
            .Select(g => (g.Key.EmployeeId, g.Key.Month, RuleId: g.Where(c => c.Kind == CommissionKind.Sale).MaxBy(c => c.OccurredAtUtc)?.CommissionRuleId,
                Target: TargetOf(targets[g.Key.EmployeeId], g.Key.Month)))
            .Where(c => c.RuleId is { } id && rules[id] > 0 && c.Target > 0).ToList();
        var bonuses = new List<(Guid EmployeeId, BonusDue Bonus)>();
        foreach (var group in candidates.GroupBy(c => c.Month))
        {
            var sales = (await SalesAsync(db, group.Key, Months.End(group.Key), cancellationToken)).ToLookup(s => s.EmployeeId, s => s.Amount);
            bonuses.AddRange(group.Where(c => sales[c.EmployeeId].Sum() >= c.Target).Select(c => (c.EmployeeId, new BonusDue(c.Month, c.RuleId!.Value, rules[c.RuleId.Value]))));
        }

        var due = bonuses.ToLookup(b => b.EmployeeId, b => b.Bonus);
        return earned.Keys.Union(approved.Select(a => a.Key))
            .ToDictionary(id => id, id => new CommissionDue(earned.GetValueOrDefault(id), approved[id].Sum(), [.. due[id].OrderBy(b => b.Month)]));
    }

    /// <summary>Salaries recorded and commission approved that were not taken back.</summary>
    public static IQueryable<EmployeePay> Effective(IAppDbContext db) =>
        db.EmployeePays.AsNoTracking().Where(p => p.ReversesPayId == null && !db.EmployeePays.Any(r => r.ReversesPayId == p.Id));

    /// <summary>
    /// When the reversed expense was a salary or commission: takes that back too, with the bonuses it gave, so the month can
    /// be done again. Called by the reversal of the expense, inside its transaction; the caller saves.
    /// </summary>
    public static async Task ReversePayAsync(IAppDbContext db, Guid expenseId, Guid reversingExpenseId, string reason, AuthenticatedUser user, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (await db.EmployeePays.AsNoTracking().SingleOrDefaultAsync(p => p.ExpenseId == expenseId, cancellationToken) is not { } pay)
        {
            return;
        }

        var reversal = Guard.Domain(() => EmployeePay.Reversal(pay, reversingExpenseId, reason.Length > EmployeePay.NoteMaxLength ? reason[..EmployeePay.NoteMaxLength] : reason, nowUtc, user.UserId));
        db.EmployeePays.Add(reversal);
        foreach (var bonus in await db.CommissionTransactions.AsNoTracking().Where(c => c.EmployeePayId == pay.Id).ToListAsync(cancellationToken))
        {
            db.CommissionTransactions.Add(Guard.Domain(() => CommissionTransaction.Bonus(bonus.EmployeeId, bonus.CommissionRuleId, reversal, -bonus.CommissionAmount, bonus.BusinessDate,
                "Approval taken back", nowUtc, user.UserId)));
        }

        var employee = await db.Employees.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == pay.EmployeeId, cancellationToken);
        AuditTrail.Record(db, nowUtc, user, AuditActions.EmployeePayReversed, nameof(Employee), employee.Id.ToString(),
            $"{(pay.Kind == EmployeePayKind.Salary ? "Salary" : "Commission")} of {employee.Code} ({employee.FullName}) for {Months.Name(pay.Month)} taken back.");
    }
}

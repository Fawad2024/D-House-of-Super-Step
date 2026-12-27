using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Expenses;

public enum ExpenseReportKind
{
    Daily = 0,
    Monthly = 1,
    Annual = 2,
    Categories = 3,
    PaymentMethods = 4,
    BudgetVersusActual = 5,
    Unpaid = 6,
    Trends = 7,
    MoneyOut = 8,
}

/// <summary>What a report needs to be told: a period, one month, one year, or nothing.</summary>
public enum ExpenseReportPeriod
{
    Range = 0,
    Month = 1,
    Year = 2,
    Now = 3,
}

public sealed record ExpenseReportInfo(ExpenseReportKind Kind, string Name, string Description, ExpenseReportPeriod Period);

/// <summary>One amount of operating expenses on its day; a reversal is negative.</summary>
/// <param name="CategoryId">Null for expenses paid out on the Cash and Shifts page, which have no category.</param>
internal sealed record ExpenseFigure(Guid? ExpenseId, Guid BranchId, DateOnly Date, Guid? CategoryId, string Category, string Description, string? Payee, string? Number,
    decimal Amount);

/// <summary>
/// The operating expenses of a period: every recorded voucher (paid or not) and the expenses paid out on the Cash and
/// Shifts page. A voucher paid from the drawer is counted once, as the voucher. Stock, supplier payments and the
/// owner's money are never in here.
/// </summary>
internal static class ExpenseFigures
{
    public static async Task<List<ExpenseFigure>> LoadAsync(IAppDbContext db, DisplayTimeZone timeZone, ExpenseAccess access, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var vouchers = await access.Apply(db.Expenses.AsNoTracking(), db)
            .Where(e => e.Status == DocumentStatus.Posted && e.ExpenseDate >= from && e.ExpenseDate <= to)
            .Select(e => new { e.Id, e.BranchId, e.ExpenseDate, e.ExpenseCategoryId, e.Description, e.Payee, e.Number, e.Amount, e.ReversesExpenseId, e.PostedAtUtc })
            .ToListAsync(cancellationToken);
        var names = await db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        List<ExpenseFigure> figures =
        [
            .. vouchers.OrderBy(v => v.ExpenseDate).ThenBy(v => v.PostedAtUtc).Select(v => new ExpenseFigure(v.Id, v.BranchId, v.ExpenseDate, v.ExpenseCategoryId,
                names.GetValueOrDefault(v.ExpenseCategoryId) ?? "Unknown", v.Description, v.Payee, v.Number, v.ReversesExpenseId is null ? v.Amount : -v.Amount)),
        ];
        if (access.All)
        {
            figures.AddRange(await TillAsync(db, timeZone, from, to, cancellationToken));
        }

        return figures;
    }

    /// <summary>Expenses paid out on the Cash and Shifts page, without those that are part of a voucher.</summary>
    public static async Task<List<ExpenseFigure>> TillAsync(IAppDbContext db, DisplayTimeZone timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (startUtc, _) = timeZone.LocalDayToUtcRange(from);
        var (_, endUtc) = timeZone.LocalDayToUtcRange(to);
        var rows = await (
            from m in db.CashMovements.AsNoTracking()
            join s in db.CashierShifts.AsNoTracking() on m.CashierShiftId equals s.Id
            where m.Type == CashMovementType.Expense && m.OccurredAtUtc >= startUtc && m.OccurredAtUtc < endUtc
                && !db.ExpensePayments.Any(p => p.CashMovementId == m.Id || (m.ReversesMovementId != null && p.CashMovementId == m.ReversesMovementId))
            select new { m.OccurredAtUtc, s.BranchId, s.Number, m.Reason, m.Reference, m.Amount, m.ReversesMovementId }).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.OccurredAtUtc).Select(r => new ExpenseFigure(null, r.BranchId, DateOnly.FromDateTime(timeZone.ToLocal(r.OccurredAtUtc)), null,
            ExpenseText.TillCategory, r.Reason, r.Reference, r.Number, r.ReversesMovementId is null ? r.Amount : -r.Amount))];
    }
}

/// <summary>The operations of <see cref="ExpenseReportService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IExpenseReportService
{
    Task<ReportTable> RunAsync(ExpenseReportKind kind, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task ExportAsync(ExpenseReportKind kind, DateOnly from, DateOnly to, Stream destination, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<(string Category, decimal Amount)>> GetCategoryTotalsAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}

/// <summary>
/// Expense reports, read from the recorded vouchers. Private categories are left out (with a note) for people who may
/// not see them, so totals never give a salary away.
/// </summary>
public sealed class ExpenseReportService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    IReportExporter exporter,
    ILogger<ExpenseReportService> logger) : IExpenseReportService
{
    public const int MaxDays = 366;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static IReadOnlyList<ExpenseReportInfo> Catalog { get; } =
    [
        new(ExpenseReportKind.Daily, "Daily expenses", "Every expense of a day or a few days, one by one.", ExpenseReportPeriod.Range),
        new(ExpenseReportKind.Monthly, "Monthly expenses", "The total of each day of a month.", ExpenseReportPeriod.Month),
        new(ExpenseReportKind.Annual, "Annual expenses", "Each category month by month for a whole year.", ExpenseReportPeriod.Year),
        new(ExpenseReportKind.Categories, "Expenses by category", "What the shop spends most on.", ExpenseReportPeriod.Range),
        new(ExpenseReportKind.PaymentMethods, "Expenses by way of paying", "How the money was paid: cash, petty cash, bank or wallet.", ExpenseReportPeriod.Range),
        new(ExpenseReportKind.BudgetVersusActual, "Budget and actual", "The budget of each category against what was spent.", ExpenseReportPeriod.Month),
        new(ExpenseReportKind.Unpaid, "Unpaid expenses", "Bills that still have to be paid, oldest first.", ExpenseReportPeriod.Now),
        new(ExpenseReportKind.Trends, "Expense trends", "The last 12 months side by side, up to the month you choose.", ExpenseReportPeriod.Month),
        new(ExpenseReportKind.MoneyOut, "Where the money went",
            "Expenses, stock, freight, supplier payments and the owner's money, kept apart. Only the first one is an expense.", ExpenseReportPeriod.Range),
    ];

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime));

    /// <summary>Runs a report. Reports for a month or year use the month or year of <paramref name="from"/>.</summary>
    public async Task<ReportTable> RunAsync(ExpenseReportKind kind, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.AccountsViewExpenses);
        var info = Catalog.SingleOrDefault(c => c.Kind == kind) ?? throw new AppValidationException("Choose a report.");
        (from, to) = info.Period switch
        {
            ExpenseReportPeriod.Month => (new DateOnly(from.Year, from.Month, 1), new DateOnly(from.Year, from.Month, 1).AddMonths(1).AddDays(-1)),
            ExpenseReportPeriod.Year => (new DateOnly(from.Year, 1, 1), new DateOnly(from.Year, 12, 31)),
            ExpenseReportPeriod.Now => (Today, Today),
            _ => (from, to),
        };
        if (to < from)
        {
            throw new AppValidationException("The end date must be on or after the start date.");
        }

        if (to.DayNumber - from.DayNumber >= MaxDays)
        {
            throw new AppValidationException($"Choose a period of at most {MaxDays} days.");
        }

        await using var db = dbFactory.CreateDbContext();
        var access = ExpenseAccess.Of(session);
        var table = kind switch
        {
            ExpenseReportKind.Daily => await DailyAsync(db, access, from, to, cancellationToken),
            ExpenseReportKind.Monthly => Monthly(await FiguresAsync(db, access, from, to, cancellationToken), from, to, Today),
            ExpenseReportKind.Annual => Annual(await FiguresAsync(db, access, from, to, cancellationToken), from.Year),
            ExpenseReportKind.Categories => Categories(await FiguresAsync(db, access, from, to, cancellationToken), from, to),
            ExpenseReportKind.PaymentMethods => await PaymentMethodsAsync(db, access, from, to, cancellationToken),
            ExpenseReportKind.BudgetVersusActual => await BudgetAsync(db, access, from, cancellationToken),
            ExpenseReportKind.Unpaid => await UnpaidAsync(db, access, cancellationToken),
            ExpenseReportKind.Trends => Trends(await FiguresAsync(db, access, from.AddMonths(-11), to, cancellationToken), from),
            _ => await MoneyOutAsync(db, session, access, from, to, cancellationToken),
        };
        return access.HiddenNote is { } hidden ? table with { Note = string.Join(" ", new[] { table.Note, hidden }.Where(n => n is not null)) } : table;
    }

    public async Task ExportAsync(ExpenseReportKind kind, DateOnly from, DateOnly to, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        userContext.Demand(Permissions.DataExport);
        var report = await RunAsync(kind, from, to, cancellationToken);
        exporter.Write(report, destination);
        logger.LogInformation("{User} exported the {Report} report ({Rows} rows)", userContext.CurrentUser?.Username, report.Title, report.Rows.Count);
    }

    /// <summary>What was spent in each category in a period, largest first (for the page's overview).</summary>
    public async Task<IReadOnlyList<(string Category, decimal Amount)>> GetCategoryTotalsAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var access = ExpenseAccess.Of(userContext.Demand(Permissions.AccountsViewExpenses));
        await using var db = dbFactory.CreateDbContext();
        return [.. (await FiguresAsync(db, access, from, to, cancellationToken)).GroupBy(f => f.Category).Select(g => (g.Key, Amount: g.Sum(f => f.Amount)))
            .Where(g => g.Amount != 0).OrderByDescending(g => g.Amount)];
    }

    // ------------------------------------------------------------------ the reports

    private Task<List<ExpenseFigure>> FiguresAsync(IAppDbContext db, ExpenseAccess access, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        ExpenseFigures.LoadAsync(db, displayTimeZone, access, from, to, cancellationToken);

    private async Task<ReportTable> DailyAsync(IAppDbContext db, ExpenseAccess access, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var figures = await FiguresAsync(db, access, from, to, cancellationToken);
        var paidBy = await PaidByAsync(db, from, to, cancellationToken);
        var rows = figures.Select(f => new object?[]
        {
            Day(f.Date), f.Number, f.Category, f.Description, f.Payee,
            f.ExpenseId is { } id ? paidBy.GetValueOrDefault(id) ?? "Not paid yet" : ExpenseText.PaidBy(string.Empty, CashSource.Drawer), f.Amount,
        }).ToList();
        return new ReportTable("Daily expenses", Period(from, to),
            [new("Date", ReportColumnKind.Date), new("Voucher"), new("Category"), new("What for"), new("Paid to"), new("Paid by"), new("Amount", ReportColumnKind.Money)], rows,
            ["Total", null, null, null, null, null, figures.Sum(f => f.Amount)]);
    }

    /// <summary>How each recorded expense of a period was paid; unpaid ones are missing.</summary>
    private static async Task<Dictionary<Guid, string>> PaidByAsync(IAppDbContext db, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        (await (
            from p in db.ExpensePayments.AsNoTracking()
            join e in db.Expenses.AsNoTracking() on p.ExpenseId equals e.Id
            join m in db.PaymentMethods.IgnoreQueryFilters().AsNoTracking() on p.PaymentMethodId equals m.Id
            where e.ExpenseDate >= @from && e.ExpenseDate <= to
            select new { e.Id, m.Name, p.CashSource }).ToListAsync(cancellationToken)).ToDictionary(p => p.Id, p => ExpenseText.PaidBy(p.Name, p.CashSource));

    private static ReportTable Monthly(List<ExpenseFigure> figures, DateOnly from, DateOnly to, DateOnly today)
    {
        var days = figures.GroupBy(f => f.Date).OrderBy(g => g.Key).ToList();
        var rows = new List<object?[]>();
        var running = 0m;
        foreach (var day in days)
        {
            running += day.Sum(f => f.Amount);
            rows.Add([Day(day.Key), day.Count(), day.GroupBy(f => f.Category).OrderByDescending(g => g.Sum(f => f.Amount)).First().Key, day.Sum(f => f.Amount), running]);
        }

        return new ReportTable("Monthly expenses", Month(from),
            [new("Date", ReportColumnKind.Date), new("Expenses", ReportColumnKind.Number), new("Largest category"), new("Amount", ReportColumnKind.Money),
                new("Month so far", ReportColumnKind.Money)],
            rows, ["Total", figures.Count, null, figures.Sum(f => f.Amount), null],
            days.Count == 0 ? null : from <= today && today < to
                ? $"{Rupees(figures.Sum(f => f.Amount) / today.Day)} a day on average so far this month."
                : $"{Rupees(figures.Sum(f => f.Amount) / to.Day)} a day on average over the month.");
    }

    private static ReportTable Annual(List<ExpenseFigure> figures, int year)
    {
        var columns = new List<ReportColumn> { new("Category") };
        columns.AddRange(Enumerable.Range(1, 12).Select(m => new ReportColumn(new DateOnly(year, m, 1).ToString("MMM", Invariant), ReportColumnKind.Money)));
        columns.Add(new ReportColumn("Year", ReportColumnKind.Money));
        object?[] Row(string name, IReadOnlyCollection<ExpenseFigure> items) =>
            [name, .. Enumerable.Range(1, 12).Select(m => (object?)items.Where(f => f.Date.Month == m).Sum(f => f.Amount)), items.Sum(f => f.Amount)];
        return new ReportTable("Annual expenses", $"January to December {year}", columns,
            [.. figures.GroupBy(f => f.Category).OrderByDescending(g => g.Sum(f => f.Amount)).Select(g => Row(g.Key, [.. g]))], Row("Total", figures));
    }

    private static ReportTable Categories(List<ExpenseFigure> figures, DateOnly from, DateOnly to)
    {
        var total = figures.Sum(f => f.Amount);
        return new ReportTable("Expenses by category", Period(from, to),
            [new("Category"), new("Expenses", ReportColumnKind.Number), new("Amount", ReportColumnKind.Money), new("Share (%)", ReportColumnKind.UnitCost)],
            [.. figures.GroupBy(f => f.Category).OrderByDescending(g => g.Sum(f => f.Amount))
                .Select(g => new object?[] { g.Key, g.Count(), g.Sum(f => f.Amount), Percent(g.Sum(f => f.Amount), total) })],
            ["Total", figures.Count, total, null]);
    }

    private async Task<ReportTable> PaymentMethodsAsync(IAppDbContext db, ExpenseAccess access, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var visible = access.Apply(db.Expenses.AsNoTracking(), db);
        var payments = await (
            from p in db.ExpensePayments.AsNoTracking()
            join e in visible on p.ExpenseId equals e.Id
            join m in db.PaymentMethods.IgnoreQueryFilters().AsNoTracking() on p.PaymentMethodId equals m.Id
            where p.PaidOn >= @from && p.PaidOn <= to
            select new { m.Name, m.SortOrder, p.CashSource, p.Amount, Back = e.ReversesExpenseId != null }).ToListAsync(cancellationToken);
        var till = await ExpenseFigures.TillAsync(db, displayTimeZone, from, to, cancellationToken);
        var lines = payments.Select(p => (Name: ExpenseText.PaidBy(p.Name, p.CashSource), Order: p.SortOrder * 10 + (int)(p.CashSource ?? 0), p.Amount, p.Back))
            .Concat(till.Select(t => (Name: ExpenseText.PaidBy(string.Empty, CashSource.Drawer), Order: 11, Amount: Math.Abs(t.Amount), Back: t.Amount < 0))).ToList();
        return new ReportTable("Expenses by way of paying", Period(from, to),
            [new("Paid by"), new("Payments", ReportColumnKind.Number), new("Paid", ReportColumnKind.Money), new("Put back", ReportColumnKind.Money),
                new("Net", ReportColumnKind.Money)],
            [.. lines.GroupBy(l => l.Name).OrderBy(g => g.Min(l => l.Order)).Select(g => new object?[]
                { g.Key, g.Count(l => !l.Back), g.Where(l => !l.Back).Sum(l => l.Amount), g.Where(l => l.Back).Sum(l => l.Amount), g.Sum(l => l.Back ? -l.Amount : l.Amount) })],
            ["Total", lines.Count(l => !l.Back), lines.Where(l => !l.Back).Sum(l => l.Amount), lines.Where(l => l.Back).Sum(l => l.Amount),
                lines.Sum(l => l.Back ? -l.Amount : l.Amount)],
            "Counted on the day the money was paid. Bills not paid yet are not included.");
    }

    private async Task<ReportTable> BudgetAsync(IAppDbContext db, ExpenseAccess access, DateOnly month, CancellationToken cancellationToken)
    {
        var lines = (await ExpenseSetupService.BudgetAsync(db, displayTimeZone, access, month, cancellationToken)).Where(l => l.Budget != 0 || l.Spent != 0).ToList();
        var withoutBudget = lines.Where(l => l.Budget == 0).Sum(l => l.Spent);
        return new ReportTable("Budget and actual", Month(month),
            [new("Category"), new("Budget", ReportColumnKind.Money), new("Spent", ReportColumnKind.Money), new("Left", ReportColumnKind.Money),
                new("Used (%)", ReportColumnKind.UnitCost), new("Result")],
            [.. lines.Select(l => new object?[]
            {
                l.Category, l.Budget, l.Spent, l.Left, l.Budget == 0 ? null : Percent(l.Spent, l.Budget),
                l.Budget == 0 ? "No budget" : l.Spent > l.Budget ? "Over budget" : "Within budget",
            })],
            ["Total", lines.Sum(l => l.Budget), lines.Sum(l => l.Spent), lines.Sum(l => l.Left), null, null],
            withoutBudget == 0 ? null : $"{Rupees(withoutBudget)} was spent in categories without a budget.");
    }

    private async Task<ReportTable> UnpaidAsync(IAppDbContext db, ExpenseAccess access, CancellationToken cancellationToken)
    {
        var today = Today;
        var names = await db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var rows = (await ExpenseService.Unpaid(access.Apply(db.Expenses.AsNoTracking(), db), db).ToListAsync(cancellationToken))
            .OrderBy(e => e.DueDate ?? e.ExpenseDate).ThenBy(e => e.Number, StringComparer.Ordinal).ToList();
        return new ReportTable("Unpaid expenses", $"As at {ExpenseText.Day(today)}",
            [new("Voucher"), new("Bill date", ReportColumnKind.Date), new("Pay by", ReportColumnKind.Date), new("Days late", ReportColumnKind.Number), new("Category"),
                new("What for"), new("Pay to"), new("Amount", ReportColumnKind.Money)],
            [.. rows.Select(e => new object?[]
            {
                e.Number, Day(e.ExpenseDate), e.DueDate is { } due ? Day(due) : null, e.DueDate is { } d && d < today ? today.DayNumber - d.DayNumber : null,
                names.GetValueOrDefault(e.ExpenseCategoryId), e.Description, e.Payee, e.Amount,
            })],
            ["Total", null, null, null, null, null, null, rows.Sum(e => e.Amount)],
            rows.Count == 0 ? "Nothing to pay: every recorded bill is paid." : null);
    }

    private static ReportTable Trends(List<ExpenseFigure> figures, DateOnly last)
    {
        var rows = new List<object?[]>();
        decimal? previous = null;
        for (var i = -11; i <= 0; i++)
        {
            var month = new DateOnly(last.Year, last.Month, 1).AddMonths(i);
            var items = figures.Where(f => f.Date.Year == month.Year && f.Date.Month == month.Month).ToList();
            var amount = items.Sum(f => f.Amount);
            rows.Add([
                Month(month), items.Count, amount, previous is { } p ? amount - p : null, previous is { } q && q != 0 ? Percent(amount - q, q) : null,
                items.GroupBy(f => f.Category).OrderByDescending(g => g.Sum(f => f.Amount)).Select(g => g.Key).FirstOrDefault(),
            ]);
            previous = amount;
        }

        var months = rows.Select(r => (decimal)r[2]!).Where(a => a != 0).ToList();
        return new ReportTable("Expense trends", $"12 months to {Month(last)}",
            [new("Month"), new("Expenses", ReportColumnKind.Number), new("Amount", ReportColumnKind.Money), new("Change", ReportColumnKind.Money),
                new("Change (%)", ReportColumnKind.UnitCost), new("Largest category")],
            rows, ["Total", figures.Count, figures.Sum(f => f.Amount), null, null, null],
            months.Count == 0 ? null : $"Average of the months with expenses: {Rupees(months.Average())}.");
    }

    /// <summary>
    /// Keeps the kinds of money apart. Only operating expenses lower the profit of the period; stock becomes a cost when
    /// it is sold, paying a supplier settles what is owed for it, and the owner's money is not the shop's cost or income.
    /// </summary>
    private async Task<ReportTable> MoneyOutAsync(IAppDbContext db, AuthenticatedUser session, ExpenseAccess access, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var rows = new List<object?[]>
        {
            new object?[] { "Operating expenses", (await FiguresAsync(db, access, from, to, cancellationToken)).Sum(f => f.Amount), "Yes", "Running the shop: rent, salaries, electricity…" },
        };
        var notes = new List<string>();
        if (session.HasPermission(Permissions.PurchasingViewSupplierCost))
        {
            var receipts = await db.GoodsReceipts.AsNoTracking().Where(r => r.Status == DocumentStatus.Posted && r.ReceivedDate >= from && r.ReceivedDate <= to)
                .Select(r => new { r.LandedTotal, r.FreightAmount }).ToListAsync(cancellationToken);
            var paid = await Reports.PurchaseReports.PaymentEntries(db, from, to).Select(e => new { e.Debit, e.Credit }).ToListAsync(cancellationToken);
            rows.Add(["Stock bought", receipts.Sum(r => r.LandedTotal - r.FreightAmount), "No", "Goods received. They become a cost when they are sold."]);
            rows.Add(["Freight on stock", receipts.Sum(r => r.FreightAmount), "No", "Part of the cost of the goods, entered on the purchase."]);
            rows.Add(["Paid to suppliers", paid.Sum(p => p.Debit - p.Credit), "No", "Pays for stock already counted above."]);
        }
        else
        {
            notes.Add("Stock and supplier figures are left out: you may not see purchase costs.");
        }

        if (session.HasPermission(Permissions.AccountsOwnerMoney))
        {
            var owner = await OwnerMoneyService.ItemsAsync(db, displayTimeZone, from, to, cancellationToken);
            var pocket = (await (
                from p in db.ExpensePayments.AsNoTracking()
                join e in db.Expenses.AsNoTracking() on p.ExpenseId equals e.Id
                where p.CashSource == CashSource.OwnersPocket && p.PaidOn >= @from && p.PaidOn <= to
                select new { p.Amount, Back = e.ReversesExpenseId != null }).ToListAsync(cancellationToken)).Sum(p => p.Back ? -p.Amount : p.Amount);
            rows.Add(["Owner took money out", owner.Where(o => o.Kind == OwnerMoneyKind.Drawing).Sum(o => o.Amount), "No", "Drawings: the owner's own use."]);
            rows.Add(["Owner put money in", owner.Where(o => o.Kind == OwnerMoneyKind.Contribution).Sum(o => o.Amount) + pocket, "No",
                "Capital, including expenses the owner paid from their own pocket."]);
        }
        else
        {
            notes.Add("The owner's money is left out: you may not see it.");
        }

        return new ReportTable("Where the money went", Period(from, to),
            [new("Kind"), new("Amount", ReportColumnKind.Money), new("Is it an expense?"), new("What it means")], rows, null, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    // ------------------------------------------------------------------ helpers

    private static DateTime Day(DateOnly date) => date.ToDateTime(TimeOnly.MinValue);

    private static string Month(DateOnly date) => date.ToString("MMMM yyyy", Invariant);

    private static string Period(DateOnly from, DateOnly to) => from == to ? ExpenseText.Day(from) : $"{ExpenseText.Day(from)} to {ExpenseText.Day(to)}";

    private static string Rupees(decimal amount) => ExpenseText.Rs(Money.Round(amount));

    private static object? Percent(decimal part, decimal whole) => whole == 0 ? null : Math.Round(part * 100m / whole, 1, MidpointRounding.AwayFromZero);
}

using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Employees;

public enum EmployeeReportKind
{
    Sales = 0,
    Attendance = 1,
    Targets = 2,
    CommissionPayable = 3,
    CommissionPaid = 4,
    Salaries = 5,
    Performance = 6,
}

public sealed record EmployeeReportInfo(EmployeeReportKind Kind, string Name, string Description)
{
    /// <summary>True for reports that only people who may see salaries can open.</summary>
    public bool NeedsSalaries => Kind is EmployeeReportKind.CommissionPayable or EmployeeReportKind.CommissionPaid or EmployeeReportKind.Salaries;

    public override string ToString() => Name;
}

/// <summary>The operations of <see cref="EmployeeReportService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IEmployeeReportService
{
    Task<ReportTable> RunAsync(EmployeeReportKind kind, DateOnly from, DateOnly to, Guid? employeeId = null, CancellationToken cancellationToken = default);
    Task ExportAsync(EmployeeReportKind kind, DateOnly from, DateOnly to, Guid? employeeId, Stream destination, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reports about the staff of the branches a person works in. Sales are without sales tax and count for the salesperson
/// chosen on the bill; returned items are taken off on the day they came back.
/// </summary>
public sealed class EmployeeReportService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    IReportExporter exporter,
    ILogger<EmployeeReportService> logger) : IEmployeeReportService
{
    /// <summary>The longest period of a report by month.</summary>
    private const int MaxMonths = 36;

    public static IReadOnlyList<EmployeeReportInfo> Catalog { get; } =
    [
        new(EmployeeReportKind.Sales, "Sales by employee", "What each person sold, what came back, and their average bill."),
        new(EmployeeReportKind.Attendance, "Attendance summary", "Days present, absent and on leave for each person."),
        new(EmployeeReportKind.Targets, "Sales targets", "Each month's sales against the target, for every month that touches these dates."),
        new(EmployeeReportKind.Performance, "Employee performance", "Sales, target, average bill and attendance side by side, best seller first."),
        new(EmployeeReportKind.CommissionPayable, "Commission to pay", "What is still to be approved or paid to each person, for sales up to the end date."),
        new(EmployeeReportKind.CommissionPaid, "Commission paid", "Every payment of commission, with its voucher."),
        new(EmployeeReportKind.Salaries, "Salary expense", "Salaries in the accounts, with additions, deductions and whether they are paid."),
    ];

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime));

    public async Task<ReportTable> RunAsync(EmployeeReportKind kind, DateOnly from, DateOnly to, Guid? employeeId = null, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.EmployeesView);
        var info = Catalog.FirstOrDefault(r => r.Kind == kind) ?? throw new AppValidationException("Choose a report.");
        if (info.NeedsSalaries)
        {
            userContext.Demand(Permissions.AccountsViewSalaries);
        }

        if (to < from)
        {
            throw new AppValidationException("The end date must be on or after the start date.");
        }

        await using var db = dbFactory.CreateDbContext();
        var (_, branches) = await EmployeeService.ScopeAsync(db, session.UserId, cancellationToken);
        var scope = new Scope(db, branches, await StaffAsync(db, branches, employeeId, cancellationToken), from, to, employeeId);
        return kind switch
        {
            EmployeeReportKind.Sales => await SalesAsync(scope, cancellationToken),
            EmployeeReportKind.Attendance => await AttendanceAsync(scope, cancellationToken),
            EmployeeReportKind.Targets => await TargetsAsync(scope, cancellationToken),
            EmployeeReportKind.CommissionPayable => await PayableAsync(scope, cancellationToken),
            EmployeeReportKind.CommissionPaid => await PaidAsync(scope, cancellationToken),
            EmployeeReportKind.Salaries => await SalariesAsync(scope, cancellationToken),
            _ => await PerformanceAsync(scope, session.HasPermission(Permissions.AccountsViewSalaries), cancellationToken),
        };
    }

    public async Task ExportAsync(EmployeeReportKind kind, DateOnly from, DateOnly to, Guid? employeeId, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        userContext.Demand(Permissions.DataExport);
        var report = await RunAsync(kind, from, to, employeeId, cancellationToken);
        exporter.Write(report, destination);
        logger.LogInformation("{User} exported the {Report} report ({Rows} rows)", userContext.CurrentUser?.Username, report.Title, report.Rows.Count);
    }

    private sealed record Scope(IAppDbContext Db, IReadOnlyList<Branch> Branches, IReadOnlyList<Employee> Staff, DateOnly From, DateOnly To, Guid? EmployeeId)
    {
        public string Period => From == To ? Ledger.Day(From) : $"{Ledger.Day(From)} to {Ledger.Day(To)}";

        /// <summary>The staff who worked here in the period.</summary>
        public IEnumerable<Employee> Working => Staff.Where(e => e.JoinedOn <= To && (e.LeftOn is null || e.LeftOn >= From));
    }

    private static async Task<List<Employee>> StaffAsync(IAppDbContext db, IReadOnlyList<Branch> branches, Guid? employeeId, CancellationToken cancellationToken) =>
        [.. (await db.Employees.AsNoTracking().Where(e => employeeId == null || e.Id == employeeId).ToListAsync(cancellationToken))
            .Where(e => branches.Any(b => b.Id == e.BranchId)).OrderBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>What a person sold, from the lines credited to them.</summary>
    private sealed record Figures(int Bills, int Pieces, decimal Sold, int PiecesBack, decimal Back)
    {
        public decimal Net => Sold - Back;
        public decimal? Average => Bills == 0 ? null : Money.Round(Sold / Bills);

        public static Figures Of(IEnumerable<StaffSale> lines)
        {
            var all = lines.ToList();
            var sold = all.Where(l => l.Pieces > 0).ToList();
            var back = all.Where(l => l.Pieces < 0).ToList();
            return new Figures(sold.Select(l => l.SaleId).Distinct().Count(), sold.Sum(l => l.Pieces), sold.Sum(l => l.Amount), -back.Sum(l => l.Pieces), -back.Sum(l => l.Amount));
        }
    }

    private static async Task<ReportTable> SalesAsync(Scope scope, CancellationToken cancellationToken)
    {
        var sales = await CommissionPosting.SalesAsync(scope.Db, scope.From, scope.To, cancellationToken);
        var byPerson = sales.ToLookup(s => s.EmployeeId);
        var rows = scope.Staff.Where(e => e.IsActive || byPerson[e.Id].Any()).Select(e => (e.Code, Name: e.FullName, Figures: Figures.Of(byPerson[e.Id])))
            .OrderByDescending(r => r.Figures.Net).ToList();
        if (scope.EmployeeId is null && byPerson[null].Any())
        {
            rows.Add((string.Empty, "No salesperson chosen", Figures.Of(byPerson[null])));
        }

        var net = rows.Sum(r => r.Figures.Net);
        return new ReportTable("Sales by employee", scope.Period,
            [
                new("Employee"), new("ID"), new("Bills", ReportColumnKind.Number), new("Pieces", ReportColumnKind.Number), new("Sold", ReportColumnKind.Money),
                new("Pieces back", ReportColumnKind.Number), new("Returned", ReportColumnKind.Money), new("Sales kept", ReportColumnKind.Money), new("Average bill", ReportColumnKind.Money),
                new("Share"),
            ],
            [.. rows.Select(r => new object?[]
            {
                r.Name, r.Code, r.Figures.Bills, r.Figures.Pieces, r.Figures.Sold, r.Figures.PiecesBack, r.Figures.Back, r.Figures.Net, r.Figures.Average,
                net > 0 ? Percent(r.Figures.Net * 100m / net) : null,
            })],
            ["Total", null, rows.Sum(r => r.Figures.Bills), rows.Sum(r => r.Figures.Pieces), rows.Sum(r => r.Figures.Sold), rows.Sum(r => r.Figures.PiecesBack),
                rows.Sum(r => r.Figures.Back), net, null, null],
            "After discounts and without sales tax. Returned items are taken off the person who sold them, on the day they came back.");
    }

    private async Task<ReportTable> AttendanceAsync(Scope scope, CancellationToken cancellationToken)
    {
        var to = scope.To > Today && scope.From <= Today ? Today : scope.To;
        var staff = scope.Working.ToList();
        var days = await AttendanceRules.CountAsync(scope.Db, staff, scope.From, to, cancellationToken);
        return new ReportTable("Attendance summary", $"{Ledger.Day(scope.From)} to {Ledger.Day(to)}",
            [
                new("Employee"), new("ID"), new("Present", ReportColumnKind.Number), new("Half days", ReportColumnKind.Number), new("Absent", ReportColumnKind.Number),
                new("Paid leave", ReportColumnKind.Number), new("Unpaid leave", ReportColumnKind.Number), new("Off / holiday", ReportColumnKind.Number),
                new("Not marked", ReportColumnKind.Number), new("Attendance"),
            ],
            [.. staff.Select(e => (Employee: e, Days: days[e.Id])).Select(r => new object?[]
            {
                r.Employee.FullName, r.Employee.Code, r.Days.Present, r.Days.HalfDays, r.Days.Absent, r.Days.PaidLeave, r.Days.UnpaidLeave, r.Days.Holidays, r.Days.NotMarked,
                r.Days.Percent is { } percent ? Percent(percent) : null,
            })],
            Note: "Attendance is the part of the marked working days the person was here; paid leave and days off do not count against them.");
    }

    private static List<DateOnly> MonthsOf(Scope scope)
    {
        var months = new List<DateOnly>();
        for (var month = Months.Start(scope.From); month <= scope.To; month = month.AddMonths(1))
        {
            months.Add(month);
        }

        return months.Count <= MaxMonths ? months : throw new AppValidationException($"Choose at most {MaxMonths} months.");
    }

    private async Task<ReportTable> TargetsAsync(Scope scope, CancellationToken cancellationToken)
    {
        var rows = new List<object?[]>();
        foreach (var month in MonthsOf(scope).OrderDescending())
        {
            foreach (var row in (await EmployeeService.TargetRowsAsync(scope.Db, scope.Branches, month, cancellationToken))
                         .Where(r => (scope.EmployeeId is null || r.EmployeeId == scope.EmployeeId) && (r.Target > 0 || r.Sales != 0)))
            {
                rows.Add(
                [
                    Months.Name(month), row.FullName, row.Code, row.Target > 0 ? row.Target : null, row.Sales, row.Percent is { } percent ? Percent(percent) : null,
                    row.Target > 0 ? Math.Max(row.Target - row.Sales, 0) : null,
                    row.Target == 0 ? "No target" : row.IsReached ? "Reached" : Months.End(month) < Today ? "Not reached" : "Month still runs",
                ]);
            }
        }

        return new ReportTable("Sales targets", scope.Period,
            [new("Month"), new("Employee"), new("ID"), new("Target", ReportColumnKind.Money), new("Sales", ReportColumnKind.Money), new("Reached"), new("Still to sell", ReportColumnKind.Money), new("Result")],
            rows, Note: "Whole months, after returns and without sales tax.");
    }

    private async Task<ReportTable> PayableAsync(Scope scope, CancellationToken cancellationToken)
    {
        var due = await CommissionPosting.DueAsync(scope.Db, scope.To, Today, scope.EmployeeId, cancellationToken);
        var unpaid = (await (from p in CommissionPosting.Effective(scope.Db)
                             where p.Kind == EmployeePayKind.Commission && !scope.Db.ExpensePayments.Any(x => x.ExpenseId == p.ExpenseId)
                             select new { p.EmployeeId, p.Amount }).ToListAsync(cancellationToken)).ToLookup(p => p.EmployeeId, p => p.Amount);
        var rows = scope.Staff.Select(e => (Employee: e, Due: due.GetValueOrDefault(e.Id, CommissionDue.None), Unpaid: unpaid[e.Id].Sum()))
            .Where(r => r.Due.Earned != 0 || r.Due.Approved != 0 || r.Due.Bonus != 0).ToList();
        return new ReportTable("Commission to pay", $"For sales up to {Ledger.Day(Months.End(scope.To) < Today ? Months.End(scope.To) : Today)}",
            [
                new("Employee"), new("ID"), new("Earned", ReportColumnKind.Money), new("Target bonus", ReportColumnKind.Money), new("Approved", ReportColumnKind.Money),
                new("To approve", ReportColumnKind.Money), new("Approved, not paid", ReportColumnKind.Money), new("Still to pay", ReportColumnKind.Money),
            ],
            [.. rows.Select(r => new object?[] { r.Employee.FullName, r.Employee.Code, r.Due.Earned, r.Due.Bonus, r.Due.Approved, r.Due.Payable, r.Unpaid, r.Due.Payable + r.Unpaid })],
            ["Total", null, rows.Sum(r => r.Due.Earned), rows.Sum(r => r.Due.Bonus), rows.Sum(r => r.Due.Approved), rows.Sum(r => r.Due.Payable), rows.Sum(r => r.Unpaid),
                rows.Sum(r => r.Due.Payable + r.Unpaid)],
            "Earned since the beginning, after returns. A minus means more came back than was sold since the last approval: it is taken off the next commission.");
    }

    private static async Task<ReportTable> PaidAsync(Scope scope, CancellationToken cancellationToken)
    {
        var db = scope.Db;
        var rows = await (from p in db.EmployeePays.AsNoTracking()
                          join e in db.Expenses.AsNoTracking() on p.ExpenseId equals e.Id
                          join x in db.ExpensePayments.AsNoTracking() on e.Id equals x.ExpenseId
                          where p.Kind == EmployeePayKind.Commission && x.PaidOn >= scope.From && x.PaidOn <= scope.To
                          select new { p.EmployeeId, p.Month, p.ReversesPayId, e.Number, x.PaidOn, x.PaymentMethodId, x.CashSource, x.Reference, x.Amount }).ToListAsync(cancellationToken);
        var methods = await db.PaymentMethods.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var staff = scope.Staff.ToDictionary(e => e.Id);
        var shown = rows.Where(r => staff.ContainsKey(r.EmployeeId)).OrderByDescending(r => r.PaidOn).ThenByDescending(r => r.Number, StringComparer.Ordinal)
            .Select(r => (Row: r, Amount: r.ReversesPayId is null ? r.Amount : -r.Amount)).ToList();
        return new ReportTable("Commission paid", scope.Period,
            [new("Paid on", ReportColumnKind.Date), new("Employee"), new("ID"), new("For month"), new("Voucher"), new("Paid by"), new("Reference"), new("Amount", ReportColumnKind.Money)],
            [.. shown.Select(r => new object?[]
            {
                r.Row.PaidOn, staff[r.Row.EmployeeId].FullName, staff[r.Row.EmployeeId].Code, Months.Name(r.Row.Month), r.Row.Number,
                (r.Row.ReversesPayId is null ? string.Empty : "Taken back: ") + ExpenseText.PaidBy(methods.GetValueOrDefault(r.Row.PaymentMethodId) ?? "Unknown", r.Row.CashSource),
                r.Row.Reference, r.Amount,
            })],
            [null, "Total", null, null, null, null, null, shown.Sum(r => r.Amount)]);
    }

    private static async Task<ReportTable> SalariesAsync(Scope scope, CancellationToken cancellationToken)
    {
        var db = scope.Db;
        var branchIds = scope.Branches.Select(b => b.Id).ToList();
        var staff = await db.Employees.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(e => e.Id, cancellationToken);

        // From the expenses, not only from the months recorded here, so the total is the one in the accounts.
        var rows = await (from e in db.Expenses.AsNoTracking()
                          join c in db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking() on e.ExpenseCategoryId equals c.Id
                          join a in db.Accounts.AsNoTracking() on c.AccountId equals a.Id
                          where a.Code == SystemAccounts.EmployeeSalaries && e.Status == DocumentStatus.Posted && e.ExpenseDate >= scope.From && e.ExpenseDate <= scope.To
                              && branchIds.Contains(e.BranchId)
                          select new
                          {
                              Expense = e,
                              Pay = db.EmployeePays.FirstOrDefault(p => p.ExpenseId == e.Id),
                              Paid = db.ExpensePayments.Any(p => p.ExpenseId == e.Id),
                              Reversed = db.Expenses.Any(r => r.ReversesExpenseId == e.Id),
                          }).ToListAsync(cancellationToken);
        var shown = rows.Where(r => scope.EmployeeId is null || r.Pay?.EmployeeId == scope.EmployeeId).OrderByDescending(r => r.Expense.ExpenseDate)
            .ThenByDescending(r => r.Expense.Number, StringComparer.Ordinal).ToList();
        return new ReportTable("Salary expense", scope.Period,
            [
                new("Date", ReportColumnKind.Date), new("Employee"), new("For month"), new("Voucher"), new("Salary", ReportColumnKind.Money), new("Added", ReportColumnKind.Money),
                new("Taken off", ReportColumnKind.Money), new("Amount", ReportColumnKind.Money), new("State"),
            ],
            [.. shown.Select(r =>
            {
                var sign = r.Expense.IsReversal ? -1 : 1;
                return new object?[]
                {
                    r.Expense.ExpenseDate, r.Pay is { } pay ? staff.GetValueOrDefault(pay.EmployeeId)?.FullName : $"{r.Expense.Payee ?? r.Expense.Description} (Expenses page)",
                    r.Pay is null ? null : Months.Name(r.Pay.Month), r.Expense.Number, r.Pay is null ? null : sign * r.Pay.BasicSalary, r.Pay is null ? null : sign * r.Pay.Additions,
                    r.Pay is null ? null : sign * r.Pay.Deductions, r.Expense.Effect,
                    r.Expense.IsReversal ? "Takes another one back" : r.Reversed ? "Taken back" : r.Paid ? "Paid" : "Not paid yet",
                };
            })],
            [null, "Total", null, null, null, null, null, shown.Sum(r => r.Expense.Effect), null],
            "The total is what the accounts show as Employee Salaries for these days in the branches you work in (journal vouchers are not listed).");
    }

    private async Task<ReportTable> PerformanceAsync(Scope scope, bool seesPay, CancellationToken cancellationToken)
    {
        var sales = (await CommissionPosting.SalesAsync(scope.Db, scope.From, scope.To, cancellationToken)).ToLookup(s => s.EmployeeId);
        var targets = await CommissionPosting.TargetsAsync(scope.Db, cancellationToken);
        var months = MonthsOf(scope);
        var staff = scope.Working.ToList();
        var to = scope.To > Today && scope.From <= Today ? Today : scope.To;
        var days = await AttendanceRules.CountAsync(scope.Db, staff, scope.From, to, cancellationToken);
        var commission = seesPay
            ? await scope.Db.CommissionTransactions.AsNoTracking().Where(c => c.BusinessDate >= scope.From && c.BusinessDate <= scope.To).GroupBy(c => c.EmployeeId)
                .Select(g => new { g.Key, Amount = g.Sum(c => c.CommissionAmount) }).ToDictionaryAsync(g => g.Key, g => g.Amount, cancellationToken)
            : [];
        var wholeMonths = scope.From.Day == 1 && (scope.To == Months.End(scope.To) || scope.To >= Today);
        List<ReportColumn> columns =
        [
            new("Place", ReportColumnKind.Number), new("Employee"), new("ID"), new("Sales kept", ReportColumnKind.Money), new("Target", ReportColumnKind.Money), new("Reached"),
            new("Bills", ReportColumnKind.Number), new("Pieces", ReportColumnKind.Number), new("Average bill", ReportColumnKind.Money), new("Pieces a bill"), new("Came back"), new("Attendance"),
        ];
        if (seesPay)
        {
            columns.Add(new ReportColumn("Commission", ReportColumnKind.Money));
        }

        return new ReportTable("Employee performance", scope.Period, columns,
            [.. staff.Select(e => (Employee: e, Figures: Figures.Of(sales[e.Id]))).OrderByDescending(r => r.Figures.Net).Select((r, index) =>
            {
                var target = wholeMonths ? months.Where(m => Months.End(m) >= r.Employee.JoinedOn && (r.Employee.LeftOn is null || m <= r.Employee.LeftOn))
                    .Sum(m => CommissionPosting.TargetOf(targets[r.Employee.Id], m)) : 0;
                List<object?> row =
                [
                    index + 1, r.Employee.FullName, r.Employee.Code, r.Figures.Net, target > 0 ? target : null, target > 0 ? Percent(r.Figures.Net * 100m / target) : null,
                    r.Figures.Bills, r.Figures.Pieces, r.Figures.Average, r.Figures.Bills == 0 ? null : $"{(decimal)r.Figures.Pieces / r.Figures.Bills:0.0}",
                    r.Figures.Pieces == 0 ? null : Percent(r.Figures.PiecesBack * 100m / r.Figures.Pieces), days[r.Employee.Id].Percent is { } percent ? Percent(percent) : null,
                ];
                if (seesPay)
                {
                    row.Add(commission.GetValueOrDefault(r.Employee.Id));
                }

                return row.ToArray();
            })],
            Note: wholeMonths ? "Sales are after returns and without sales tax." : "Choose whole months to see the targets. Sales are after returns and without sales tax.");
    }

    private static string Percent(decimal value) => $"{Math.Round(value, 1, MidpointRounding.AwayFromZero):0.#}%";
}

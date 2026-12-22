using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Employees;

/// <summary>The operations of <see cref="PayrollService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IPayrollService
{
    Task<IReadOnlyList<CommissionRuleItem>> GetRulesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedOption>> GetCategoriesAsync(CancellationToken cancellationToken = default);
    Task<Guid> SaveRuleAsync(CommissionRuleInput input, CancellationToken cancellationToken = default);
    Task<PayMonth> GetMonthAsync(DateOnly month, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommissionLine>> GetCommissionAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<string> RecordSalaryAsync(SalaryRequest request, CancellationToken cancellationToken = default);
    Task<string> ApproveCommissionAsync(CommissionApprovalRequest request, CancellationToken cancellationToken = default);
    Task<string> PayAsync(PayOutRequest request, CancellationToken cancellationToken = default);
    Task<string> TakeBackAsync(TakeBackRequest request, CancellationToken cancellationToken = default);
    Task CorrectCommissionAsync(Guid employeeId, decimal amount, string? reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// Salaries and commission. Both go into the accounts as an expense (Employee Salaries, Employee Commission) in the same
/// transaction as the row that says what it was for, and are paid and taken back through that expense. So each is in the
/// accounts once:
/// <list type="bullet">
/// <item>a salary can be recorded once for an employee and month, unless it was taken back;</item>
/// <item>commission is approved up to the end of a month: everything earned until then less what was approved before.
/// Commission of returned pieces lowers the next approval, also when the sale's commission was paid already.</item>
/// </list>
/// Everything here needs "View salaries".
/// </summary>
public sealed class PayrollService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ExpenseService expenseService,
    ILogger<PayrollService> logger) : IPayrollService
{
    private const int MaxLedgerRows = 500;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    // ------------------------------------------------------------------ commission rules

    public async Task<IReadOnlyList<CommissionRuleItem>> GetRulesAsync(CancellationToken cancellationToken = default)
    {
        DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var rules = await db.CommissionRules.AsNoTracking().Include(r => r.Categories).OrderBy(r => r.Name).ToListAsync(cancellationToken);
        var categories = await db.Categories.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var used = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.CommissionRuleId != null).GroupBy(e => e.CommissionRuleId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        return [.. rules.OrderByDescending(r => r.IsActive).Select(r => new CommissionRuleItem(r.Id, r.Name, r.Basis, r.Rate, r.TargetBonus,
            [.. r.Categories.Select(c => new CommissionCategoryRate(c.CategoryId, categories.GetValueOrDefault(c.CategoryId) ?? "Unknown", c.Basis, c.Rate))
                .OrderBy(c => c.Category, StringComparer.CurrentCultureIgnoreCase)], r.IsActive, used.GetValueOrDefault(r.Id)))];
    }

    public async Task<IReadOnlyList<NamedOption>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        return await db.Categories.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new NamedOption(c.Id, c.Name)).ToListAsync(cancellationToken);
    }

    /// <summary>Adds or changes a rule. Commission already earned keeps the rates it was earned at.</summary>
    public async Task<Guid> SaveRuleAsync(CommissionRuleInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = dbFactory.CreateDbContext();
        var actor = await DemandAsync(db, Permissions.EmployeesManage, cancellationToken);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var rule = input.Id is { } id
            ? await db.CommissionRules.Include(r => r.Categories).SingleOrDefaultAsync(r => r.Id == id, cancellationToken)
                ?? throw new NotFoundException("This commission rule no longer exists.")
            : Guard.Domain(() => new CommissionRule(context.Organization.Id, input.Name ?? string.Empty, input.Basis, input.Rate, input.TargetBonus));
        Guard.Domain(() =>
        {
            rule.Rename(input.Name ?? string.Empty);
            rule.SetTerms(input.Basis, input.Rate, input.TargetBonus);
            rule.SetCategories(input.Categories);
            rule.SetActive(input.IsActive);
        });
        if (rule.Rate == 0 && rule.TargetBonus == 0 && rule.Categories.All(c => c.Rate == 0))
        {
            throw new AppValidationException("Type a rate, a rate for a category, or a bonus.");
        }

        if (!rule.IsActive && await db.Employees.AnyAsync(e => e.CommissionRuleId == rule.Id && e.IsActive, cancellationToken))
        {
            throw new AppValidationException("Employees still use this rule. Give them another one first.");
        }

        if (await db.CommissionRules.AnyAsync(r => r.OrganizationId == rule.OrganizationId && r.NormalizedName == rule.NormalizedName && r.Id != rule.Id, cancellationToken))
        {
            throw new AppValidationException($"There is already a commission rule called \"{rule.Name}\".");
        }

        if (input.Id is null)
        {
            db.CommissionRules.Add(rule);
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.CommissionRuleSaved, nameof(CommissionRule), rule.Id.ToString(),
            $"Commission rule \"{rule.Name}\" {(input.Id is null ? "added" : "changed")}{(rule.IsActive ? string.Empty : ", switched off")}.");
        await EmployeeService.SaveAsync(db, "Someone else changed the commission rules just now. Refresh the page.", cancellationToken);
        return rule.Id;
    }

    // ------------------------------------------------------------------ the month

    public async Task<PayMonth> GetMonthAsync(DateOnly month, CancellationToken cancellationToken = default)
    {
        var session = DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var (context, branches) = await EmployeeService.ScopeAsync(db, session.UserId, cancellationToken);
        var (start, end) = (Months.Start(month), Months.End(month));
        var pays = (await PaysAsync(db, start, cancellationToken)).ToLookup(p => p.EmployeeId, p => p.Item);
        var due = await CommissionPosting.DueAsync(db, start, Today, null, cancellationToken);
        var names = branches.ToDictionary(b => b.Id, b => b.Name);
        var employees = (await db.Employees.AsNoTracking().ToListAsync(cancellationToken))
            .Where(e => names.ContainsKey(e.BranchId) && ((e.JoinedOn <= end && (e.LeftOn is null || e.LeftOn >= start)) || pays[e.Id].Any()
                || due.GetValueOrDefault(e.Id, CommissionDue.None).Payable != 0))
            .OrderBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var days = await AttendanceRules.CountAsync(db, employees, start, end, cancellationToken);
        return new PayMonth(start,
            [
                .. employees.Select(e =>
                {
                    var commission = due.GetValueOrDefault(e.Id, CommissionDue.None);
                    return new PayRow(e.Id, e.Code, e.FullName, e.Designation, names[e.BranchId], e.MonthlySalary, days[e.Id].Unpaid,
                        AttendanceRules.Deduction(e.MonthlySalary, days[e.Id], start), days[e.Id].Text, pays[e.Id].FirstOrDefault(p => p.Kind == EmployeePayKind.Salary),
                        commission.Payable, commission.Bonus, [.. pays[e.Id].Where(p => p.Kind == EmployeePayKind.Commission)]);
                }),
            ],
            session.HasPermission(Permissions.EmployeesPay) ? await ExpensePosting.OptionsAsync(db, context, forOwner: false, cancellationToken) : [], Today);
    }

    private static async Task<List<(Guid EmployeeId, PayItem Item)>> PaysAsync(IAppDbContext db, DateOnly month, CancellationToken cancellationToken)
    {
        var rows = await (from p in CommissionPosting.Effective(db)
                          join e in db.Expenses.AsNoTracking() on p.ExpenseId equals e.Id
                          where p.Month == month
                          select new { Pay = p, e.Number, e.ExpenseDate, Payment = db.ExpensePayments.FirstOrDefault(x => x.ExpenseId == e.Id) }).ToListAsync(cancellationToken);
        var methods = await db.PaymentMethods.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        return [.. rows.OrderBy(r => r.Pay.RecordedAtUtc).Select(r => (r.Pay.EmployeeId, new PayItem(r.Pay.Id, r.Pay.Kind, r.Pay.Amount, r.Number ?? string.Empty, r.ExpenseDate,
            r.Payment is null ? PayState.Unpaid : PayState.Paid,
            r.Payment is null ? null : ExpenseText.PaidBy(methods.GetValueOrDefault(r.Payment.PaymentMethodId) ?? "Unknown", r.Payment.CashSource), r.Payment?.PaidOn, r.Pay.Note)
            {
                FromDrawer = r.Payment?.CashSource == CashSource.Drawer,
            }))];
    }

    /// <summary>Where an employee's commission comes from, latest first.</summary>
    public async Task<IReadOnlyList<CommissionLine>> GetCommissionAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var session = DemandFigures();
        await using var db = dbFactory.CreateDbContext();
        var (_, branches) = await EmployeeService.ScopeAsync(db, session.UserId, cancellationToken);
        await EmployeeService.EmployeeAsync(db, branches, employeeId, tracking: false, cancellationToken);
        var rows = await db.CommissionTransactions.AsNoTracking().Where(c => c.EmployeeId == employeeId && c.BusinessDate >= from && c.BusinessDate <= to)
            .OrderByDescending(c => c.BusinessDate).ThenByDescending(c => c.OccurredAtUtc)
            .Select(c => new
            {
                Entry = c,
                Sale = db.Sales.Where(s => s.Id == c.SaleId).Select(s => s.Number).FirstOrDefault(),
                Return = db.SaleReturns.Where(r => r.Id == c.SaleReturnId).Select(r => r.Number).FirstOrDefault(),
            }).ToListAsync(cancellationToken);
        return
        [
            .. rows.GroupBy(r => (r.Entry.Kind, r.Entry.BusinessDate, Key: r.Entry.SaleReturnId ?? r.Entry.SaleId ?? r.Entry.Id)).Take(MaxLedgerRows).Select(g =>
                new CommissionLine(g.Key.BusinessDate, EmployeeText.Of(g.Key.Kind) + (g.First().Entry.Note is { } note ? $": {note}" : string.Empty),
                    g.First().Return is { } back ? $"{back} (from {g.First().Sale})" : g.First().Sale, g.Sum(r => r.Entry.Pieces), g.Sum(r => r.Entry.BaseAmount),
                    g.Sum(r => r.Entry.CommissionAmount))),
        ];
    }

    // ------------------------------------------------------------------ recording and approving

    /// <summary>What is about to be recorded: the amount, and the rows to save once its expense exists.</summary>
    private sealed record Plan(decimal Amount, Func<Guid, Guid, (EmployeePay Pay, List<CommissionTransaction> Bonuses)> Rows);

    /// <summary>Records the salary of a month as an expense, paid now or to be paid later.</summary>
    public async Task<string> RecordSalaryAsync(SalaryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var additions = Rupees(request.Additions, "additions");
        var deductions = Rupees(request.Deductions, "deductions");
        return await RecordAsync(request.EmployeeId, request.Month, request.IdempotencyKey, EmployeePayKind.Salary, request.Money, request.Note, async (db, employee, month, attempt) =>
        {
            if (await CommissionPosting.Effective(db).AnyAsync(p => p.EmployeeId == employee.Id && p.Kind == EmployeePayKind.Salary && p.Month == month, cancellationToken))
            {
                throw new AppValidationException($"The salary of {employee.FullName} for {Months.Name(month)} is already recorded. Take it back first if it was wrong.");
            }

            if (employee.MonthlySalary == 0)
            {
                throw new AppValidationException($"{employee.FullName} has no monthly salary yet. It is typed in the employee's details.");
            }

            return new Plan(employee.MonthlySalary + additions - deductions, (expenseId, userId) =>
                (EmployeePay.Salary(employee.Id, month, attempt, employee.MonthlySalary, additions, deductions, request.Note, expenseId, Now, userId), []));
        }, cancellationToken);
    }

    /// <summary>
    /// Approves everything an employee earned up to the end of a month that was not approved yet, with the bonus of finished
    /// months whose target was reached, and puts it into the accounts.
    /// </summary>
    public async Task<string> ApproveCommissionAsync(CommissionApprovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await RecordAsync(request.EmployeeId, request.Month, request.IdempotencyKey, EmployeePayKind.Commission, request.Money, request.Note, async (db, employee, month, attempt) =>
        {
            var due = (await CommissionPosting.DueAsync(db, month, Today, employee.Id, cancellationToken)).GetValueOrDefault(employee.Id, CommissionDue.None);
            if (due.Payable != request.ExpectedAmount)
            {
                throw new AppValidationException(
                    $"The commission of {employee.FullName} changed just now (a sale, a return or another approval). Nothing was approved; look at the new amount.");
            }

            if (due.Payable <= 0)
            {
                throw new AppValidationException(due.Payable == 0
                    ? $"{employee.FullName} has no commission to approve for {Months.Name(month)}."
                    : $"More was returned than sold since the last approval, so {employee.FullName} has nothing to approve. It is taken off the next commission.");
            }

            return new Plan(due.Payable, (expenseId, userId) =>
            {
                var pay = EmployeePay.Commission(employee.Id, month, attempt, due.Payable, request.Note, expenseId, Now, userId);
                return (pay, [.. due.Bonuses.Select(b =>
                    CommissionTransaction.Bonus(employee.Id, b.RuleId, pay, b.Amount, Months.End(b.Month), $"Target of {Months.Name(b.Month)} reached", Now, userId))]);
            });
        }, cancellationToken);
    }

    private async Task<string> RecordAsync(Guid employeeId, DateOnly anyDay, Guid key, EmployeePayKind kind, PayMoney? money, string? note,
        Func<IAppDbContext, Employee, DateOnly, int, Task<Plan>> prepare, CancellationToken cancellationToken)
    {
        ExpenseService.CheckKey(key);
        var month = Months.Start(anyDay);
        await using var db = dbFactory.CreateDbContext();
        var actor = await DemandAsync(db, Permissions.EmployeesPay, cancellationToken);
        if (await ByKeyAsync(db, key, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        if (month > Today)
        {
            throw new AppValidationException("This month has not started yet.");
        }

        var (context, branches) = await EmployeeService.ScopeAsync(db, actor.User.Id, cancellationToken);
        var employee = await EmployeeService.EmployeeAsync(db, branches, employeeId, tracking: false, cancellationToken);
        var isSalary = kind == EmployeePayKind.Salary;
        var what = isSalary ? "Salary" : "Commission";
        string number;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                var attempt = await db.EmployeePays.CountAsync(p => p.EmployeeId == employeeId && p.Kind == kind && p.Month == month && p.ReversesPayId == null, cancellationToken);
                var plan = await prepare(db, employee, month, attempt);
                if (plan.Amount <= 0)
                {
                    throw new AppValidationException("The amount to pay must be more than zero.");
                }

                (var expenseId, number) = await expenseService.PostStaffAsync(db, context, employee.BranchId, actor,
                    isSalary ? SystemAccounts.EmployeeSalaries : SystemAccounts.EmployeeCommission, await DateAsync(db, context, month, money, cancellationToken),
                    $"{what} {Months.Name(month)}: {employee.FullName} ({employee.Code})", plan.Amount, employee.FullName, note, money, key, cancellationToken);

                // Only one computer at a time gets the next expense number, so a second approval made at the same moment shows here.
                await db.SaveChangesAsync(cancellationToken);
                if ((await prepare(db, employee, month, attempt)).Amount != plan.Amount)
                {
                    throw new AppValidationException("Someone else approved at the same moment. Nothing was recorded; refresh the page.");
                }

                var (pay, bonuses) = Guard.Domain(() => plan.Rows(expenseId, actor.User.Id));
                db.EmployeePays.Add(pay);
                db.CommissionTransactions.AddRange(bonuses);
                AuditTrail.Record(db, Now, actor.Session, isSalary ? AuditActions.SalaryRecorded : AuditActions.CommissionApproved, nameof(Employee), employee.Id.ToString(),
                    $"{what} of {employee.Code} ({employee.FullName}) for {Months.Name(month)} {(isSalary ? "recorded" : "approved")} as {number}"
                    + (money is null ? "." : " and paid."));
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                await using var fresh = dbFactory.CreateDbContext();
                if (await ByKeyAsync(fresh, key, cancellationToken) is { } first)
                {
                    return first;
                }

                logger.LogWarning(ex, "{Kind} of {Employee} for {Month} was not recorded", what, employee.Code, month);
                throw new AppValidationException($"Someone else saved at the same moment, so the {what.ToLowerInvariant()} was not recorded. Refresh the page and try again.", ex);
            }
        }

        logger.LogInformation("{User} recorded {Kind} of {Employee} for {Month} as {Number}", actor.Session.Username, what, employee.Code, month, number);
        return Done(kind, number, money is not null);
    }

    private static string Done(EmployeePayKind kind, string number, bool paid) =>
        $"{(kind == EmployeePayKind.Salary ? "Salary recorded" : "Commission approved")} as {number}" + (paid ? " and paid." : ". It is still to be paid.");

    private static async Task<string?> ByKeyAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken) =>
        await (from p in db.EmployeePays.AsNoTracking()
               join e in db.Expenses.AsNoTracking() on p.ExpenseId equals e.Id
               where e.IdempotencyKey == key
               select new { p.Kind, e.Number, e.PaidAtEntry }).SingleOrDefaultAsync(cancellationToken) is { } done
            ? Done(done.Kind, done.Number!, done.PaidAtEntry)
            : null;

    /// <summary>
    /// The day it counts in the accounts: the end of its month, so the month's profit is right; today while the month still
    /// runs, when it is paid now, or when the accounts of that month are closed.
    /// </summary>
    private async Task<DateOnly> DateAsync(IAppDbContext db, BranchContext context, DateOnly month, PayMoney? money, CancellationToken cancellationToken)
    {
        var end = Months.End(month);
        return money is not null || end >= Today
            || (await Accounts.FiscalCalendar.PeriodOfAsync(db, context.Organization.Id, end, cancellationToken)).Status == PeriodStatus.Closed
                ? Today
                : end;
    }

    // ------------------------------------------------------------------ paying, taking back, correcting

    public async Task<string> PayAsync(PayOutRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Money);
        var expenseId = await ExpenseOfAsync(request.PayId, cancellationToken);
        var result = await expenseService.PayStaffAsync(new PayExpenseRequest(expenseId, request.PaidOn, request.Money.PaymentMethodId, request.Money.CashSource,
            request.Money.Reference, request.IdempotencyKey), cancellationToken);
        return result.Message;
    }

    /// <summary>Takes a salary or an approved commission out of the accounts again with a reversing entry.</summary>
    public async Task<string> TakeBackAsync(TakeBackRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var expenseId = await ExpenseOfAsync(request.PayId, cancellationToken);
        var result = await expenseService.ReverseStaffAsync(new ReverseExpenseRequest(expenseId, request.Reason, request.IdempotencyKey, request.CashBackInDrawer), cancellationToken);
        return result.Message;
    }

    private async Task<Guid> ExpenseOfAsync(Guid payId, CancellationToken cancellationToken)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await DemandAsync(db, Permissions.EmployeesPay, cancellationToken);
        var pay = await db.EmployeePays.AsNoTracking().SingleOrDefaultAsync(p => p.Id == payId, cancellationToken) ?? throw new NotFoundException("This entry no longer exists.");
        var (_, branches) = await EmployeeService.ScopeAsync(db, actor.User.Id, cancellationToken);
        await EmployeeService.EmployeeAsync(db, branches, pay.EmployeeId, tracking: false, cancellationToken);
        return pay.ExpenseId;
    }

    /// <summary>Adds to (or, negative, takes off) an employee's commission by hand. It is part of the next approval.</summary>
    public async Task CorrectCommissionAsync(Guid employeeId, decimal amount, string? reason, CancellationToken cancellationToken = default)
    {
        Rupees(Math.Abs(amount), "amount");
        await using var db = dbFactory.CreateDbContext();
        var actor = await DemandAsync(db, Permissions.EmployeesPay, cancellationToken);
        var (_, branches) = await EmployeeService.ScopeAsync(db, actor.User.Id, cancellationToken);
        var employee = await EmployeeService.EmployeeAsync(db, branches, employeeId, tracking: false, cancellationToken);
        var entry = Guard.Domain(() => CommissionTransaction.Correction(employeeId, amount, reason, Today, Now, actor.User.Id));
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await db.CommissionTransactions.AnyAsync(c => c.EmployeeId == employeeId && c.Kind == CommissionKind.Correction && c.BusinessDate == entry.BusinessDate
                && c.CommissionAmount == entry.CommissionAmount && c.Note == entry.Note, cancellationToken))
        {
            throw new AppValidationException("The same correction was already entered today. Type another reason if it is meant twice.");
        }

        db.CommissionTransactions.Add(entry);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CommissionCorrected, nameof(Employee), employee.Id.ToString(),
            $"Commission of {employee.Code} ({employee.FullName}) corrected: {entry.Note}");
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ helpers

    private AuthenticatedUser DemandFigures()
    {
        userContext.Demand(Permissions.EmployeesView);
        return userContext.Demand(Permissions.AccountsViewSalaries);
    }

    /// <summary>Changing anything here needs its own permission and "View salaries".</summary>
    private async Task<Actor> DemandAsync(IAppDbContext db, string permission, CancellationToken cancellationToken)
    {
        userContext.Demand(Permissions.AccountsViewSalaries);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, permission, cancellationToken);
        return actor.Permissions.Contains(Permissions.AccountsViewSalaries)
            ? actor
            : throw new PermissionDeniedException("You may not see salaries and commission.") { Permission = Permissions.AccountsViewSalaries };
    }

    private static decimal Rupees(decimal amount, string what) =>
        amount < 0 || amount > ExpenseService.MaxAmount || decimal.Round(amount, 2) != amount
            ? throw new AppValidationException($"Type the {what} in rupees, for example 5000.")
            : amount;
}

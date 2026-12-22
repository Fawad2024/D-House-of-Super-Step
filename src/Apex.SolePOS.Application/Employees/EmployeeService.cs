using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Employees;

/// <summary>The operations of <see cref="EmployeeService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IEmployeeService
{
    Task<EmployeeDesk> GetDeskAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeItem>> GetListAsync(string? search = null, bool includeLeft = false, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedOption>> GetUserOptionsAsync(Guid? employeeId, CancellationToken cancellationToken = default);
    Task<string> SuggestCodeAsync(CancellationToken cancellationToken = default);
    Task<Guid> SaveAsync(EmployeeInput input, CancellationToken cancellationToken = default);
    Task DeactivateAsync(Guid employeeId, DateOnly lastDay, CancellationToken cancellationToken = default);
    Task ActivateAsync(Guid employeeId, CancellationToken cancellationToken = default);
    Task<AttendanceSheet> GetSheetAsync(Guid branchId, DateOnly day, CancellationToken cancellationToken = default);
    Task<int> SaveSheetAsync(Guid branchId, DateOnly day, IReadOnlyList<AttendanceInput> rows, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LeaveItem>> GetLeavesAsync(Guid branchId, DateOnly from, CancellationToken cancellationToken = default);
    Task AddLeaveAsync(Guid employeeId, DateOnly firstDay, DateOnly lastDay, LeaveKind kind, string? reason, CancellationToken cancellationToken = default);
    Task CancelLeaveAsync(Guid leaveId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TargetRow>> GetTargetsAsync(DateOnly month, CancellationToken cancellationToken = default);
    Task SetTargetAsync(Guid employeeId, DateOnly month, decimal amount, CancellationToken cancellationToken = default);
}

/// <summary>
/// Staff records, attendance, leave and sales targets. People see the staff of the branches they work in. Salaries and
/// commission are given out, and accepted, only with "View salaries"; the activity log names the change but no amounts.
/// </summary>
public sealed class EmployeeService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<EmployeeService> logger) : IEmployeeService
{
    /// <summary>Attendance can be marked or corrected this many days back.</summary>
    public const int AttendanceDaysBack = 92;
    public const int MaxLeaveDays = 366;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    // ------------------------------------------------------------------ staff

    public async Task<EmployeeDesk> GetDeskAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.EmployeesView);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var branches = await ExpensePosting.BranchesAsync(db, context.Organization.Id, session.UserId, cancellationToken);
        var seesPay = session.HasPermission(Permissions.AccountsViewSalaries);
        var rules = seesPay
            ? await db.CommissionRules.AsNoTracking().Where(r => r.OrganizationId == context.Organization.Id && r.IsActive).OrderBy(r => r.Name)
                .Select(r => new NamedOption(r.Id, r.Name)).ToListAsync(cancellationToken)
            : [];
        return new EmployeeDesk([.. branches.Select(b => new NamedOption(b.Id, b.Name))],
            branches.Any(b => b.Id == context.Branch.Id) ? context.Branch.Id : branches.Select(b => b.Id).FirstOrDefault(context.Branch.Id), rules, Today,
            session.HasPermission(Permissions.EmployeesManage), session.HasPermission(Permissions.EmployeesAttendance), seesPay,
            seesPay && session.HasPermission(Permissions.EmployeesPay));
    }

    public async Task<IReadOnlyList<EmployeeItem>> GetListAsync(string? search = null, bool includeLeft = false, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.EmployeesView);
        await using var db = dbFactory.CreateDbContext();
        var (_, branches) = await ScopeAsync(db, session.UserId, cancellationToken);
        var names = branches.ToDictionary(b => b.Id, b => b.Name);
        var employees = (await db.Employees.AsNoTracking().Where(e => includeLeft || e.IsActive).ToListAsync(cancellationToken)).Where(e => names.ContainsKey(e.BranchId));
        var text = search?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            employees = employees.Where(e => new[] { e.Code, e.FullName, e.Phone, e.Designation }.Any(v => v?.Contains(text, StringComparison.OrdinalIgnoreCase) == true));
        }

        var seesPay = session.HasPermission(Permissions.AccountsViewSalaries);
        var rules = seesPay ? await db.CommissionRules.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken) : [];
        var users = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Username, cancellationToken);
        var targets = await CommissionPosting.TargetsAsync(db, cancellationToken);
        var month = Months.Start(Today);
        return
        [
            .. employees.OrderByDescending(e => e.IsActive).ThenBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase).Select(e => new EmployeeItem(e.Id, e.Code, e.FullName, e.Phone,
                e.Designation, e.JoinedOn, e.LeftOn, e.BranchId, names[e.BranchId], e.Status, e.IsActive, CommissionPosting.TargetOf(targets[e.Id], month), e.UserId,
                e.UserId is { } userId ? users.GetValueOrDefault(userId) : null)
            {
                MonthlySalary = seesPay ? e.MonthlySalary : null,
                CommissionRuleId = seesPay ? e.CommissionRuleId : null,
                CommissionRule = seesPay && e.CommissionRuleId is { } ruleId ? rules.GetValueOrDefault(ruleId) : null,
            }),
        ];
    }

    /// <summary>User accounts without an employee record, and the one this employee has.</summary>
    public async Task<IReadOnlyList<NamedOption>> GetUserOptionsAsync(Guid? employeeId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.EmployeesManage);
        await using var db = dbFactory.CreateDbContext();
        return await db.Users.AsNoTracking().Where(u => u.IsActive && !db.Employees.Any(e => e.UserId == u.Id && e.Id != employeeId)).OrderBy(u => u.DisplayName)
            .Select(u => new NamedOption(u.Id, u.DisplayName + " (" + u.Username + ")")).ToListAsync(cancellationToken);
    }

    /// <summary>The next free employee ID, for example E-007.</summary>
    public async Task<string> SuggestCodeAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.EmployeesManage);
        await using var db = dbFactory.CreateDbContext();
        var codes = await db.Employees.IgnoreQueryFilters().AsNoTracking().Select(e => e.NormalizedCode).ToListAsync(cancellationToken);
        var last = codes.Where(c => c.StartsWith("E-", StringComparison.Ordinal) && c.Length <= 8).Select(c => int.TryParse(c.AsSpan(2), out var n) ? n : 0).DefaultIfEmpty().Max();
        return $"E-{last + 1:000}";
    }

    /// <summary>Registers an employee, or saves changes: details, branch, salary, commission, target and user account.</summary>
    public async Task<Guid> SaveAsync(EmployeeInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.EmployeesManage, cancellationToken);
        var seesPay = actor.Permissions.Contains(Permissions.AccountsViewSalaries);
        if (!seesPay && (input.MonthlySalary is not null || input.SetsCommission))
        {
            throw new PermissionDeniedException("You may not see or change salaries and commission.") { Permission = Permissions.AccountsViewSalaries };
        }

        var (context, branches) = await ScopeAsync(db, actor.User.Id, cancellationToken);
        if (branches.All(b => b.Id != input.BranchId))
        {
            throw new AppValidationException("Choose a branch you work in.");
        }

        if (input.JoinedOn > Today.AddYears(1) || input.JoinedOn.Year < 1950)
        {
            throw new AppValidationException("Check the joining date.");
        }

        var now = Now;
        var isNew = input.Id is null;
        var employee = input.Id is { } id
            ? await EmployeeAsync(db, branches, id, tracking: true, cancellationToken)
            : Guard.Domain(() => new Employee(context.Organization.Id, input.BranchId, input.Code ?? string.Empty, input.FullName ?? string.Empty, input.JoinedOn));
        if (isNew && await db.Employees.IgnoreQueryFilters().AnyAsync(e => e.OrganizationId == employee.OrganizationId && e.NormalizedCode == employee.NormalizedCode, cancellationToken))
        {
            throw new AppValidationException($"The employee ID '{employee.Code}' is already used.");
        }

        var changes = new List<string>();
        var oldBranch = employee.BranchId;
        var oldSalary = employee.MonthlySalary;
        var oldRule = employee.CommissionRuleId;
        Guard.Domain(() =>
        {
            employee.SetDetails(input.FullName ?? string.Empty, input.Designation, input.Phone, employee.Cnic);
            employee.SetEmployment(input.BranchId, input.JoinedOn, input.Status);
            if (input.MonthlySalary is { } salary)
            {
                employee.SetSalary(salary);
            }

            if (input.SetsCommission)
            {
                employee.SetCommissionRule(input.CommissionRuleId);
            }
        });
        if (employee.CommissionRuleId is { } ruleId && ruleId != oldRule
            && !await db.CommissionRules.AnyAsync(r => r.Id == ruleId && r.IsActive && r.OrganizationId == context.Organization.Id, cancellationToken))
        {
            throw new AppValidationException("That commission rule is no longer used. Choose another one.");
        }

        if (!isNew && oldBranch != employee.BranchId)
        {
            changes.Add($"moved to {branches.Single(b => b.Id == employee.BranchId).Name}");
        }

        if (employee.CommissionRuleId != oldRule)
        {
            changes.Add("commission rule changed");
        }

        if (employee.UserId != input.UserId)
        {
            if (input.UserId is { } userId)
            {
                var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && u.IsActive, cancellationToken)
                    ?? throw new AppValidationException("Choose an active user account.");
                if (await db.Employees.AnyAsync(e => e.UserId == userId && e.Id != employee.Id, cancellationToken))
                {
                    throw new AppValidationException($"The account '{user.Username}' already belongs to another employee.");
                }

                changes.Add($"linked to user '{user.Username}'");
            }
            else
            {
                changes.Add("no longer linked to a user account");
            }

            employee.LinkUser(input.UserId);
        }

        if (isNew)
        {
            db.Employees.Add(employee);
        }

        var targetChanged = await SetTargetAsync(db, employee, Months.Start(Today), input.MonthlyTarget, cancellationToken);
        if (targetChanged && !isNew)
        {
            changes.Add("sales target changed");
        }

        AuditTrail.Record(db, now, actor.Session, isNew ? AuditActions.EmployeeCreated : AuditActions.EmployeeChanged, nameof(Employee), employee.Id.ToString(),
            $"Employee {employee.Code} ({employee.FullName}) {(isNew ? "registered" : "changed")}" + (changes.Count == 0 ? "." : $": {string.Join(", ", changes)}."));
        if (employee.MonthlySalary != oldSalary)
        {
            AuditTrail.Record(db, now, actor.Session, AuditActions.EmployeeSalaryChanged, nameof(Employee), employee.Id.ToString(),
                $"Salary of {employee.Code} ({employee.FullName}) {(isNew ? "set" : "changed")}.");
        }

        await SaveAsync(db, "The employee ID or the user account is already used by another employee.", cancellationToken);
        logger.LogInformation("{User} saved employee {Code}", actor.Session.Username, employee.Code);
        return employee.Id;
    }

    /// <summary>The person has left: no longer offered at the till, for attendance or for new targets. Every record stays.</summary>
    public Task DeactivateAsync(Guid employeeId, DateOnly lastDay, CancellationToken cancellationToken = default) =>
        ChangeAsync(employeeId, (employee) =>
        {
            if (!employee.IsActive)
            {
                throw new AppValidationException($"{employee.FullName} has already left.");
            }

            if (lastDay > Today)
            {
                throw new AppValidationException("The last day cannot be in the future. Do this on the last day.");
            }

            employee.Leave(lastDay);
            return (AuditActions.EmployeeLeft, $"{employee.Code} ({employee.FullName}) left; last day {ExpenseText.Day(lastDay)}.");
        }, cancellationToken);

    /// <summary>The person works here again.</summary>
    public Task ActivateAsync(Guid employeeId, CancellationToken cancellationToken = default) =>
        ChangeAsync(employeeId, employee =>
        {
            if (employee.IsActive)
            {
                throw new AppValidationException($"{employee.FullName} already works here.");
            }

            employee.Return();
            return (AuditActions.EmployeeReturned, $"{employee.Code} ({employee.FullName}) works here again.");
        }, cancellationToken);

    private async Task ChangeAsync(Guid employeeId, Func<Employee, (string Action, string Text)> change, CancellationToken cancellationToken)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.EmployeesManage, cancellationToken);
        var (_, branches) = await ScopeAsync(db, actor.User.Id, cancellationToken);
        var employee = await EmployeeAsync(db, branches, employeeId, tracking: true, cancellationToken);
        var (action, text) = Guard.Domain(() => change(employee));
        AuditTrail.Record(db, Now, actor.Session, action, nameof(Employee), employee.Id.ToString(), text);
        await SaveAsync(db, "Someone else changed this employee just now. Refresh the page.", cancellationToken);
    }

    // ------------------------------------------------------------------ attendance and leave

    public async Task<AttendanceSheet> GetSheetAsync(Guid branchId, DateOnly day, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.EmployeesView);
        await using var db = dbFactory.CreateDbContext();
        var (_, branches) = await ScopeAsync(db, session.UserId, cancellationToken);
        EnsureBranch(branches, branchId);
        var employees = (await db.Employees.AsNoTracking().Where(e => e.BranchId == branchId).ToListAsync(cancellationToken)).Where(e => e.WorksOn(day))
            .OrderBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var marked = await db.Attendances.AsNoTracking().Where(a => a.WorkDate == day).ToDictionaryAsync(a => a.EmployeeId, cancellationToken);
        var leaves = (await db.EmployeeLeaves.AsNoTracking().Where(l => !l.IsCancelled && l.FirstDay <= day && l.LastDay >= day).ToListAsync(cancellationToken)).ToLookup(l => l.EmployeeId);
        return new AttendanceSheet(day, [.. employees.Select(e =>
        {
            var row = marked.GetValueOrDefault(e.Id);
            return new AttendanceRow(e.Id, e.Code, e.FullName, e.Designation, row?.Status, Local(row?.CheckInUtc), Local(row?.CheckOutUtc), row?.Notes,
                leaves[e.Id].FirstOrDefault() is { } leave ? EmployeeText.Of(leave.Kind) : null);
        })]);

        TimeOnly? Local(DateTime? utc) => utc is { } value ? TimeOnly.FromDateTime(displayTimeZone.ToLocal(value)) : null;
    }

    /// <summary>Saves the sheet of a day. Rows without a status are not marked; a mark set before is taken off.</summary>
    public async Task<int> SaveSheetAsync(Guid branchId, DateOnly day, IReadOnlyList<AttendanceInput> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.EmployeesAttendance, cancellationToken);
        if (day > Today)
        {
            throw new AppValidationException("Attendance cannot be marked for a day that has not come yet. Record leave instead.");
        }

        if (day < Today.AddDays(-AttendanceDaysBack))
        {
            throw new AppValidationException($"Attendance can be changed for the last {AttendanceDaysBack} days only.");
        }

        var (_, branches) = await ScopeAsync(db, actor.User.Id, cancellationToken);
        EnsureBranch(branches, branchId);
        var employees = await db.Employees.AsNoTracking().Where(e => e.BranchId == branchId).ToDictionaryAsync(e => e.Id, cancellationToken);
        var marked = await db.Attendances.Where(a => a.WorkDate == day).ToDictionaryAsync(a => a.EmployeeId, cancellationToken);
        var changed = new List<string>();
        foreach (var row in rows)
        {
            if (!employees.TryGetValue(row.EmployeeId, out var employee) || !employee.WorksOn(day))
            {
                throw new AppValidationException("The list of staff has changed. Open the day again.");
            }

            marked.TryGetValue(row.EmployeeId, out var existing);
            if (row.Status is not { } status)
            {
                if (existing is not null)
                {
                    db.Attendances.Remove(existing);
                    changed.Add($"{employee.Code} not marked");
                }

                continue;
            }

            var here = status is AttendanceStatus.Present or AttendanceStatus.HalfDay;
            var checkIn = here ? Utc(row.CheckIn) : null;
            var checkOut = here ? Utc(row.CheckOut) : null;
            var notes = string.IsNullOrWhiteSpace(row.Notes) ? null : row.Notes.Trim();
            if (existing is { } e && e.Status == status && e.CheckInUtc == checkIn && e.CheckOutUtc == checkOut && e.Notes == notes)
            {
                continue;
            }

            var entry = existing ?? Guard.Domain(() => new Attendance(employee.Id, day, status));
            try
            {
                entry.Record(status, checkIn, checkOut, notes);
            }
            catch (DomainException ex)
            {
                throw new AppValidationException($"{employee.FullName}: {ex.Message}", ex);
            }

            if (existing is null)
            {
                db.Attendances.Add(entry);
            }

            changed.Add($"{employee.Code} {EmployeeText.Of(status).ToLowerInvariant()}");
        }

        if (changed.Count > 0)
        {
            AuditTrail.Record(db, Now, actor.Session, AuditActions.AttendanceRecorded, nameof(Attendance), $"{day:yyyy-MM-dd}",
                Short($"Attendance of {ExpenseText.Day(day)}: {string.Join(", ", changed)}."));
            await SaveAsync(db, "Someone else marked this day just now. Open the day again.", cancellationToken);
        }

        return changed.Count;

        DateTime? Utc(TimeOnly? time) => time is { } value ? displayTimeZone.ToUtc(day.ToDateTime(value)) : null;
        static string Short(string text) => Sales.PurchaseText.Truncate(text, 900);
    }

    /// <summary>Leave that ends on or after <paramref name="from"/>, latest first.</summary>
    public async Task<IReadOnlyList<LeaveItem>> GetLeavesAsync(Guid branchId, DateOnly from, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.EmployeesView);
        await using var db = dbFactory.CreateDbContext();
        var (_, branches) = await ScopeAsync(db, session.UserId, cancellationToken);
        EnsureBranch(branches, branchId);
        var rows = await (from l in db.EmployeeLeaves.AsNoTracking()
                          join e in db.Employees.AsNoTracking() on l.EmployeeId equals e.Id
                          where !l.IsCancelled && e.BranchId == branchId && l.LastDay >= @from
                          orderby l.FirstDay descending
                          select new { Leave = l, e.FullName }).ToListAsync(cancellationToken);
        return [.. rows.Select(r => new LeaveItem(r.Leave.Id, r.Leave.EmployeeId, r.FullName, r.Leave.FirstDay, r.Leave.LastDay, r.Leave.Days, r.Leave.Kind, r.Leave.Reason))];
    }

    public async Task AddLeaveAsync(Guid employeeId, DateOnly firstDay, DateOnly lastDay, LeaveKind kind, string? reason, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.EmployeesAttendance, cancellationToken);
        var (_, branches) = await ScopeAsync(db, actor.User.Id, cancellationToken);
        var employee = await EmployeeAsync(db, branches, employeeId, tracking: false, cancellationToken);
        var leave = Guard.Domain(() => new EmployeeLeave(employeeId, firstDay, lastDay, kind, reason));
        if (leave.Days > MaxLeaveDays || !employee.WorksOn(firstDay) || !employee.WorksOn(lastDay) || firstDay < Today.AddDays(-AttendanceDaysBack))
        {
            throw new AppValidationException("Check the dates of the leave.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await db.EmployeeLeaves.AsNoTracking().Where(l => l.EmployeeId == employeeId && !l.IsCancelled && l.FirstDay <= lastDay && l.LastDay >= firstDay)
                .FirstOrDefaultAsync(cancellationToken) is { } other)
        {
            throw new AppValidationException($"{employee.FullName} already has leave from {ExpenseText.Day(other.FirstDay)} to {ExpenseText.Day(other.LastDay)}. Cancel that one first.");
        }

        db.EmployeeLeaves.Add(leave);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.LeaveRecorded, nameof(Employee), employee.Id.ToString(),
            $"{EmployeeText.Of(kind)} of {employee.Code} ({employee.FullName}): {ExpenseText.Day(firstDay)} to {ExpenseText.Day(lastDay)}.");
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task CancelLeaveAsync(Guid leaveId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.EmployeesAttendance, cancellationToken);
        var leave = await db.EmployeeLeaves.SingleOrDefaultAsync(l => l.Id == leaveId && !l.IsCancelled, cancellationToken)
            ?? throw new AppValidationException("This leave was already cancelled.");
        var (_, branches) = await ScopeAsync(db, actor.User.Id, cancellationToken);
        var employee = await EmployeeAsync(db, branches, leave.EmployeeId, tracking: false, cancellationToken);
        leave.Cancel();
        AuditTrail.Record(db, Now, actor.Session, AuditActions.LeaveCancelled, nameof(Employee), employee.Id.ToString(),
            $"{EmployeeText.Of(leave.Kind)} of {employee.Code} ({employee.FullName}) from {ExpenseText.Day(leave.FirstDay)} to {ExpenseText.Day(leave.LastDay)} cancelled.");
        await SaveAsync(db, "Someone else changed this leave just now. Refresh the page.", cancellationToken);
    }

    // ------------------------------------------------------------------ targets

    /// <summary>Each employee's sales of a month against the target.</summary>
    public async Task<IReadOnlyList<TargetRow>> GetTargetsAsync(DateOnly month, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.EmployeesView);
        await using var db = dbFactory.CreateDbContext();
        var (_, branches) = await ScopeAsync(db, session.UserId, cancellationToken);
        return await TargetRowsAsync(db, branches, Months.Start(month), cancellationToken);
    }

    internal static async Task<IReadOnlyList<TargetRow>> TargetRowsAsync(IAppDbContext db, IReadOnlyList<Branch> branches, DateOnly month, CancellationToken cancellationToken)
    {
        var end = Months.End(month);
        var branchIds = branches.Select(b => b.Id).ToHashSet();
        var sales = (await CommissionPosting.SalesAsync(db, month, end, cancellationToken)).ToLookup(s => s.EmployeeId);
        var targets = await CommissionPosting.TargetsAsync(db, cancellationToken);
        return
        [
            .. (await db.Employees.AsNoTracking().ToListAsync(cancellationToken))
                .Where(e => branchIds.Contains(e.BranchId) && ((e.JoinedOn <= end && (e.LeftOn is null || e.LeftOn >= month)) || sales[e.Id].Any()))
                .Select(e => new TargetRow(e.Id, e.Code, e.FullName, CommissionPosting.TargetOf(targets[e.Id], month), sales[e.Id].Sum(s => s.Amount), sales[e.Id].Sum(s => s.Pieces)))
                .OrderByDescending(r => r.Sales).ThenBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    /// <summary>Sets the target from a month on, until another one is set. Finished months keep theirs.</summary>
    public async Task SetTargetAsync(Guid employeeId, DateOnly month, decimal amount, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.EmployeesManage, cancellationToken);
        var start = Months.Start(month);
        if (start < Months.Start(Today))
        {
            throw new AppValidationException("The target of a finished month cannot be changed.");
        }

        var (_, branches) = await ScopeAsync(db, actor.User.Id, cancellationToken);
        var employee = await EmployeeAsync(db, branches, employeeId, tracking: false, cancellationToken);
        if (await SetTargetAsync(db, employee, start, amount, cancellationToken))
        {
            AuditTrail.Record(db, Now, actor.Session, AuditActions.SalesTargetChanged, nameof(Employee), employee.Id.ToString(),
                $"Sales target of {employee.Code} ({employee.FullName}) from {Months.Name(start)}: {ExpenseText.Rs(amount)} a month.");
            await SaveAsync(db, "Someone else changed this target just now. Refresh the page.", cancellationToken);
        }
    }

    private static async Task<bool> SetTargetAsync(IAppDbContext db, Employee employee, DateOnly month, decimal amount, CancellationToken cancellationToken)
    {
        var targets = await db.SalesTargets.Where(t => t.EmployeeId == employee.Id).ToListAsync(cancellationToken);
        if (CommissionPosting.TargetOf(targets, month) == amount)
        {
            return false;
        }

        if (targets.Find(t => t.PeriodStart == month) is { } own)
        {
            Guard.Domain(() => own.SetAmount(amount));
        }
        else
        {
            db.SalesTargets.Add(Guard.Domain(() => new SalesTarget(employee.BranchId, employee.Id, month, Months.End(month), amount, null)));
        }

        return true;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The business, and the branches whose staff a person may see.</summary>
    internal static async Task<(BranchContext Context, List<Branch> Branches)> ScopeAsync(IAppDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        return (context, await ExpensePosting.BranchesAsync(db, context.Organization.Id, userId, cancellationToken));
    }

    internal static async Task<Employee> EmployeeAsync(IAppDbContext db, IReadOnlyList<Branch> branches, Guid employeeId, bool tracking, CancellationToken cancellationToken)
    {
        var query = tracking ? db.Employees : db.Employees.AsNoTracking();
        return await query.SingleOrDefaultAsync(e => e.Id == employeeId, cancellationToken) is { } employee && branches.Any(b => b.Id == employee.BranchId)
            ? employee
            : throw new NotFoundException("This employee is not in a branch you work in.");
    }

    private static void EnsureBranch(IReadOnlyList<Branch> branches, Guid branchId)
    {
        if (branches.All(b => b.Id != branchId))
        {
            throw new AppValidationException("Choose a branch you work in.");
        }
    }

    internal static async Task SaveAsync(IAppDbContext db, string conflict, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new AppValidationException(conflict, ex);
        }
    }
}

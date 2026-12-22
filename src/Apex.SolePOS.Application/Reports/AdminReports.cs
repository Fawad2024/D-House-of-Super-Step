using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Reports;

/// <summary>Reports read from the activity log, the manager approvals and the cashier shifts. Days are Pakistan days.</summary>
internal static class AdminReports
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static IReadOnlyList<string> LoginActions { get; } =
    [
        AuditActions.LoginSucceeded, AuditActions.LoginFailed, AuditActions.LoginLockedOut, AuditActions.Logout, AuditActions.SessionExpired, AuditActions.SignInRateLimited,
        AuditActions.SessionTerminated, AuditActions.ScreenLocked, AuditActions.ScreenUnlocked, AuditActions.ScreenUnlockFailed, AuditActions.AccountRecovered,
        AuditActions.AccountRecoveryFailed,
    ];

    public static IReadOnlyList<string> BackupActions { get; } = [AuditActions.BackupCreated, AuditActions.AutomaticBackupCreated, AuditActions.AutomaticBackupFailed];

    private static string Period(DateOnly from, DateOnly to) =>
        from == to ? from.ToString("dd-MMM-yyyy", Invariant) : $"{from.ToString("dd-MMM-yyyy", Invariant)} to {to.ToString("dd-MMM-yyyy", Invariant)}";

    private static (DateTime Start, DateTime End) Utc(DisplayTimeZone timeZone, DateOnly from, DateOnly to) =>
        (timeZone.LocalDayToUtcRange(from).StartUtc, timeZone.LocalDayToUtcRange(to).EndUtc);

    /// <summary>Every entry of the log in the period (or only some actions), newest first.</summary>
    public static async Task<ReportTable> LogAsync(IAppDbContext db, DisplayTimeZone timeZone, DateOnly from, DateOnly to, IReadOnlyList<string>? actions, string title,
        CancellationToken cancellationToken)
    {
        var (start, end) = Utc(timeZone, from, to);
        var query = db.AuditLogs.AsNoTracking().Where(a => a.OccurredAtUtc >= start && a.OccurredAtUtc < end);
        if (actions is not null)
        {
            var list = actions.ToList();
            query = query.Where(a => list.Contains(a.Action));
        }

        var entries = await query.OrderByDescending(a => a.OccurredAtUtc).Take(ReportCenterService.MaxRows + 1)
            .Select(a => new { a.OccurredAtUtc, a.Username, a.Action, a.EntityType, a.Details, a.MachineName }).ToListAsync(cancellationToken);
        var more = SalesReports.Cut(entries);
        var rows = entries.Select(a => (object?[])[timeZone.ToLocal(a.OccurredAtUtc), a.Username ?? "(system)", AuditActions.Describe(a.Action), a.EntityType, a.Details, a.MachineName])
            .ToList();
        return new ReportTable(title, Period(from, to),
            [new("Date and time", ReportColumnKind.DateTime), new("User"), new("What happened"), new("Record"), new("Details"), new("Computer")],
            rows, [$"{rows.Count} entries", null, null, null, null, null], SalesReports.Join("Newest first. The activity log can never be changed.", more));
    }

    /// <summary>How often each person did each kind of thing, and when they last did it.</summary>
    public static async Task<ReportTable> UserActivityAsync(IAppDbContext db, DisplayTimeZone timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (start, end) = Utc(timeZone, from, to);
        var counts = await db.AuditLogs.AsNoTracking().Where(a => a.OccurredAtUtc >= start && a.OccurredAtUtc < end)
            .GroupBy(a => new { a.Username, a.Action })
            .Select(g => new { g.Key.Username, g.Key.Action, Count = g.Count(), Last = g.Max(a => a.OccurredAtUtc) })
            .ToListAsync(cancellationToken);
        var rows = counts.OrderBy(c => c.Username ?? "~", StringComparer.OrdinalIgnoreCase).ThenByDescending(c => c.Count)
            .Select(c => (object?[])[c.Username ?? "(system)", AuditActions.Describe(c.Action), c.Count, timeZone.ToLocal(c.Last)]).ToList();
        return new ReportTable("User activity", Period(from, to),
            [new("User"), new("What"), new("Times", ReportColumnKind.Number), new("Last time", ReportColumnKind.DateTime)],
            rows, [$"{rows.Select(r => r[0]).Distinct().Count()} users", null, rows.Sum(r => (int)r[2]!), null], "Group by User to see each person's total.");
    }

    public static async Task<ReportTable> ApprovalsAsync(IAppDbContext db, DisplayTimeZone timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (start, end) = Utc(timeZone, from, to);
        var approvals = await db.ManagerApprovals.AsNoTracking().Where(a => a.ApprovedAtUtc >= start && a.ApprovedAtUtc < end).OrderByDescending(a => a.ApprovedAtUtc)
            .Take(ReportCenterService.MaxRows + 1)
            .Select(a => new { a.ApprovedAtUtc, a.Permission, a.Action, a.RequestedByName, a.ApprovedByName, a.Reason, a.MachineName }).ToListAsync(cancellationToken);
        var more = SalesReports.Cut(approvals);
        var names = Permissions.Definitions.ToDictionary(d => d.Code, d => d.Name, StringComparer.Ordinal);
        var rows = approvals.Select(a => (object?[])[timeZone.ToLocal(a.ApprovedAtUtc), names.GetValueOrDefault(a.Permission, a.Permission), a.Action, a.RequestedByName,
            a.ApprovedByName, a.Reason, a.MachineName]).ToList();
        return new ReportTable("Manager approvals", Period(from, to),
            [new("Date and time", ReportColumnKind.DateTime), new("Permission used"), new("For"), new("Asked by"), new("Approved by"), new("Reason"), new("Computer")],
            rows, [$"{rows.Count} approvals", null, null, null, null, null, null], SalesReports.Join("Refused requests are in the audit history.", more));
    }

    public static async Task<ReportTable> ShiftsAsync(IAppDbContext db, DisplayTimeZone timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var shifts = await (
            from s in db.CashierShifts.AsNoTracking()
            join c in db.Counters.IgnoreQueryFilters() on s.CounterId equals c.Id
            where s.BusinessDate >= @from && s.BusinessDate <= to
            orderby s.OpenedAtUtc
            select new
            {
                s.Number, s.BusinessDate, Counter = c.Name, s.CashierUserId, s.ClosedByUserId, s.OpenedAtUtc, s.ClosedAtUtc, s.Status, s.OpeningFloat, s.ExpectedCash,
                s.CountedCash, s.CashDifference,
            }).Take(ReportCenterService.MaxRows + 1).ToListAsync(cancellationToken);
        var more = SalesReports.Cut(shifts);
        var names = await Names.LoadAsync(db, [], shifts.Select(s => (Guid?)s.CashierUserId).Concat(shifts.Select(s => s.ClosedByUserId)), [], cancellationToken);
        var rows = shifts.Select(s => (object?[])
        [
            s.Number, s.Counter, names.User(s.CashierUserId), timeZone.ToLocal(s.OpenedAtUtc), SalesReports.Local(timeZone, s.ClosedAtUtc), s.Status switch
            {
                ShiftStatus.Open => "Open",
                ShiftStatus.Closed => "Closed",
                var other => other.ToString(),
            },
            s.ClosedByUserId is { } closer ? names.User(closer) : null, s.OpeningFloat, s.ExpectedCash, s.CountedCash, s.CashDifference,
        ]).ToList();
        return new ReportTable("Cashier shifts", Period(from, to),
            [new("Shift"), new("Counter"), new("Cashier"), new("Opened", ReportColumnKind.DateTime), new("Closed", ReportColumnKind.DateTime), new("State"), new("Closed by"),
                new("Opening cash", ReportColumnKind.Money), new("Expected", ReportColumnKind.Money), new("Counted", ReportColumnKind.Money),
                new("Difference", ReportColumnKind.Money)],
            rows, SalesReports.Sum(rows, $"{rows.Count} shifts", 10, 11, 11),
            SalesReports.Join("Difference: counted less expected; below zero the drawer was short.", more));
    }
}

using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Employees;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Employees;

/// <summary>An employee's days in a period, counted from the attendance sheet and the leave records.</summary>
public sealed record DayCount(int Present, int HalfDays, int Absent, int PaidLeave, int UnpaidLeave, int Holidays, int NotMarked, int NotEmployed)
{
    /// <summary>Days that are not paid: absent, unpaid leave, half of each half day, and days before joining or after leaving.</summary>
    public decimal Unpaid => Absent + UnpaidLeave + NotEmployed + (HalfDays / 2m);

    /// <summary>Attendance of the days the person was expected to work; null when none was marked.</summary>
    public decimal? Percent
    {
        get
        {
            var expected = Present + HalfDays + Absent + UnpaidLeave;
            return expected == 0 ? null : Math.Round((Present + (HalfDays / 2m)) * 100m / expected, 1, MidpointRounding.AwayFromZero);
        }
    }

    public string Text
    {
        get
        {
            var parts = new (int Days, string Name)[]
            {
                (Present, "present"), (HalfDays, "half day"), (Absent, "absent"), (PaidLeave, "on paid leave"), (UnpaidLeave, "on unpaid leave"), (Holidays, "off"),
                (NotEmployed, "not employed"), (NotMarked, "not marked"),
            };
            return string.Join(", ", parts.Where(p => p.Days > 0).Select(p => $"{p.Days} {p.Name}"));
        }
    }
}

/// <summary>What a day counts as, and the salary that follows from it.</summary>
internal static class AttendanceRules
{
    /// <summary>The attendance sheet decides; a day nobody marked is leave when there is a leave record for it.</summary>
    public static WorkDay Of(AttendanceStatus? marked, LeaveKind? leave) => marked switch
    {
        AttendanceStatus.Present => WorkDay.Present,
        AttendanceStatus.HalfDay => WorkDay.HalfDay,
        AttendanceStatus.Absent => WorkDay.Absent,
        AttendanceStatus.Holiday => WorkDay.Holiday,
        AttendanceStatus.Leave => leave == LeaveKind.Unpaid ? WorkDay.UnpaidLeave : WorkDay.PaidLeave,
        _ => leave is null ? WorkDay.NotMarked : leave == LeaveKind.Unpaid ? WorkDay.UnpaidLeave : WorkDay.PaidLeave,
    };

    /// <summary>
    /// Counts the days from <paramref name="from"/> to <paramref name="to"/>. A day nobody marked is paid,
    /// unless there is unpaid leave for it.
    /// </summary>
    public static DayCount Count(Employee employee, IEnumerable<Attendance> marked, IReadOnlyCollection<EmployeeLeave> leaves, DateOnly from, DateOnly to)
    {
        var sheet = marked.ToDictionary(a => a.WorkDate, a => a.Status);
        var counts = new int[7];
        var outside = 0;
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            if (!employee.WorksOn(day))
            {
                outside++;
                continue;
            }

            counts[(int)Of(sheet.TryGetValue(day, out var status) ? status : null, leaves.FirstOrDefault(l => l.Covers(day))?.Kind)]++;
        }

        return new DayCount(counts[(int)WorkDay.Present], counts[(int)WorkDay.HalfDay], counts[(int)WorkDay.Absent], counts[(int)WorkDay.PaidLeave], counts[(int)WorkDay.UnpaidLeave],
            counts[(int)WorkDay.Holiday], counts[(int)WorkDay.NotMarked], outside);
    }

    /// <summary>The part of the monthly salary for unpaid days: each day is one day of that month.</summary>
    public static decimal Deduction(decimal salary, DayCount days, DateOnly month) =>
        Math.Min(salary, Money.Round(salary * days.Unpaid / DateTime.DaysInMonth(month.Year, month.Month)));

    public static async Task<Dictionary<Guid, DayCount>> CountAsync(IAppDbContext db, IReadOnlyCollection<Employee> employees, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var marked = (await db.Attendances.AsNoTracking().Where(a => a.WorkDate >= from && a.WorkDate <= to).ToListAsync(cancellationToken)).ToLookup(a => a.EmployeeId);
        var leaves = (await db.EmployeeLeaves.AsNoTracking().Where(l => !l.IsCancelled && l.FirstDay <= to && l.LastDay >= from).ToListAsync(cancellationToken)).ToLookup(l => l.EmployeeId);
        return employees.ToDictionary(e => e.Id, e => Count(e, marked[e.Id], [.. leaves[e.Id]], from, to));
    }
}

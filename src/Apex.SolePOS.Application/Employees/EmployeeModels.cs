using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Finance;

namespace Apex.SolePOS.Application.Employees;

public sealed record NamedOption(Guid Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>What the Employees page offers the signed-in person.</summary>
public sealed record EmployeeDesk(IReadOnlyList<NamedOption> Branches, Guid BranchId, IReadOnlyList<NamedOption> Rules, DateOnly Today, bool CanManage, bool CanMarkAttendance,
    bool SeesPay, bool CanPay);

/// <summary>An employee in the list. Salary and commission are null for people who may not see salaries.</summary>
public sealed record EmployeeItem(Guid Id, string Code, string FullName, string? Phone, string? Designation, DateOnly JoinedOn, DateOnly? LeftOn, Guid BranchId, string Branch,
    EmploymentStatus Status, bool IsActive, decimal MonthlyTarget, Guid? UserId, string? Username)
{
    public decimal? MonthlySalary { get; init; }
    public Guid? CommissionRuleId { get; init; }
    public string? CommissionRule { get; init; }
}

/// <summary>The employee form.</summary>
public sealed record EmployeeInput(Guid? Id, string? Code, string? FullName, string? Phone, string? Designation, DateOnly JoinedOn, Guid BranchId, EmploymentStatus Status,
    decimal MonthlyTarget, Guid? UserId)
{
    /// <summary>Null leaves it as it is; needs "View salaries".</summary>
    public decimal? MonthlySalary { get; init; }

    /// <summary>True when <see cref="CommissionRuleId"/> is meant (null then means no commission); needs "View salaries".</summary>
    public bool SetsCommission { get; init; }
    public Guid? CommissionRuleId { get; init; }
}

public enum WorkDay
{
    NotMarked = 0,
    Present = 1,
    HalfDay = 2,
    Absent = 3,
    PaidLeave = 4,
    UnpaidLeave = 5,
    Holiday = 6,
}

/// <summary>One person on the attendance sheet of a day. Times are Pakistan time.</summary>
public sealed record AttendanceRow(Guid EmployeeId, string Code, string FullName, string? Designation, AttendanceStatus? Status, TimeOnly? CheckIn, TimeOnly? CheckOut, string? Notes,
    string? Leave);

public sealed record AttendanceSheet(DateOnly Day, IReadOnlyList<AttendanceRow> Rows);

public sealed record AttendanceInput(Guid EmployeeId, AttendanceStatus? Status, TimeOnly? CheckIn, TimeOnly? CheckOut, string? Notes);

public sealed record LeaveItem(Guid Id, Guid EmployeeId, string Employee, DateOnly FirstDay, DateOnly LastDay, int Days, LeaveKind Kind, string? Reason);

/// <summary>An employee's sales against the target of a month (after returns, without sales tax).</summary>
public sealed record TargetRow(Guid EmployeeId, string Code, string FullName, decimal Target, decimal Sales, int Pieces)
{
    public decimal? Percent => Target > 0 ? Math.Round(Sales * 100m / Target, 1, MidpointRounding.AwayFromZero) : null;
    public bool IsReached => Target > 0 && Sales >= Target;
}

public sealed record CommissionCategoryRate(Guid CategoryId, string Category, CommissionBasis Basis, decimal Rate);

public sealed record CommissionRuleItem(Guid Id, string Name, CommissionBasis Basis, decimal Rate, decimal TargetBonus, IReadOnlyList<CommissionCategoryRate> Categories,
    bool IsActive, int Employees);

public sealed record CommissionRuleInput(Guid? Id, string? Name, CommissionBasis Basis, decimal Rate, decimal TargetBonus,
    IReadOnlyList<(Guid CategoryId, CommissionBasis Basis, decimal Rate)> Categories, bool IsActive = true);

public enum PayState
{
    Unpaid = 0,
    Paid = 1,
}

/// <summary>A salary recorded, or commission approved, that counts.</summary>
public sealed record PayItem(Guid Id, EmployeePayKind Kind, decimal Amount, string Number, DateOnly Date, PayState State, string? PaidBy, DateOnly? PaidOn, string? Note)
{
    /// <summary>Paid with cash from a drawer: taking it back asks whether the cash is in the drawer again.</summary>
    public bool FromDrawer { get; init; }
}

/// <summary>An employee's month: the salary suggested from the attendance, the commission to approve, and what was done.</summary>
public sealed record PayRow(Guid EmployeeId, string Code, string FullName, string? Designation, string Branch, decimal BasicSalary, decimal DaysOff, decimal SuggestedDeduction,
    string DaysText, PayItem? Salary, decimal CommissionDue, decimal BonusDue, IReadOnlyList<PayItem> Commissions)
{
    public decimal SuggestedSalary => BasicSalary - SuggestedDeduction;
}

public sealed record PayMonth(DateOnly Month, IReadOnlyList<PayRow> Rows, IReadOnlyList<Expenses.ExpensePaymentOption> PaymentOptions, DateOnly Today);

/// <summary>How a salary or commission is paid out now; without it, it is recorded as still to be paid.</summary>
public sealed record PayMoney(Guid PaymentMethodId, CashSource? CashSource, string? Reference);

public sealed record SalaryRequest(Guid EmployeeId, DateOnly Month, decimal Additions, decimal Deductions, string? Note, Guid IdempotencyKey, PayMoney? Money = null);

/// <param name="ExpectedAmount">What the screen showed: when it changed meanwhile, nothing is approved.</param>
public sealed record CommissionApprovalRequest(Guid EmployeeId, DateOnly Month, decimal ExpectedAmount, string? Note, Guid IdempotencyKey, PayMoney? Money = null);

public sealed record PayOutRequest(Guid PayId, DateOnly PaidOn, PayMoney Money, Guid IdempotencyKey);

public sealed record TakeBackRequest(Guid PayId, string? Reason, Guid IdempotencyKey, bool CashBackInDrawer = false);

/// <summary>An entry of the commission ledger.</summary>
public sealed record CommissionLine(DateOnly Date, string What, string? Document, int Pieces, decimal Sales, decimal Commission);

public static class EmployeeText
{
    public static string Of(EmploymentStatus status) => status switch
    {
        EmploymentStatus.Probation => "On probation",
        EmploymentStatus.Contract => "Contract",
        EmploymentStatus.PartTime => "Part-time",
        _ => "Permanent",
    };

    public static string Of(AttendanceStatus status) => status switch
    {
        AttendanceStatus.HalfDay => "Half day",
        AttendanceStatus.Leave => "On leave",
        AttendanceStatus.Absent => "Absent",
        AttendanceStatus.Holiday => "Day off / holiday",
        _ => "Present",
    };

    public static string Of(LeaveKind kind) => kind switch
    {
        LeaveKind.Sick => "Sick leave",
        LeaveKind.Annual => "Annual leave",
        LeaveKind.Unpaid => "Unpaid leave",
        _ => "Casual leave",
    };

    public static string Rate(CommissionBasis basis, decimal rate) =>
        basis == CommissionBasis.PercentOfSales ? $"{rate:0.####}% of sales" : $"{TillMath.Rs(rate)} per pair";

    public static string Of(CommissionKind kind) => kind switch
    {
        CommissionKind.Return => "Returned",
        CommissionKind.TargetBonus => "Target bonus",
        CommissionKind.BonusReversed => "Target bonus taken back",
        CommissionKind.Correction => "Correction",
        _ => "Sold",
    };
}

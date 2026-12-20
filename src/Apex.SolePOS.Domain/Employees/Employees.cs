using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Employees;

public enum EmploymentStatus
{
    Permanent = 0,
    Probation = 1,
    Contract = 2,
    PartTime = 3,
}

/// <summary>A member of staff (salesperson, cashier, helper). May be linked to a user account, but need not be.</summary>
public sealed class Employee : SoftDeletableEntity
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 150;
    public const int PhoneMaxLength = 30;
    public const int CnicMaxLength = 15;
    public const int DesignationMaxLength = 100;

    private Employee()
    {
        Code = string.Empty;
        NormalizedCode = string.Empty;
        FullName = string.Empty;
    }

    public Employee(Guid organizationId, Guid branchId, string code, string fullName, DateOnly joinedOn)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        BranchId = Check.Id(branchId, "branch");
        Code = Check.Required(code, CodeMaxLength, "Employee code").ToUpperInvariant();
        NormalizedCode = Check.NormalizeKey(Code);
        FullName = Check.Required(fullName, NameMaxLength, "Employee name");
        JoinedOn = joinedOn;
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public Guid BranchId { get; private set; }

    /// <summary>The user account of this employee, if they sign in to the application (at most one employee per user).</summary>
    public Guid? UserId { get; private set; }
    public string Code { get; private set; }
    public string NormalizedCode { get; private set; }
    public string FullName { get; private set; }
    public string? Designation { get; private set; }
    public string? Phone { get; private set; }

    /// <summary>National identity card number (13 digits, stored without dashes).</summary>
    public string? Cnic { get; private set; }
    public DateOnly JoinedOn { get; private set; }
    public DateOnly? LeftOn { get; private set; }

    /// <summary>Monthly basic salary.</summary>
    public decimal MonthlySalary { get; private set; }
    public EmploymentStatus Status { get; private set; }

    /// <summary>How this employee earns commission on sales from now on; null for none.</summary>
    public Guid? CommissionRuleId { get; private set; }

    /// <summary>False once the person has left: no longer offered at the till or for attendance, but kept in every record.</summary>
    public bool IsActive { get; private set; }

    public void SetEmployment(Guid branchId, DateOnly joinedOn, EmploymentStatus status)
    {
        BranchId = Check.Id(branchId, "branch");
        JoinedOn = LeftOn is { } left && left < joinedOn ? throw new DomainException("The joining date is after the last day of work.") : joinedOn;
        Status = Check.Defined(status, "employment status");
    }

    public void SetCommissionRule(Guid? ruleId) => CommissionRuleId = Check.OptionalId(ruleId);

    /// <summary>True on the days between joining and leaving.</summary>
    public bool WorksOn(DateOnly day) => day >= JoinedOn && (LeftOn is not { } left || day <= left);

    public void SetDetails(string fullName, string? designation, string? phone, string? cnic)
    {
        FullName = Check.Required(fullName, NameMaxLength, "Employee name");
        Designation = Check.Optional(designation, DesignationMaxLength, "Designation");
        Phone = Check.Optional(phone, PhoneMaxLength, "Phone");
        var digits = cnic is null ? null : new string(cnic.Where(char.IsAsciiDigit).ToArray());
        Cnic = string.IsNullOrEmpty(digits) ? null : digits.Length == 13 ? digits : throw new DomainException("A CNIC has 13 digits.");
    }

    public void SetSalary(decimal monthlySalary) => MonthlySalary = Check.Amount(monthlySalary, "Salary");

    public void LinkUser(Guid? userId) => UserId = Check.OptionalId(userId);

    public void Leave(DateOnly leftOn)
    {
        LeftOn = Check.EndNotBeforeStart(JoinedOn, leftOn, "Employment");
        IsActive = false;
    }

    /// <summary>The person works here again.</summary>
    public void Return()
    {
        LeftOn = null;
        IsActive = true;
    }
}

public enum AttendanceStatus
{
    Present = 0,
    Absent = 1,
    Leave = 2,
    HalfDay = 3,
    Holiday = 4,
}

/// <summary>One employee's attendance for one day (unique per employee and date).</summary>
public sealed class Attendance : AuditableEntity
{
    public const int NotesMaxLength = 200;

    private Attendance()
    {
    }

    public Attendance(Guid employeeId, DateOnly workDate, AttendanceStatus status)
    {
        EmployeeId = Check.Id(employeeId, "employee");
        WorkDate = workDate;
        Status = Check.Defined(status, "status");
    }

    public Guid EmployeeId { get; private set; }
    public DateOnly WorkDate { get; private set; }
    public AttendanceStatus Status { get; private set; }
    public DateTime? CheckInUtc { get; private set; }
    public DateTime? CheckOutUtc { get; private set; }
    public string? Notes { get; private set; }

    public void Record(AttendanceStatus status, DateTime? checkInUtc, DateTime? checkOutUtc, string? notes)
    {
        if (checkInUtc is { } inTime && checkOutUtc is { } outTime && outTime < inTime)
        {
            throw new DomainException("Check-out cannot be before check-in.");
        }

        Status = Check.Defined(status, "status");
        CheckInUtc = checkInUtc;
        CheckOutUtc = checkOutUtc;
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
    }
}

public enum LeaveKind
{
    Casual = 0,
    Sick = 1,
    Annual = 2,

    /// <summary>Taken off the salary.</summary>
    Unpaid = 3,
}

/// <summary>Days an employee is away with leave. A day marked on the attendance sheet counts as marked there.</summary>
public sealed class EmployeeLeave : AuditableEntity
{
    public const int ReasonMaxLength = 200;

    private EmployeeLeave()
    {
    }

    public EmployeeLeave(Guid employeeId, DateOnly firstDay, DateOnly lastDay, LeaveKind kind, string? reason)
    {
        EmployeeId = Check.Id(employeeId, "employee");
        FirstDay = firstDay;
        LastDay = Check.EndNotBeforeStart(firstDay, lastDay, "Leave") ?? lastDay;
        Kind = Check.Defined(kind, "kind of leave");
        Reason = Check.Optional(reason, ReasonMaxLength, "Reason");
    }

    public Guid EmployeeId { get; private set; }
    public DateOnly FirstDay { get; private set; }
    public DateOnly LastDay { get; private set; }
    public LeaveKind Kind { get; private set; }
    public string? Reason { get; private set; }
    public bool IsCancelled { get; private set; }

    public int Days => LastDay.DayNumber - FirstDay.DayNumber + 1;

    public bool Covers(DateOnly day) => !IsCancelled && day >= FirstDay && day <= LastDay;

    public void Cancel() => IsCancelled = true;
}

public enum CommissionBasis
{
    /// <summary>A percentage of what was sold, after discounts and without sales tax.</summary>
    PercentOfSales = 0,

    /// <summary>A fixed amount for every pair sold.</summary>
    FixedPerPiece = 1,
}

/// <summary>
/// How salespeople earn commission: a usual rate, other rates for some categories, and a bonus when the monthly target is
/// reached. Commission is worked out when a sale is made, so a changed rule counts for later sales only.
/// </summary>
public sealed class CommissionRule : NamedMasterEntity
{
    private readonly List<CommissionRuleCategory> _categories = [];

    private CommissionRule()
    {
    }

    public CommissionRule(Guid organizationId, string name, CommissionBasis basis, decimal rate, decimal targetBonus)
        : base(organizationId, name) => SetTerms(basis, rate, targetBonus);

    public CommissionBasis Basis { get; private set; }

    /// <summary>Percent or rupees per pair, depending on <see cref="Basis"/>; 0 when only some categories earn commission.</summary>
    public decimal Rate { get; private set; }

    /// <summary>Rupees for a month in which the sales target was reached; 0 for none.</summary>
    public decimal TargetBonus { get; private set; }
    public IReadOnlyList<CommissionRuleCategory> Categories => _categories;

    public void SetTerms(CommissionBasis basis, decimal rate, decimal targetBonus)
    {
        Basis = Check.Defined(basis, "way of working out commission");
        Rate = CheckRate(basis, rate);
        TargetBonus = Check.Amount(targetBonus, "The target bonus");
    }

    public void SetCategories(IEnumerable<(Guid CategoryId, CommissionBasis Basis, decimal Rate)> rates)
    {
        ArgumentNullException.ThrowIfNull(rates);
        var wanted = rates.ToList();
        if (wanted.Select(r => r.CategoryId).Distinct().Count() != wanted.Count)
        {
            throw new DomainException("A category can have only one rate.");
        }

        _categories.RemoveAll(c => !wanted.Exists(r => r.CategoryId == c.CategoryId));
        foreach (var (categoryId, basis, rate) in wanted)
        {
            if (_categories.Find(c => c.CategoryId == categoryId) is { } existing)
            {
                existing.Set(basis, rate);
            }
            else
            {
                _categories.Add(new CommissionRuleCategory(Id, categoryId, basis, rate));
            }
        }
    }

    /// <summary>What <paramref name="pieces"/> of a category sold for <paramref name="amount"/> earn.</summary>
    public decimal Earn(Guid categoryId, int pieces, decimal amount)
    {
        var (basis, rate) = _categories.Find(c => c.CategoryId == categoryId) is { } own ? (own.Basis, own.Rate) : (Basis, Rate);
        return Money.Round(basis == CommissionBasis.PercentOfSales ? amount * rate / 100m : pieces * rate);
    }

    internal static decimal CheckRate(CommissionBasis basis, decimal rate) =>
        basis == CommissionBasis.PercentOfSales ? Check.Percent(rate, "Commission") : Check.Amount(rate, "Commission");
}

/// <summary>The rate of a commission rule for one category, instead of the rule's usual rate (0: no commission).</summary>
public sealed class CommissionRuleCategory : Entity
{
    private CommissionRuleCategory()
    {
    }

    internal CommissionRuleCategory(Guid commissionRuleId, Guid categoryId, CommissionBasis basis, decimal rate)
    {
        CommissionRuleId = commissionRuleId;
        CategoryId = Check.Id(categoryId, "category");
        Set(basis, rate);
    }

    public Guid CommissionRuleId { get; private set; }
    public Guid CategoryId { get; private set; }
    public CommissionBasis Basis { get; private set; }
    public decimal Rate { get; private set; }

    internal void Set(CommissionBasis basis, decimal rate)
    {
        Basis = Check.Defined(basis, "way of working out commission");
        Rate = CommissionRule.CheckRate(basis, rate);
    }
}

public enum CommissionKind
{
    Sale = 0,

    /// <summary>Taken back for returned pieces.</summary>
    Return = 1,

    /// <summary>The sales target of a month was reached.</summary>
    TargetBonus = 2,

    /// <summary>The bonus taken back with the approval that gave it.</summary>
    BonusReversed = 3,

    /// <summary>Put right by hand, with a reason.</summary>
    Correction = 4,
}

/// <summary>
/// Commission earned, or taken back, by an employee (append-only ledger). What is still to be approved is the sum of all
/// entries less what was approved; see <see cref="EmployeePay"/>.
/// </summary>
public sealed class CommissionTransaction : Entity, IAppendOnly
{
    public const int NoteMaxLength = 200;

    private CommissionTransaction()
    {
    }

    private CommissionTransaction(CommissionKind kind, Guid employeeId, decimal amount, DateOnly businessDate, DateTime occurredAtUtc, Guid userId)
    {
        Kind = kind;
        EmployeeId = Check.Id(employeeId, "employee");
        CommissionAmount = Check.SignedAmount(amount, "Commission");
        BusinessDate = businessDate;
        OccurredAtUtc = occurredAtUtc;
        UserId = Check.Id(userId, "user");
    }

    public CommissionKind Kind { get; private set; }
    public Guid EmployeeId { get; private set; }
    public Guid? CommissionRuleId { get; private set; }
    public Guid? SaleId { get; private set; }
    public Guid? SaleLineId { get; private set; }
    public Guid? SaleReturnId { get; private set; }
    public Guid? SaleReturnLineId { get; private set; }

    /// <summary>The approval that gave (or took back) a target bonus.</summary>
    public Guid? EmployeePayId { get; private set; }

    /// <summary>Pieces sold (negative for a return).</summary>
    public int Pieces { get; private set; }

    /// <summary>The sales without sales tax the commission was worked out on (negative for a return).</summary>
    public decimal BaseAmount { get; private set; }
    public decimal CommissionAmount { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public Guid UserId { get; private set; }
    public string? Note { get; private set; }

    public static CommissionTransaction ForSale(CommissionRule rule, Guid employeeId, Guid saleId, Guid saleLineId, Guid categoryId, int pieces, decimal amount, DateOnly date,
        DateTime nowUtc, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new CommissionTransaction(CommissionKind.Sale, employeeId, rule.Earn(categoryId, pieces, amount), date, nowUtc, userId)
        {
            CommissionRuleId = rule.Id,
            SaleId = Check.Id(saleId, "sale"),
            SaleLineId = Check.Id(saleLineId, "sale item"),
            Pieces = Check.PositiveQuantity(pieces, "Pieces"),
            BaseAmount = Check.Amount(amount, "Sales"),
        };
    }

    /// <summary>Takes back the share of returned pieces; after the last piece nothing of <paramref name="earned"/> is left.</summary>
    public static CommissionTransaction ForReturn(CommissionTransaction earned, IReadOnlyCollection<CommissionTransaction> before, Guid saleReturnId, Guid saleReturnLineId, int pieces,
        DateOnly date, DateTime nowUtc, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(earned);
        ArgumentNullException.ThrowIfNull(before);
        var returned = -before.Sum(b => b.Pieces);
        decimal Share(Func<CommissionTransaction, decimal> of) => Sales.SaleReturnLine.Share(of(earned), earned.Pieces, -before.Sum(of), returned, pieces);
        return new CommissionTransaction(CommissionKind.Return, earned.EmployeeId, -Share(e => e.CommissionAmount), date, nowUtc, userId)
        {
            CommissionRuleId = earned.CommissionRuleId,
            SaleId = earned.SaleId,
            SaleLineId = earned.SaleLineId,
            SaleReturnId = Check.Id(saleReturnId, "return"),
            SaleReturnLineId = Check.Id(saleReturnLineId, "returned item"),
            Pieces = -pieces,
            BaseAmount = -Share(e => e.BaseAmount),
        };
    }

    /// <summary>The bonus of a month, given with the approval <paramref name="pay"/>; on the last day of that month.</summary>
    public static CommissionTransaction Bonus(Guid employeeId, Guid? ruleId, EmployeePay pay, decimal amount, DateOnly monthEnd, string note, DateTime nowUtc, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(pay);
        return new CommissionTransaction(amount < 0 ? CommissionKind.BonusReversed : CommissionKind.TargetBonus, employeeId, amount, monthEnd, nowUtc, userId)
        {
            CommissionRuleId = Check.OptionalId(ruleId),
            EmployeePayId = pay.Id,
            Note = Check.Optional(note, NoteMaxLength, "Note"),
        };
    }

    public static CommissionTransaction Correction(Guid employeeId, decimal amount, string? reason, DateOnly date, DateTime nowUtc, Guid userId) =>
        new(CommissionKind.Correction, employeeId, amount == 0 ? throw new DomainException("Type the amount to add or take off.") : amount, date, nowUtc, userId)
        {
            Note = Check.Required(reason, NoteMaxLength, "Reason"),
        };
}

public enum EmployeePayKind
{
    Salary = 0,
    Commission = 1,
}

/// <summary>
/// A salary recorded, or commission approved, for an employee and a month (append-only). Its expense puts it into the
/// accounts once and is paid like any other expense. Taking the expense back adds a row that reverses this one, and the
/// month can be done again.
/// </summary>
public sealed class EmployeePay : Entity, IAppendOnly
{
    public const int NoteMaxLength = 200;

    private EmployeePay()
    {
    }

    private EmployeePay(Guid employeeId, EmployeePayKind kind, DateOnly month, int attempt, decimal basicSalary, decimal additions, decimal deductions, decimal amount, string? note,
        Guid expenseId, DateTime recordedAtUtc, Guid userId, Guid? reversesPayId)
    {
        EmployeeId = Check.Id(employeeId, "employee");
        Kind = kind;
        Month = new DateOnly(month.Year, month.Month, 1);
        Attempt = attempt;
        BasicSalary = basicSalary;
        Additions = additions;
        Deductions = deductions;
        Amount = amount;
        Note = Check.Optional(note, NoteMaxLength, "Note");
        ExpenseId = Check.Id(expenseId, "expense");
        RecordedAtUtc = recordedAtUtc;
        UserId = Check.Id(userId, "user");
        ReversesPayId = reversesPayId;
    }

    public Guid EmployeeId { get; private set; }
    public EmployeePayKind Kind { get; private set; }

    /// <summary>The first day of the month it is for.</summary>
    public DateOnly Month { get; private set; }

    /// <summary>0 for the first time this month was done. Unique with the employee, kind and month: two computers cannot both record it.</summary>
    public int Attempt { get; private set; }

    /// <summary>The monthly salary at that time (0 for commission).</summary>
    public decimal BasicSalary { get; private set; }
    public decimal Additions { get; private set; }
    public decimal Deductions { get; private set; }
    public decimal Amount { get; private set; }
    public string? Note { get; private set; }
    public Guid ExpenseId { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }
    public Guid UserId { get; private set; }
    public Guid? ReversesPayId { get; private set; }

    public static EmployeePay Salary(Guid employeeId, DateOnly month, int attempt, decimal basicSalary, decimal additions, decimal deductions, string? note, Guid expenseId,
        DateTime nowUtc, Guid userId)
    {
        var amount = Check.Amount(basicSalary, "Salary") + Check.Amount(additions, "Additions") - Check.Amount(deductions, "Deductions");
        return amount <= 0
            ? throw new DomainException("The salary to pay must be more than zero.")
            : new EmployeePay(employeeId, EmployeePayKind.Salary, month, attempt, basicSalary, additions, deductions, amount, note, expenseId, nowUtc, userId, null);
    }

    public static EmployeePay Commission(Guid employeeId, DateOnly month, int attempt, decimal amount, string? note, Guid expenseId, DateTime nowUtc, Guid userId) =>
        new(employeeId, EmployeePayKind.Commission, month, attempt, 0, 0, 0, Check.PositiveAmount(amount, "Commission"), note, expenseId, nowUtc, userId, null);

    /// <summary>Takes <paramref name="original"/> back, together with its expense.</summary>
    public static EmployeePay Reversal(EmployeePay original, Guid reversingExpenseId, string? reason, DateTime nowUtc, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(original);
        return original.ReversesPayId is not null
            ? throw new DomainException("This entry already takes another one back.")
            : new EmployeePay(original.EmployeeId, original.Kind, original.Month, original.Attempt, original.BasicSalary, original.Additions, original.Deductions, original.Amount, reason,
                reversingExpenseId, nowUtc, userId, original.Id);
    }
}

/// <summary>
/// A monthly sales target for an employee (or a whole branch). It counts from its month on, until a later month has
/// another one, so earlier months keep the target they had.
/// </summary>
public sealed class SalesTarget : AuditableEntity
{
    private SalesTarget()
    {
    }

    public SalesTarget(Guid branchId, Guid? employeeId, DateOnly periodStart, DateOnly periodEnd, decimal targetAmount, int? targetQuantity)
    {
        BranchId = Check.Id(branchId, "branch");
        EmployeeId = Check.OptionalId(employeeId);
        PeriodStart = periodStart;
        PeriodEnd = Check.EndNotBeforeStart(periodStart, periodEnd, "A target") ?? periodEnd;
        TargetAmount = Check.Amount(targetAmount, "Target amount");
        TargetQuantity = targetQuantity is < 0 ? throw new DomainException("A target quantity cannot be negative.") : targetQuantity;
    }

    public Guid BranchId { get; private set; }

    /// <summary>Null for a target of the whole branch.</summary>
    public Guid? EmployeeId { get; private set; }
    public DateOnly PeriodStart { get; private set; }
    public DateOnly PeriodEnd { get; private set; }
    public decimal TargetAmount { get; private set; }
    public int? TargetQuantity { get; private set; }

    public void SetAmount(decimal targetAmount) => TargetAmount = Check.Amount(targetAmount, "Target amount");
}

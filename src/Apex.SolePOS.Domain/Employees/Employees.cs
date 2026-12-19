using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Employees;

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
    public bool IsActive { get; private set; }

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

public enum CommissionBasis
{
    /// <summary>A percentage of the net sale amount.</summary>
    PercentOfSales = 0,

    /// <summary>A fixed amount for every piece sold.</summary>
    FixedPerPiece = 1,
}

/// <summary>How salespeople earn commission, optionally only for one category or brand, between two dates.</summary>
public sealed class CommissionRule : SoftDeletableEntity
{
    public const int NameMaxLength = 100;

    private CommissionRule()
    {
        Name = string.Empty;
    }

    public CommissionRule(Guid organizationId, string name, CommissionBasis basis, decimal rate, DateOnly startsOn, DateOnly? endsOn)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Name = Check.Required(name, NameMaxLength, "Rule name");
        Basis = Check.Defined(basis, "basis");
        Rate = basis == CommissionBasis.PercentOfSales ? Check.Percent(rate, "Commission") : Check.PositiveAmount(rate, "Commission");
        StartsOn = startsOn;
        EndsOn = Check.EndNotBeforeStart(startsOn, endsOn, "A commission rule");
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public string Name { get; private set; }
    public CommissionBasis Basis { get; private set; }

    /// <summary>Percent or rupees per piece, depending on <see cref="Basis"/>.</summary>
    public decimal Rate { get; private set; }
    public Guid? EmployeeId { get; private set; }
    public Guid? CategoryId { get; private set; }
    public Guid? BrandId { get; private set; }
    public DateOnly StartsOn { get; private set; }
    public DateOnly? EndsOn { get; private set; }
    public bool IsActive { get; private set; }

    public void LimitTo(Guid? employeeId, Guid? categoryId, Guid? brandId)
    {
        EmployeeId = Check.OptionalId(employeeId);
        CategoryId = Check.OptionalId(categoryId);
        BrandId = Check.OptionalId(brandId);
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>Commission earned (or reversed after a return) by an employee (append-only ledger).</summary>
public sealed class CommissionTransaction : Entity, IAppendOnly
{
    private CommissionTransaction()
    {
    }

    public CommissionTransaction(Guid employeeId, Guid? commissionRuleId, Guid? saleId, Guid? saleLineId, Guid? saleReturnId, decimal baseAmount,
        decimal commissionAmount, DateOnly businessDate, DateTime occurredAtUtc)
    {
        EmployeeId = Check.Id(employeeId, "employee");
        CommissionRuleId = Check.OptionalId(commissionRuleId);
        SaleId = Check.OptionalId(saleId);
        SaleLineId = Check.OptionalId(saleLineId);
        SaleReturnId = Check.OptionalId(saleReturnId);
        BaseAmount = Check.SignedAmount(baseAmount, "Base amount");
        CommissionAmount = Check.SignedAmount(commissionAmount, "Commission");
        BusinessDate = businessDate;
        OccurredAtUtc = occurredAtUtc;
    }

    public Guid EmployeeId { get; private set; }
    public Guid? CommissionRuleId { get; private set; }
    public Guid? SaleId { get; private set; }
    public Guid? SaleLineId { get; private set; }
    public Guid? SaleReturnId { get; private set; }

    /// <summary>The sale amount the commission was worked out on (negative for a return).</summary>
    public decimal BaseAmount { get; private set; }
    public decimal CommissionAmount { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
}

/// <summary>A sales target for an employee or a whole branch for a period.</summary>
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
}

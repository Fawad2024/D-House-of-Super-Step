using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Finance;

/// <summary>Who may see the expenses of a category.</summary>
public enum ExpensePrivacy
{
    /// <summary>Everyone who may see expenses.</summary>
    Normal = 0,

    /// <summary>Salaries and commission: only people who may see salaries.</summary>
    Salary = 1,

    /// <summary>Only people who may see confidential expenses.</summary>
    Confidential = 2,
}

/// <summary>A kind of business expense (Rent, Electricity, Salaries, Tea), linked to its expense account.</summary>
public sealed class ExpenseCategory : NamedMasterEntity
{
    private ExpenseCategory()
    {
    }

    public ExpenseCategory(Guid organizationId, string name, Guid? accountId, ExpensePrivacy privacy = ExpensePrivacy.Normal, int sortOrder = 0)
        : base(organizationId, name)
    {
        AccountId = Check.OptionalId(accountId);
        SetPrivacy(privacy);
        SortOrder = sortOrder;
    }

    public Guid? AccountId { get; private set; }
    public ExpensePrivacy Privacy { get; private set; }
    public int SortOrder { get; private set; }

    public void LinkAccount(Guid? accountId) => AccountId = Check.OptionalId(accountId);

    public void SetPrivacy(ExpensePrivacy privacy) => Privacy = Check.Defined(privacy, "privacy");
}

/// <summary>The expense categories every shop starts with (reference data), each with its own account.</summary>
public static class DefaultExpenseCategories
{
    public sealed record Definition(string Name, string AccountCode, ExpensePrivacy Privacy = ExpensePrivacy.Normal);

    public static IReadOnlyList<Definition> All { get; } =
    [
        new("Shop Rent", SystemAccounts.ShopRent),
        new("Electricity", SystemAccounts.Electricity),
        new("Employee Salaries", SystemAccounts.EmployeeSalaries, ExpensePrivacy.Salary),
        new("Employee Commission", SystemAccounts.EmployeeCommission, ExpensePrivacy.Salary),
        new("Transportation", SystemAccounts.Transportation),
        new("Freight", SystemAccounts.Freight),
        new("Marketing", SystemAccounts.Marketing),
        new("Internet", SystemAccounts.Internet),
        new("Packaging", SystemAccounts.Packaging),
        new("Shopping Bags", SystemAccounts.ShoppingBags),
        new("Cleaning", SystemAccounts.Cleaning),
        new("Maintenance", SystemAccounts.Maintenance),
        new("Tea and Refreshments", SystemAccounts.TeaAndRefreshments),
        new("Bank Charges", SystemAccounts.BankCharges),
        new("Miscellaneous", SystemAccounts.Miscellaneous),
    ];
}

/// <summary>Which cash an expense was paid with.</summary>
public enum CashSource
{
    /// <summary>The till's drawer, during an open shift: the shift expects that much less cash.</summary>
    Drawer = 1,

    /// <summary>The petty cash box.</summary>
    PettyCash = 2,

    /// <summary>The owner's own pocket: the owner put that much into the business.</summary>
    OwnersPocket = 3,
}

/// <summary>
/// An operating expense (its voucher). Draft = waiting for approval, posted = in the accounts, cancelled = not approved.
/// An expense entered as not paid yet is owed (Expenses payable) until its <see cref="ExpensePayment"/> is recorded.
/// A posted expense never changes: a mistake is corrected by a reversing expense (<see cref="ReversesExpenseId"/>).
/// Stock purchases and their freight, supplier payments and the owner's own money are never expenses.
/// </summary>
public sealed class Expense : PostableDocument
{
    public const int DescriptionMaxLength = 200;
    public const int PayeeMaxLength = 150;
    public const int ReferenceMaxLength = 100;

    private Expense()
    {
        Description = string.Empty;
    }

    public Expense(Guid branchId, Guid expenseCategoryId, string description, decimal amount, DateOnly expenseDate, string? payee, string? reference, Guid userId,
        Guid idempotencyKey)
        : base(branchId)
    {
        ExpenseCategoryId = Check.Id(expenseCategoryId, "expense category");
        Description = Check.Required(description, DescriptionMaxLength, "Description");
        Amount = Check.PositiveAmount(amount, "Amount");
        ExpenseDate = expenseDate;
        Payee = Check.Optional(payee, PayeeMaxLength, "Paid to");
        Reference = Check.Optional(reference, ReferenceMaxLength, "Reference");
        EnteredByUserId = Check.Id(userId, "user");
        IdempotencyKey = Check.Id(idempotencyKey, "expense key");
    }

    public Guid ExpenseCategoryId { get; private set; }
    public string Description { get; private set; }
    public decimal Amount { get; private set; }
    public DateOnly ExpenseDate { get; private set; }
    public string? Payee { get; private set; }
    public string? Reference { get; private set; }
    public Guid EnteredByUserId { get; private set; }

    /// <summary>True when it was entered as paid; false for a bill to pay later.</summary>
    public bool PaidAtEntry { get; private set; }

    /// <summary>How it is paid when entered as paid.</summary>
    public Guid? PaymentMethodId { get; private set; }
    public CashSource? CashSource { get; private set; }

    /// <summary>When an unpaid bill should be paid (optional).</summary>
    public DateOnly? DueDate { get; private set; }

    /// <summary>The person who approved it: themselves when they may approve expenses, or later from the waiting list.</summary>
    public Guid? ApprovedByUserId { get; private set; }

    /// <summary>The approval given by a manager on the spot.</summary>
    public Guid? ApprovalId { get; private set; }

    /// <summary>The regular expense this was entered from, and the date it was due: each due date can be entered once.</summary>
    public Guid? RecurringExpenseId { get; private set; }
    public DateOnly? RecurringDueDate { get; private set; }

    /// <summary>The posted expense this one takes back.</summary>
    public Guid? ReversesExpenseId { get; private set; }
    public Guid IdempotencyKey { get; private set; }

    public bool IsReversal => ReversesExpenseId is not null;

    /// <summary>What it adds to the shop's expenses: negative for a reversal.</summary>
    public decimal Effect => IsReversal ? -Amount : Amount;

    public void SetPaid(Guid paymentMethodId, CashSource? cashSource)
    {
        EnsureDraft();
        PaymentMethodId = Check.Id(paymentMethodId, "payment method");
        CashSource = cashSource is { } source ? Check.Defined(source, "cash source") : null;
        PaidAtEntry = true;
        DueDate = null;
    }

    public void SetUnpaid(DateOnly? dueDate)
    {
        EnsureDraft();
        PaidAtEntry = false;
        PaymentMethodId = null;
        CashSource = null;
        DueDate = dueDate is { } due && due < ExpenseDate ? throw new DomainException("The date to pay by cannot be before the date of the bill.") : dueDate;
    }

    public void SetApproval(Guid? approvedByUserId, Guid? approvalId)
    {
        EnsureDraft();
        ApprovedByUserId = Check.OptionalId(approvedByUserId);
        ApprovalId = Check.OptionalId(approvalId);
    }

    public void SetRecurring(Guid recurringExpenseId, DateOnly dueDate)
    {
        EnsureDraft();
        RecurringExpenseId = Check.Id(recurringExpenseId, "regular expense");
        RecurringDueDate = dueDate;
    }

    /// <summary>A new draft that takes back the whole of <paramref name="original"/>.</summary>
    public static Expense Reversal(Expense original, string reason, DateOnly date, Guid userId, Guid idempotencyKey, Guid? approvedByUserId, Guid? approvalId)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Status != DocumentStatus.Posted)
        {
            throw new DomainException("Only a recorded expense can be reversed.");
        }

        if (original.IsReversal)
        {
            throw new DomainException("A reversal cannot itself be reversed. Enter the expense again instead.");
        }

        var why = Check.Required(reason, NotesMaxLength, "Reason");
        var reversal = new Expense(original.BranchId, original.ExpenseCategoryId, $"Reversal of {original.Number}", original.Amount,
            date < original.ExpenseDate ? original.ExpenseDate : date, original.Payee, original.Reference, userId, idempotencyKey)
        {
            ReversesExpenseId = original.Id,
            PaidAtEntry = original.PaidAtEntry,
            PaymentMethodId = original.PaymentMethodId,
            CashSource = original.CashSource,
        };
        reversal.SetNotes(why);
        reversal.SetApproval(approvedByUserId, approvalId);
        return reversal;
    }

    protected override void ValidateForPosting()
    {
        if (PaidAtEntry && PaymentMethodId is null)
        {
            throw new DomainException("Choose how the expense was paid.");
        }
    }
}

/// <summary>
/// The money paid for an expense (append-only, one per expense): together with the expense, or later for an unpaid
/// bill. For a reversal it is the money put back.
/// </summary>
public sealed class ExpensePayment : Entity, IAppendOnly
{
    private ExpensePayment()
    {
    }

    public ExpensePayment(Guid expenseId, DateOnly paidOn, decimal amount, Guid paymentMethodId, CashSource? cashSource, Guid accountId, Guid? cashMovementId,
        string? reference, DateTime recordedAtUtc, Guid userId, Guid idempotencyKey, Guid? approvalId)
    {
        ExpenseId = Check.Id(expenseId, "expense");
        PaidOn = paidOn;
        Amount = Check.PositiveAmount(amount, "Amount");
        PaymentMethodId = Check.Id(paymentMethodId, "payment method");
        CashSource = cashSource is { } source ? Check.Defined(source, "cash source") : null;
        AccountId = Check.Id(accountId, "account");
        CashMovementId = Check.OptionalId(cashMovementId);
        Reference = Check.Optional(reference, Expense.ReferenceMaxLength, "Reference");
        RecordedAtUtc = recordedAtUtc;
        UserId = Check.Id(userId, "user");
        IdempotencyKey = Check.Id(idempotencyKey, "payment key");
        ApprovalId = Check.OptionalId(approvalId);
    }

    public const int ReferenceMaxLength = Expense.ReferenceMaxLength;

    public Guid ExpenseId { get; private set; }
    public DateOnly PaidOn { get; private set; }
    public decimal Amount { get; private set; }
    public Guid PaymentMethodId { get; private set; }
    public CashSource? CashSource { get; private set; }

    /// <summary>The account the money left (cash in shop, petty cash, bank, wallet, owner's capital).</summary>
    public Guid AccountId { get; private set; }

    /// <summary>The drawer entry of cash paid from the till; the expense has the accounts entry, the drawer entry has none.</summary>
    public Guid? CashMovementId { get; private set; }
    public string? Reference { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }
    public Guid UserId { get; private set; }
    public Guid IdempotencyKey { get; private set; }
    public Guid? ApprovalId { get; private set; }
}

public enum RecurringFrequency
{
    Weekly = 1,
    Monthly = 2,
    Quarterly = 3,
    Yearly = 4,
}

/// <summary>
/// A regular expense such as rent or internet. It never posts anything by itself: when it falls due it is offered to
/// be entered, and each due date can be entered or skipped once.
/// </summary>
public sealed class RecurringExpense : AuditableEntity
{
    public const int DescriptionMaxLength = Expense.DescriptionMaxLength;
    public const int PayeeMaxLength = Expense.PayeeMaxLength;

    private RecurringExpense()
    {
        Description = string.Empty;
    }

    public RecurringExpense(Guid branchId, Guid expenseCategoryId, string description, decimal amount, string? payee, RecurringFrequency frequency,
        DateOnly startDate, DateOnly? endDate)
    {
        BranchId = Check.Id(branchId, "branch");
        Description = string.Empty;
        Update(expenseCategoryId, description, amount, payee);
        SetSchedule(frequency, startDate, endDate);
        IsActive = true;
    }

    public Guid BranchId { get; private set; }
    public Guid ExpenseCategoryId { get; private set; }
    public string Description { get; private set; }

    /// <summary>The usual amount; it can be changed each time it is entered.</summary>
    public decimal Amount { get; private set; }
    public string? Payee { get; private set; }
    public RecurringFrequency Frequency { get; private set; }

    /// <summary>The first due date. Later ones keep its day ("the 31st" is the last day of a shorter month).</summary>
    public DateOnly StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }

    /// <summary>How many due dates were entered or skipped.</summary>
    public int Handled { get; private set; }

    /// <summary>The earliest due date not yet entered or skipped.</summary>
    public DateOnly NextDueDate { get; private set; }
    public bool IsActive { get; private set; }

    public bool IsFinished => EndDate is { } end && NextDueDate > end;

    public bool IsDue(DateOnly today) => IsActive && !IsFinished && NextDueDate <= today;

    public void Update(Guid expenseCategoryId, string description, decimal amount, string? payee)
    {
        ExpenseCategoryId = Check.Id(expenseCategoryId, "expense category");
        Description = Check.Required(description, DescriptionMaxLength, "Description");
        Amount = Check.PositiveAmount(amount, "Amount");
        Payee = Check.Optional(payee, PayeeMaxLength, "Paid to");
    }

    /// <summary>Changes when it falls due. A changed frequency or first date starts counting again from that date.</summary>
    public void SetSchedule(RecurringFrequency frequency, DateOnly startDate, DateOnly? endDate)
    {
        Check.Defined(frequency, "how often");
        EndDate = Check.EndNotBeforeStart(startDate, endDate, "A regular expense");
        if (frequency != Frequency || startDate != StartDate)
        {
            Frequency = frequency;
            StartDate = startDate;
            Handled = 0;
            NextDueDate = startDate;
        }
    }

    public void SetActive(bool active) => IsActive = active;

    /// <summary>Marks <paramref name="dueDate"/> as entered or skipped and moves on to the next one.</summary>
    public void Advance(DateOnly dueDate)
    {
        if (dueDate != NextDueDate)
        {
            throw new DomainException($"\"{Description}\" due on {dueDate:dd-MMM-yyyy} was already entered or skipped.");
        }

        Handled++;
        NextDueDate = DueDate(Handled);
    }

    /// <summary>The due date number <paramref name="index"/> (0 = the first).</summary>
    public DateOnly DueDate(int index) => Frequency switch
    {
        RecurringFrequency.Weekly => StartDate.AddDays(7 * index),
        RecurringFrequency.Monthly => StartDate.AddMonths(index),
        RecurringFrequency.Quarterly => StartDate.AddMonths(3 * index),
        _ => StartDate.AddYears(index),
    };
}

/// <summary>What the shop plans to spend on a category in one month.</summary>
public sealed class ExpenseBudget : AuditableEntity
{
    private ExpenseBudget()
    {
    }

    public ExpenseBudget(Guid branchId, Guid expenseCategoryId, DateOnly month, decimal amount)
    {
        BranchId = Check.Id(branchId, "branch");
        ExpenseCategoryId = Check.Id(expenseCategoryId, "expense category");
        Month = new DateOnly(month.Year, month.Month, 1);
        SetAmount(amount);
    }

    public Guid BranchId { get; private set; }
    public Guid ExpenseCategoryId { get; private set; }

    /// <summary>The first day of the month.</summary>
    public DateOnly Month { get; private set; }
    public decimal Amount { get; private set; }

    public void SetAmount(decimal amount) => Amount = Check.Amount(amount, "Budget");
}

public enum OwnerMoneyKind
{
    /// <summary>The owner took money out for themselves (drawings): never an expense.</summary>
    Drawing = 1,

    /// <summary>The owner put money into the business (capital): never income.</summary>
    Contribution = 2,
}

/// <summary>
/// Money the owner takes from or puts into the petty cash, a bank account or a wallet (append-only). Cash taken from or
/// put into the till's drawer is a cash movement of the shift instead. Its number is that of its journal entry.
/// </summary>
public sealed class OwnerTransaction : Entity, IAppendOnly
{
    public const int DescriptionMaxLength = 200;
    public const int ReferenceMaxLength = 100;
    public const int JournalNumberMaxLength = PostableDocument.NumberMaxLength;

    private OwnerTransaction()
    {
        Description = string.Empty;
        JournalNumber = string.Empty;
    }

    public OwnerTransaction(Guid id, Guid branchId, OwnerMoneyKind kind, DateOnly date, decimal amount, Guid paymentMethodId, CashSource? cashSource, Guid accountId,
        string description, string? reference, string journalNumber, DateTime recordedAtUtc, Guid userId, Guid idempotencyKey)
        : this()
    {
        Id = Check.Id(id, "entry");
        BranchId = Check.Id(branchId, "branch");
        Kind = Check.Defined(kind, "kind");
        Date = date;
        Amount = Check.PositiveAmount(amount, "Amount");
        PaymentMethodId = Check.Id(paymentMethodId, "payment method");
        CashSource = cashSource is { } source ? Check.Defined(source, "cash source") : null;
        AccountId = Check.Id(accountId, "account");
        Description = Check.Required(description, DescriptionMaxLength, "Description");
        Reference = Check.Optional(reference, ReferenceMaxLength, "Reference");
        JournalNumber = Check.Required(journalNumber, JournalNumberMaxLength, "Journal number");
        RecordedAtUtc = recordedAtUtc;
        UserId = Check.Id(userId, "user");
        IdempotencyKey = Check.Id(idempotencyKey, "entry key");
    }

    public Guid BranchId { get; private set; }
    public OwnerMoneyKind Kind { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal Amount { get; private set; }
    public Guid PaymentMethodId { get; private set; }
    public CashSource? CashSource { get; private set; }
    public Guid AccountId { get; private set; }
    public string Description { get; private set; }
    public string? Reference { get; private set; }
    public string JournalNumber { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }
    public Guid UserId { get; private set; }
    public Guid IdempotencyKey { get; private set; }
    public Guid? ReversesId { get; private set; }

    public bool IsReversal => ReversesId is not null;

    public decimal Effect => IsReversal ? -Amount : Amount;

    public static OwnerTransaction Reversal(Guid id, OwnerTransaction original, string reason, DateOnly date, string journalNumber, DateTime recordedAtUtc, Guid userId,
        Guid idempotencyKey)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.IsReversal)
        {
            throw new DomainException("A correction cannot itself be corrected. Record the entry again instead.");
        }

        return new OwnerTransaction(id, original.BranchId, original.Kind, date < original.Date ? original.Date : date, original.Amount, original.PaymentMethodId,
            original.CashSource, original.AccountId, reason, original.Reference, journalNumber, recordedAtUtc, userId, idempotencyKey)
        {
            ReversesId = original.Id,
        };
    }
}

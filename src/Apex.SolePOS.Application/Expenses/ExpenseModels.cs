using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Finance;

namespace Apex.SolePOS.Application.Expenses;

/// <summary>A category offered on the form, with a short hint when people often mix it up with something else.</summary>
public sealed record ExpenseCategoryOption(Guid Id, string Name, ExpensePrivacy Privacy, string? Hint)
{
    public override string ToString() => Name;
}

/// <summary>A way of paying an expense: one of the three kinds of cash, or a bank or wallet payment.</summary>
public sealed record ExpensePaymentOption(Guid MethodId, CashSource? CashSource, string Name, bool RequiresReference, string? Hint)
{
    public override string ToString() => Name;
}

public sealed record ExpenseBranchOption(Guid Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Everything the expense form needs, and what the signed-in person may do.</summary>
public sealed record ExpenseDesk(IReadOnlyList<ExpenseCategoryOption> Categories, IReadOnlyList<ExpenseBranchOption> Branches, Guid BranchId,
    IReadOnlyList<ExpensePaymentOption> PaymentOptions, decimal ApprovalLimit, DateOnly Today);

public sealed record ExpenseReceiptFile(string FileName, byte[] Data);

/// <summary>An expense typed on the form. The same <see cref="IdempotencyKey"/> is recorded once.</summary>
public sealed record NewExpense(Guid BranchId, DateOnly Date, Guid CategoryId, string? Description, decimal Amount, Guid IdempotencyKey)
{
    /// <summary>False for a bill to be paid later.</summary>
    public bool IsPaid { get; init; } = true;
    public Guid? PaymentMethodId { get; init; }
    public CashSource? CashSource { get; init; }
    public DateOnly? DueDate { get; init; }
    public string? Payee { get; init; }
    public string? Reference { get; init; }
    public string? Notes { get; init; }
    public ExpenseReceiptFile? Receipt { get; init; }

    /// <summary>The regular expense it is entered from, with the date it was due.</summary>
    public Guid? RecurringExpenseId { get; init; }
    public DateOnly? RecurringDueDate { get; init; }

    /// <summary>Given by a manager on the spot, when it needs approval.</summary>
    public ManagerApprovalRequest? Approval { get; init; }

    /// <summary>Puts it on the waiting list when it needs approval and no manager is here.</summary>
    public bool SendForApproval { get; init; }

    /// <summary>True after the person confirmed that it is not the same expense entered twice.</summary>
    public bool AllowDuplicate { get; init; }
}

public sealed record ExpenseResult(Guid Id, string? Number, bool WaitingForApproval, string Message);

public sealed record PayExpenseRequest(Guid ExpenseId, DateOnly PaidOn, Guid PaymentMethodId, CashSource? CashSource, string? Reference, Guid IdempotencyKey,
    ManagerApprovalRequest? Approval = null);

/// <param name="CashBackInDrawer">
/// For cash paid from the drawer during a shift that is closed now: true when the cash was put back into the drawer of
/// the open shift; false when only the entry was wrong (the closing count already showed the difference).
/// </param>
public sealed record ReverseExpenseRequest(Guid ExpenseId, string? Reason, Guid IdempotencyKey, bool CashBackInDrawer = false,
    ManagerApprovalRequest? Approval = null);

public enum ExpenseState
{
    Paid = 0,
    Unpaid = 1,
    Waiting = 2,
    NotApproved = 3,

    /// <summary>Taken back by a later entry.</summary>
    Reversed = 4,

    /// <summary>The entry that takes another one back.</summary>
    Reversal = 5,
}

public enum ExpenseFilter
{
    All = 0,
    Cash = 1,
    Bank = 2,
    Unpaid = 3,
    Waiting = 4,
    Reversed = 5,
    NotApproved = 6,
}

public sealed record ExpenseQuery(DateOnly? From = null, DateOnly? To = null, ExpenseFilter Filter = ExpenseFilter.All, Guid? CategoryId = null, string? Search = null);

public sealed record ExpenseItem(Guid Id, string? Number, DateOnly Date, Guid CategoryId, string Category, string Description, string? Payee, decimal Amount,
    ExpenseState State, string PaidBy, DateOnly? DueDate, string EnteredBy, bool HasReceipt, string Branch)
{
    /// <summary>What it adds to the expenses; a reversal takes away.</summary>
    public decimal Effect => State switch
    {
        ExpenseState.Reversal => -Amount,
        ExpenseState.Waiting or ExpenseState.NotApproved => 0m,
        _ => Amount,
    };
}

/// <param name="TillExpenses">Expenses paid out on the Cash and Shifts page in the period (they are not vouchers).</param>
/// <param name="HiddenNote">Says which expenses are left out because the person may not see them.</param>
public sealed record ExpenseList(IReadOnlyList<ExpenseItem> Items, decimal Total, decimal TillExpenses, string? HiddenNote);

public sealed record ExpenseReceiptInfo(Guid Id, string FileName, string ContentType, int Bytes);

public sealed record ExpenseHistoryLine(DateTime WhenUtc, string Text, string By);

/// <summary>One voucher in full, with what happened to it.</summary>
public sealed record ExpenseDetails(ExpenseItem Item, string? Reference, string? Notes, string? ApprovedBy, DateOnly? PaidOn, string? PaymentReference,
    IReadOnlyList<ExpenseReceiptInfo> Receipts, IReadOnlyList<ExpenseHistoryLine> History, string? ReversedByNumber, string? ReversesNumber,
    bool CashLeftClosedShift, DateTime EnteredAtUtc);

/// <summary>The figures at the top of the page and on the dashboard.</summary>
public sealed record ExpenseGlance(decimal Today, decimal ThisMonth, int UnpaidCount, decimal UnpaidTotal, int WaitingCount, int DueCount);

// ------------------------------------------------------------------ set-up

public sealed record ExpenseCategoryItem(Guid Id, string Name, ExpensePrivacy Privacy, bool IsActive, string Account);

public sealed record RecurringExpenseInput(Guid? Id, Guid BranchId, Guid CategoryId, string? Description, decimal Amount, string? Payee,
    RecurringFrequency Frequency, DateOnly FirstDueDate, DateOnly? EndDate, bool IsActive);

public sealed record RecurringExpenseItem(Guid Id, Guid BranchId, Guid CategoryId, string Category, string Description, decimal Amount, string? Payee,
    RecurringFrequency Frequency, DateOnly FirstDueDate, DateOnly? EndDate, DateOnly NextDueDate, bool IsActive, bool IsDue, bool IsFinished);

public sealed record BudgetLine(Guid CategoryId, string Category, decimal Budget, decimal Spent)
{
    public decimal Left => Budget - Spent;
}

// ------------------------------------------------------------------ owner's money

public sealed record OwnerMoneyRequest(OwnerMoneyKind Kind, DateOnly Date, decimal Amount, Guid PaymentMethodId, CashSource? CashSource, string? Description,
    string? Reference, Guid IdempotencyKey);

/// <param name="Id">Null for cash put into or taken out of the drawer on the Cash and Shifts page.</param>
public sealed record OwnerMoneyItem(Guid? Id, DateOnly Date, OwnerMoneyKind Kind, decimal Amount, string Through, string Description, string? Number,
    string EnteredBy, bool IsReversal, bool IsReversed);

/// <summary>The same amount, category and day were entered before: the screen asks whether it is really a second expense.</summary>
public sealed class PossibleDuplicateExpenseException : Common.AppValidationException
{
    public PossibleDuplicateExpenseException() { }
    public PossibleDuplicateExpenseException(string message) : base(message) { }
    public PossibleDuplicateExpenseException(string message, Exception innerException) : base(message, innerException) { }
}

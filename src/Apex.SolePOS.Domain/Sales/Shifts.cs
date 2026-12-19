using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Sales;

public enum ShiftStatus
{
    Open = 0,
    Closed = 1,
}

/// <summary>
/// A cashier's working period at a counter: opening cash, sales, cash in and out, and the closing count.
/// Only one shift can be open per counter (filtered unique index). A closed shift can never change (trigger).
/// No cash drawer hardware is needed: the cash is counted by hand.
/// </summary>
public sealed class CashierShift : AuditableEntity
{
    public const int NotesMaxLength = 500;

    private CashierShift()
    {
        Number = string.Empty;
    }

    public CashierShift(Guid branchId, Guid counterId, Guid cashierUserId, string number, decimal openingFloat, DateTime openedAtUtc, DateOnly businessDate)
        : this()
    {
        BranchId = Check.Id(branchId, "branch");
        CounterId = Check.Id(counterId, "counter");
        CashierUserId = Check.Id(cashierUserId, "cashier");
        Number = Check.Required(number, PostableDocument.NumberMaxLength, "Shift number");
        OpeningFloat = Check.Amount(openingFloat, "Opening cash");
        OpenedAtUtc = openedAtUtc;
        BusinessDate = businessDate;
        Status = ShiftStatus.Open;
    }

    public Guid BranchId { get; private set; }
    public Guid CounterId { get; private set; }
    public Guid CashierUserId { get; private set; }
    public string Number { get; private set; }
    public ShiftStatus Status { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public DateTime OpenedAtUtc { get; private set; }
    public decimal OpeningFloat { get; private set; }

    /// <summary>The shift handed over to this one (its closing count became this opening cash).</summary>
    public Guid? PreviousShiftId { get; private set; }

    /// <summary>
    /// Opening cash minus the cash counted when the counter's previous shift closed: what changed in the drawer while
    /// no shift was open (null for a counter's first shift).
    /// </summary>
    public decimal? OpeningDifference { get; private set; }

    /// <summary>What the cashier noted when opening (for example why the opening cash differs).</summary>
    public string? OpeningNotes { get; private set; }

    public DateTime? ClosedAtUtc { get; private set; }
    public Guid? ClosedByUserId { get; private set; }

    /// <summary>Cash that should be in the drawer at closing, worked out from the sales, refunds and cash movements.</summary>
    public decimal? ExpectedCash { get; private set; }
    public decimal? CountedCash { get; private set; }

    /// <summary>Counted minus expected: negative is a shortage, positive an excess.</summary>
    public decimal? CashDifference { get; private set; }

    /// <summary>The manager approval of a cash difference above the shop's limit.</summary>
    public Guid? ApprovalId { get; private set; }
    public string? Notes { get; private set; }

    public bool IsOpen => Status == ShiftStatus.Open;

    /// <summary>Records how this shift's opening cash compares with the previous shift's closing count (or hand-over).</summary>
    public void SetOpening(Guid? previousShiftId, decimal? previousClosingCash, string? notes)
    {
        EnsureOpen();
        PreviousShiftId = Check.OptionalId(previousShiftId);
        OpeningDifference = previousClosingCash is { } previous ? OpeningFloat - previous : null;
        OpeningNotes = Check.Optional(notes, NotesMaxLength, "Notes");
    }

    public void Close(decimal expectedCash, decimal countedCash, DateTime nowUtc, Guid? userId, string? notes, Guid? approvalId = null)
    {
        EnsureOpen();
        ExpectedCash = Check.SignedAmount(expectedCash, "Expected cash");
        CountedCash = Check.Amount(countedCash, "Counted cash");
        CashDifference = CountedCash - ExpectedCash;
        ClosedAtUtc = nowUtc;
        ClosedByUserId = userId;
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
        ApprovalId = Check.OptionalId(approvalId);
        Status = ShiftStatus.Closed;
    }

    private void EnsureOpen()
    {
        if (Status != ShiftStatus.Open)
        {
            throw new DomainException($"Shift {Number} is already closed.");
        }
    }
}

/// <summary>Why cash went into or out of the drawer outside a sale or a refund.</summary>
public enum CashMovementType
{
    /// <summary>Cash put into the drawer by the owner or a manager (for example more change).</summary>
    Deposit = 0,

    /// <summary>Cash taken out of the drawer by the owner.</summary>
    Withdrawal = 1,

    /// <summary>Other cash received (not a sale), for example scrap cartons sold.</summary>
    Receipt = 2,

    /// <summary>A shop expense paid from the drawer (tea, cleaning, courier).</summary>
    Expense = 3,

    /// <summary>Cash moved from the drawer to the petty cash box.</summary>
    PettyCash = 4,

    /// <summary>Cash taken from the drawer to be paid into the bank.</summary>
    BankDeposit = 5,

    /// <summary>Cash put into the drawer by an entry made in Accounts (a customer paying what they owe, a gift card, cash drawn from the bank). That entry posts it.</summary>
    FromAccounts = 6,

    /// <summary>Cash paid to a supplier from the drawer. The supplier payment posts it.</summary>
    SupplierPayment = 7,
}

/// <summary>Cash put into or taken out of the drawer outside a sale (append-only). Each one posts one journal entry.</summary>
public sealed class CashMovement : Entity, IAppendOnly
{
    public const int ReasonMaxLength = 200;
    public const int ReferenceMaxLength = 100;

    private CashMovement()
    {
        Reason = string.Empty;
    }

    public CashMovement(Guid cashierShiftId, CashMovementType type, decimal amount, string reason, string? reference, DateTime occurredAtUtc, Guid userId,
        Guid idempotencyKey, Guid? approvalId)
        : this()
    {
        CashierShiftId = Check.Id(cashierShiftId, "shift");
        Type = Check.Defined(type, "movement type");
        Amount = Check.PositiveAmount(amount, "Amount");
        Reason = Check.Required(reason, ReasonMaxLength, "Reason");
        Reference = Check.Optional(reference, ReferenceMaxLength, "Paid to or slip number");
        OccurredAtUtc = occurredAtUtc;
        UserId = Check.Id(userId, "user");
        IdempotencyKey = Check.Id(idempotencyKey, "movement key");
        ApprovalId = Check.OptionalId(approvalId);
    }

    public Guid CashierShiftId { get; private set; }
    public CashMovementType Type { get; private set; }
    public decimal Amount { get; private set; }
    public string Reason { get; private set; }

    /// <summary>Who was paid, or the bank deposit slip number.</summary>
    public string? Reference { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public Guid UserId { get; private set; }
    public Guid IdempotencyKey { get; private set; }

    /// <summary>The manager approval of a deposit, withdrawal, petty cash or bank deposit, or of an expense above the limit.</summary>
    public Guid? ApprovalId { get; private set; }

    /// <summary>Reverses an earlier movement entered by mistake (same type, opposite effect).</summary>
    public Guid? ReversesMovementId { get; private set; }

    public bool IsReversal => ReversesMovementId is not null;

    /// <summary>True when another document (made in Accounts or Purchasing) caused the entry and posts it; it is corrected there.</summary>
    public static bool PostedElsewhere(CashMovementType type) => type is CashMovementType.FromAccounts or CashMovementType.SupplierPayment;

    /// <summary>True for the types that bring cash into the drawer.</summary>
    public static bool BringsCashIn(CashMovementType type) => type is CashMovementType.Deposit or CashMovementType.Receipt or CashMovementType.FromAccounts;

    /// <summary>What this movement did to the cash in the drawer: positive in, negative out.</summary>
    public decimal DrawerEffect => (BringsCashIn(Type) ? Amount : -Amount) * (IsReversal ? -1 : 1);

    /// <param name="shiftId">The open shift whose drawer the correction changes; null for the shift of the first entry.</param>
    public static CashMovement Reversal(CashMovement original, string reason, DateTime occurredAtUtc, Guid userId, Guid idempotencyKey, Guid? approvalId,
        Guid? shiftId = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.IsReversal)
        {
            throw new DomainException("A correction cannot itself be reversed. Record the cash movement again instead.");
        }

        return new CashMovement(shiftId ?? original.CashierShiftId, original.Type, original.Amount, reason, original.Reference, occurredAtUtc, userId, idempotencyKey,
            approvalId)
        {
            ReversesMovementId = original.Id,
        };
    }
}

public enum CashCountPurpose
{
    Opening = 0,
    Closing = 1,
}

/// <summary>
/// Cash counted by hand at the opening or closing of a shift, optionally note by note (append-only). A count typed as a
/// single total has no lines: the whole amount is in <see cref="OtherAmount"/>.
/// </summary>
public sealed class CashCount : Entity, IAppendOnly
{
    public const int MaxLines = 30;
    public const int MaxPieces = 1_000_000;

    private readonly List<CashCountLine> _lines = [];

    private CashCount()
    {
    }

    public CashCount(Guid cashierShiftId, CashCountPurpose purpose, IEnumerable<(decimal Denomination, int Quantity)> notes, decimal otherAmount,
        DateTime countedAtUtc, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(notes);
        CashierShiftId = Check.Id(cashierShiftId, "shift");
        Purpose = Check.Defined(purpose, "count");
        CountedAtUtc = countedAtUtc;
        UserId = Check.Id(userId, "user");
        OtherAmount = Check.Amount(otherAmount, "Other cash (coins and other notes)");
        var seen = new HashSet<decimal>();
        foreach (var (denomination, quantity) in notes)
        {
            if (quantity == 0)
            {
                continue;
            }

            if (!seen.Add(denomination))
            {
                throw new DomainException($"Rs {denomination:0.##} notes are counted twice.");
            }

            _lines.Add(new CashCountLine(Id, denomination, quantity));
        }

        if (_lines.Count > MaxLines)
        {
            throw new DomainException($"A count can have at most {MaxLines} kinds of notes.");
        }

        Total = _lines.Sum(l => l.Amount) + OtherAmount;
    }

    public Guid CashierShiftId { get; private set; }
    public CashCountPurpose Purpose { get; private set; }
    public DateTime CountedAtUtc { get; private set; }
    public Guid UserId { get; private set; }

    /// <summary>Coins, other notes, or the whole amount when it was not counted note by note.</summary>
    public decimal OtherAmount { get; private set; }
    public decimal Total { get; private set; }
    public IReadOnlyList<CashCountLine> Lines => _lines;
}

/// <summary>How many notes of one value were counted.</summary>
public sealed class CashCountLine : Entity, IAppendOnly
{
    private CashCountLine()
    {
    }

    internal CashCountLine(Guid cashCountId, decimal denomination, int quantity)
    {
        CashCountId = cashCountId;
        Denomination = CashDenominations.IsValid(denomination) ? denomination : throw new DomainException("A note or coin value must be a positive amount in rupees.");
        Quantity = quantity is > 0 and <= CashCount.MaxPieces
            ? quantity
            : throw new DomainException($"Type how many Rs {denomination:0.##} notes there are (0 to {CashCount.MaxPieces:N0}).");
        Amount = Money.Round(denomination * quantity);
    }

    public Guid CashCountId { get; private set; }
    public decimal Denomination { get; private set; }
    public int Quantity { get; private set; }
    public decimal Amount { get; private set; }
}

/// <summary>The note and coin values offered when cash is counted. The shop can change the list in Settings.</summary>
public static class CashDenominations
{
    public const int MaxCount = 20;
    public const decimal MaxValue = 100_000m;

    /// <summary>Pakistani rupee notes in common use, largest first.</summary>
    public static IReadOnlyList<decimal> Default { get; } = [5000m, 1000m, 500m, 100m, 50m, 20m, 10m];

    public static bool IsValid(decimal value) => value is > 0 and <= MaxValue && decimal.Round(value, 2) == value;

    /// <summary>Sorted largest first, without repeats; null with a message when a value is not valid.</summary>
    public static (IReadOnlyList<decimal>? Values, string? Error) Normalize(IEnumerable<decimal> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = values.Distinct().OrderDescending().ToList();
        if (list.Count == 0)
        {
            return (null, "Keep at least one note value, for example 1000.");
        }

        if (list.Count > MaxCount)
        {
            return (null, $"Use at most {MaxCount} note and coin values.");
        }

        return list.All(IsValid) ? (list, null) : (null, "Each note or coin value must be a positive amount in rupees, for example 5000, 500 or 10.");
    }
}

/// <summary>
/// The cash a drawer should hold, from the shift's records: opening cash + cash receipts + deposits − cash refunds −
/// cash expenses − withdrawals. Sales and refunds come from their own documents (never typed again as a movement).
/// </summary>
/// <param name="Opening">Cash counted at the opening.</param>
/// <param name="CashSales">Cash taken for sales, less the change given back.</param>
/// <param name="CashRefunds">Cash paid back to customers for returns.</param>
public sealed record DrawerTotals(
    decimal Opening,
    decimal CashSales,
    decimal CashRefunds,
    decimal Receipts,
    decimal Deposits,
    decimal Expenses,
    decimal PettyCash,
    decimal Withdrawals,
    decimal BankDeposits,
    decimal FromAccounts = 0m,
    decimal SupplierPayments = 0m)
{
    public decimal CashReceipts => CashSales + Receipts + FromAccounts;
    public decimal CashIn => CashReceipts + Deposits;
    public decimal CashOut => CashRefunds + Expenses + PettyCash + Withdrawals + BankDeposits + SupplierPayments;
    public decimal Expected => Opening + CashIn - CashOut;

    public static DrawerTotals From(decimal opening, decimal cashSales, decimal cashRefunds, IEnumerable<CashMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(movements);
        var byType = movements.GroupBy(m => m.Type).ToDictionary(g => g.Key, g => g.Sum(m => m.IsReversal ? -m.Amount : m.Amount));
        decimal Of(CashMovementType type) => byType.GetValueOrDefault(type);
        return new DrawerTotals(opening, cashSales, cashRefunds, Of(CashMovementType.Receipt), Of(CashMovementType.Deposit), Of(CashMovementType.Expense),
            Of(CashMovementType.PettyCash), Of(CashMovementType.Withdrawal), Of(CashMovementType.BankDeposit),
            Of(CashMovementType.FromAccounts), Of(CashMovementType.SupplierPayment));
    }
}

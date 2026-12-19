using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Inventory;

/// <summary>Why stock was adjusted. Stored by name: existing names must never be renamed.</summary>
public enum AdjustmentReason
{
    /// <summary>Good pieces found damaged: moved to the damaged stock (still owned, not for sale).</summary>
    Damaged = 0,

    /// <summary>Pieces that cannot be found (shown as "Missing").</summary>
    Lost = 1,
    Found = 2,
    Correction = 3,
    OpeningStock = 4,
    Sample = 5,

    /// <summary>Damaged pieces thrown away or given up.</summary>
    DamagedWriteOff = 6,

    /// <summary>Damaged pieces repaired and put back for sale.</summary>
    Repaired = 7,
    Other = 9,
}

/// <summary>Whether an adjustment reason adds pieces, removes them, or may do either.</summary>
public enum AdjustmentDirection
{
    Add,
    Remove,
    Either,
}

/// <summary>What each adjustment reason does to the stock.</summary>
public static class AdjustmentReasons
{
    /// <summary>The reasons a person can choose for an adjustment (opening stock has its own screen).</summary>
    public static IReadOnlyList<AdjustmentReason> Selectable { get; } =
    [
        AdjustmentReason.Damaged, AdjustmentReason.Lost, AdjustmentReason.Found, AdjustmentReason.DamagedWriteOff, AdjustmentReason.Repaired,
        AdjustmentReason.Sample, AdjustmentReason.Correction, AdjustmentReason.Other,
    ];

    public static AdjustmentDirection Direction(AdjustmentReason reason) => reason switch
    {
        AdjustmentReason.Found or AdjustmentReason.OpeningStock or AdjustmentReason.Repaired => AdjustmentDirection.Add,
        AdjustmentReason.Damaged or AdjustmentReason.Lost or AdjustmentReason.Sample or AdjustmentReason.DamagedWriteOff => AdjustmentDirection.Remove,
        _ => AdjustmentDirection.Either,
    };

    /// <summary>
    /// The stock the pieces are taken from: damaged stock for write-offs and repairs (a repair takes damaged pieces
    /// and adds them to good stock), good stock otherwise.
    /// </summary>
    public static StockState SourceState(AdjustmentReason reason) =>
        reason is AdjustmentReason.DamagedWriteOff or AdjustmentReason.Repaired ? StockState.Damaged : StockState.Good;

    /// <summary>True when the pieces only move between good and damaged stock of the same warehouse (no loss or gain).</summary>
    public static bool MovesBetweenStates(AdjustmentReason reason) => reason is AdjustmentReason.Damaged or AdjustmentReason.Repaired;

    public static string Describe(AdjustmentReason reason) => reason switch
    {
        AdjustmentReason.Damaged => "Damaged",
        AdjustmentReason.Lost => "Missing",
        AdjustmentReason.Found => "Found",
        AdjustmentReason.Correction => "Correction",
        AdjustmentReason.OpeningStock => "Opening stock",
        AdjustmentReason.Sample => "Given as sample",
        AdjustmentReason.DamagedWriteOff => "Damaged written off",
        AdjustmentReason.Repaired => "Damaged repaired",
        _ => "Other",
    };

    /// <summary>A one-line explanation for the reason picker.</summary>
    public static string Explain(AdjustmentReason reason) => reason switch
    {
        AdjustmentReason.Damaged => "Moves good pairs to damaged stock (not for sale, still counted in value)",
        AdjustmentReason.Lost => "Removes pairs that cannot be found",
        AdjustmentReason.Found => "Adds pairs that were found",
        AdjustmentReason.DamagedWriteOff => "Removes damaged pairs that are thrown away",
        AdjustmentReason.Repaired => "Moves repaired pairs from damaged stock back to sale",
        AdjustmentReason.Sample => "Removes pairs given away as samples",
        AdjustmentReason.Correction => "Adds or removes pairs to correct a mistake (type − to remove)",
        AdjustmentReason.OpeningStock => "Adds the stock already in the shop",
        _ => "Adds or removes pairs for another reason (type − to remove)",
    };
}

/// <summary>
/// A manual stock correction in one warehouse (damaged, missing or found pieces, opening stock). A person who may not
/// approve adjustments sends it for approval; it stays a draft until a manager approves (posts) or rejects it.
/// </summary>
public sealed class StockAdjustment : PostableDocument
{
    public const int RejectionReasonMaxLength = 200;
    private readonly List<StockAdjustmentLine> _lines = [];

    private StockAdjustment()
    {
    }

    public StockAdjustment(Guid branchId, Guid warehouseId, DateOnly adjustmentDate, AdjustmentReason reason)
        : base(branchId)
    {
        WarehouseId = Check.Id(warehouseId, "warehouse");
        AdjustmentDate = adjustmentDate;
        Reason = Check.Defined(reason, "reason");
    }

    public Guid WarehouseId { get; private set; }
    public DateOnly AdjustmentDate { get; private set; }
    public AdjustmentReason Reason { get; private set; }

    /// <summary>Who approved the adjustment: the poster when they may approve, otherwise the manager.</summary>
    public Guid? ApprovedByUserId { get; private set; }

    /// <summary>The manager approval given on the spot, when the poster could not approve it themselves.</summary>
    public Guid? ManagerApprovalId { get; private set; }

    /// <summary>Who asked for approval, and when (null when it was posted straight away).</summary>
    public Guid? RequestedByUserId { get; private set; }
    public DateTime? ApprovalRequestedAtUtc { get; private set; }
    public Guid? RejectedByUserId { get; private set; }
    public string? RejectionReason { get; private set; }
    public IReadOnlyList<StockAdjustmentLine> Lines => _lines;

    public bool IsAwaitingApproval => IsDraft && ApprovalRequestedAtUtc is not null;

    public void RecordApproval(Guid approvedByUserId, Guid? managerApprovalId)
    {
        EnsureDraft();
        ApprovedByUserId = Check.Id(approvedByUserId, "approver");
        ManagerApprovalId = Check.OptionalId(managerApprovalId);
    }

    /// <summary>Sends the draft to a manager. Its lines can no longer change.</summary>
    public void RequestApproval(Guid requestedByUserId, DateTime nowUtc)
    {
        EnsureDraft();
        if (ApprovalRequestedAtUtc is not null)
        {
            throw new DomainException("This adjustment is already waiting for approval.");
        }

        ValidateForPosting();
        RequestedByUserId = Check.Id(requestedByUserId, "requester");
        ApprovalRequestedAtUtc = nowUtc;
    }

    /// <summary>A manager refuses the adjustment: it is cancelled and never changes the stock.</summary>
    public void Reject(Guid rejectedByUserId, string? reason)
    {
        EnsureDraft();
        if (ApprovalRequestedAtUtc is null)
        {
            throw new DomainException("Only an adjustment waiting for approval can be rejected.");
        }

        RejectedByUserId = Check.Id(rejectedByUserId, "manager");
        RejectionReason = Check.Optional(reason, RejectionReasonMaxLength, "Reason");
        Cancel();
    }

    public StockAdjustmentLine AddLine(Guid productVariantId, int quantityChange, decimal unitCost, string? notes = null)
    {
        EnsureDraft();
        if (ApprovalRequestedAtUtc is not null)
        {
            throw new DomainException("This adjustment is waiting for approval and can no longer change.");
        }

        if (_lines.Any(l => l.ProductVariantId == productVariantId))
        {
            throw new DomainException("Each size and colour can appear only once in an adjustment.");
        }

        var line = new StockAdjustmentLine(Id, _lines.Count + 1, productVariantId, quantityChange, unitCost, notes);
        _lines.Add(line);
        return line;
    }

    /// <summary>Records the cost per piece used when the line is posted (the average cost at that moment).</summary>
    public void SetLineCost(StockAdjustmentLine line, decimal unitCost)
    {
        ArgumentNullException.ThrowIfNull(line);
        EnsureDraft();
        if (!_lines.Contains(line))
        {
            throw new DomainException("The line does not belong to this adjustment.");
        }

        line.SetUnitCost(unitCost);
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item to the adjustment.");
        }

        var direction = AdjustmentReasons.Direction(Reason);
        if ((direction == AdjustmentDirection.Add && _lines.Any(l => l.QuantityChange < 0)) ||
            (direction == AdjustmentDirection.Remove && _lines.Any(l => l.QuantityChange > 0)))
        {
            throw new DomainException(direction == AdjustmentDirection.Add
                ? $"\"{AdjustmentReasons.Describe(Reason)}\" adds pairs: the quantities must be positive."
                : $"\"{AdjustmentReasons.Describe(Reason)}\" removes pairs: the quantities must be negative.");
        }
    }
}

public sealed class StockAdjustmentLine : DocumentLine
{
    public const int NotesMaxLength = 200;

    private StockAdjustmentLine()
    {
    }

    internal StockAdjustmentLine(Guid stockAdjustmentId, int lineNumber, Guid productVariantId, int quantityChange, decimal unitCost, string? notes)
    {
        StockAdjustmentId = stockAdjustmentId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "product variant");
        QuantityChange = Check.NonZeroQuantity(quantityChange, "Quantity change");
        UnitCost = Check.UnitCost(unitCost, "Unit cost");
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
    }

    public Guid StockAdjustmentId { get; private set; }
    public Guid ProductVariantId { get; private set; }

    /// <summary>
    /// Pieces added (+) or removed (−). "Damaged" removes pieces from good stock into damaged stock; "Repaired" adds
    /// pieces to good stock taken from damaged stock.
    /// </summary>
    public int QuantityChange { get; private set; }
    public decimal UnitCost { get; private set; }
    public string? Notes { get; private set; }

    internal void SetUnitCost(decimal unitCost) => UnitCost = Check.UnitCost(unitCost, "Unit cost");
}

/// <summary>The steps of a transfer, in order. Cancelled ends a transfer before its stock moved.</summary>
public enum TransferStage
{
    Draft = 0,
    Approved = 1,
    Dispatched = 2,
    Received = 3,
    Completed = 4,
    Cancelled = 5,
}

/// <summary>
/// Moves stock from one warehouse to another, in the same branch or to another branch:
/// Draft → Approved (number given, stock reserved) → Dispatched (stock leaves the source and is in transit) →
/// Received (what arrived enters the destination) → Completed (anything that never arrived is written off as
/// missing). The document stays a draft in the database until it is completed, then it is posted and locked.
/// </summary>
public sealed class StockTransfer : PostableDocument
{
    private readonly List<StockTransferLine> _lines = [];

    private StockTransfer()
    {
    }

    public StockTransfer(Guid branchId, Guid fromWarehouseId, Guid toBranchId, Guid toWarehouseId, DateOnly transferDate)
        : base(branchId)
    {
        FromWarehouseId = Check.Id(fromWarehouseId, "source warehouse");
        ToWarehouseId = Check.Id(toWarehouseId, "destination warehouse");
        ToBranchId = Check.Id(toBranchId, "destination branch");
        if (FromWarehouseId == ToWarehouseId)
        {
            throw new DomainException("Choose two different locations for a transfer.");
        }

        TransferDate = transferDate;
        Stage = TransferStage.Draft;
    }

    public Guid FromWarehouseId { get; private set; }
    public Guid ToWarehouseId { get; private set; }

    /// <summary>The branch of the destination warehouse (<see cref="PostableDocument.BranchId"/> is the sending branch).</summary>
    public Guid ToBranchId { get; private set; }
    public DateOnly TransferDate { get; private set; }
    public TransferStage Stage { get; private set; }
    public Guid? ApprovedByUserId { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }
    public Guid? DispatchedByUserId { get; private set; }
    public DateTime? DispatchedAtUtc { get; private set; }
    public Guid? ReceivedByUserId { get; private set; }
    public DateTime? ReceivedAtUtc { get; private set; }
    public IReadOnlyList<StockTransferLine> Lines => _lines;

    public bool IsBranchTransfer => BranchId != ToBranchId;

    public StockTransferLine AddLine(Guid productVariantId, int quantity)
    {
        EnsureStage(TransferStage.Draft, "changed");
        if (_lines.Any(l => l.ProductVariantId == productVariantId))
        {
            throw new DomainException("Each size and colour can appear only once in a transfer.");
        }

        var line = new StockTransferLine(Id, _lines.Count + 1, productVariantId, quantity);
        _lines.Add(line);
        return line;
    }

    /// <summary>A manager approves the transfer; it receives its number (printed on the delivery note).</summary>
    public void Approve(string number, Guid userId, DateTime nowUtc)
    {
        EnsureStage(TransferStage.Draft, "approved");
        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item to the transfer.");
        }

        AssignNumber(number);
        ApprovedByUserId = Check.Id(userId, "approver");
        ApprovedAtUtc = nowUtc;
        Stage = TransferStage.Approved;
    }

    /// <summary>The stock leaves the source; each line's cost is recorded first with <see cref="RecordDispatch"/>.</summary>
    public void Dispatch(Guid userId, DateTime nowUtc)
    {
        EnsureStage(TransferStage.Approved, "dispatched");
        if (_lines.Any(l => l.DispatchedAtCost is null))
        {
            throw new DomainException("Record the cost of every line before dispatching.");
        }

        DispatchedByUserId = Check.Id(userId, "user");
        DispatchedAtUtc = nowUtc;
        Stage = TransferStage.Dispatched;
    }

    /// <summary>Records the cost per piece and the exact value that left the source warehouse for one line.</summary>
    public void RecordDispatch(StockTransferLine line, decimal unitCost, decimal value)
    {
        ArgumentNullException.ThrowIfNull(line);
        EnsureStage(TransferStage.Approved, "dispatched");
        EnsureOwn(line);
        line.SetDispatched(unitCost, value);
    }

    /// <summary>Records the pieces received for one line (0 up to the pieces sent) and their value.</summary>
    public void RecordReceipt(StockTransferLine line, int receivedQuantity, decimal receivedValue)
    {
        ArgumentNullException.ThrowIfNull(line);
        EnsureStage(TransferStage.Dispatched, "received");
        EnsureOwn(line);
        line.SetReceived(receivedQuantity, receivedValue);
    }

    /// <summary>The destination confirms what arrived (every line must have its received quantity).</summary>
    public void Receive(Guid userId, DateTime nowUtc)
    {
        EnsureStage(TransferStage.Dispatched, "received");
        if (_lines.Any(l => l.ReceivedQuantity is null))
        {
            throw new DomainException("Enter the pairs received for every line.");
        }

        ReceivedByUserId = Check.Id(userId, "user");
        ReceivedAtUtc = nowUtc;
        Stage = TransferStage.Received;
    }

    /// <summary>Finishes the transfer: it is posted and can never change again.</summary>
    public void Complete(DateTime nowUtc, Guid? userId)
    {
        EnsureStage(TransferStage.Received, "completed");
        Post(nowUtc, userId);
        Stage = TransferStage.Completed;
    }

    /// <summary>Cancels a transfer whose stock has not left (draft or approved).</summary>
    public void CancelTransfer()
    {
        if (Stage is not (TransferStage.Draft or TransferStage.Approved))
        {
            throw new DomainException("The stock has already left, so the transfer cannot be cancelled. Receive it instead.");
        }

        Cancel();
        Stage = TransferStage.Cancelled;
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item to the transfer.");
        }

        if (Stage != TransferStage.Received)
        {
            throw new DomainException("A transfer is completed after it has been received.");
        }
    }

    private void EnsureOwn(StockTransferLine line)
    {
        if (!_lines.Contains(line))
        {
            throw new DomainException("The line does not belong to this transfer.");
        }
    }

    private void EnsureStage(TransferStage expected, string action)
    {
        EnsureDraft();
        if (Stage != expected)
        {
            throw new DomainException($"This transfer is {Describe(Stage).ToLowerInvariant()}, so it cannot be {action} now.");
        }
    }

    public static string Describe(TransferStage stage) => stage switch
    {
        TransferStage.Draft => "Draft",
        TransferStage.Approved => "Approved",
        TransferStage.Dispatched => "In transit",
        TransferStage.Received => "Received",
        TransferStage.Completed => "Completed",
        _ => "Cancelled",
    };
}

public sealed class StockTransferLine : DocumentLine
{
    private StockTransferLine()
    {
    }

    internal StockTransferLine(Guid stockTransferId, int lineNumber, Guid productVariantId, int quantity)
    {
        StockTransferId = stockTransferId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "product variant");
        Quantity = Check.PositiveQuantity(quantity, "Quantity");
    }

    public Guid StockTransferId { get; private set; }
    public Guid ProductVariantId { get; private set; }

    /// <summary>Pieces sent.</summary>
    public int Quantity { get; private set; }

    /// <summary>Average cost per piece in the source warehouse when the pieces left (null until dispatched).</summary>
    public decimal? DispatchedAtCost { get; private set; }

    /// <summary>Value of the pieces sent (exactly what left the source's stock value).</summary>
    public decimal DispatchedValue { get; private set; }

    /// <summary>Pieces that arrived (null until received).</summary>
    public int? ReceivedQuantity { get; private set; }

    /// <summary>Value of the pieces that arrived; the rest of <see cref="DispatchedValue"/> is written off if they never arrive.</summary>
    public decimal ReceivedValue { get; private set; }

    public int ShortQuantity => Quantity - (ReceivedQuantity ?? 0);

    public decimal ShortValue => DispatchedValue - ReceivedValue;

    internal void SetDispatched(decimal unitCost, decimal value)
    {
        DispatchedAtCost = Check.UnitCost(unitCost, "Unit cost");
        DispatchedValue = Check.Amount(value, "Value");
    }

    internal void SetReceived(int quantity, decimal value)
    {
        if (quantity < 0 || quantity > Quantity)
        {
            throw new DomainException($"Enter from 0 to {Quantity} pieces received.");
        }

        if (Check.Amount(value, "Value") > DispatchedValue)
        {
            throw new DomainException("More value received than sent.");
        }

        ReceivedQuantity = quantity;
        ReceivedValue = value;
    }
}

/// <summary>
/// A physical stock count of a warehouse. The sheet lists what the system expects; staff enter what they count,
/// send it for approval, and a manager posts the differences as count corrections. The difference is counted −
/// expected at the moment the item was put on the sheet, so sales made while counting are kept.
/// </summary>
public sealed class StockCount : PostableDocument
{
    public const int ScopeMaxLength = 200;
    private readonly List<StockCountLine> _lines = [];

    private StockCount()
    {
        Scope = string.Empty;
    }

    public StockCount(Guid branchId, Guid warehouseId, DateOnly countDate, string scope)
        : base(branchId)
    {
        WarehouseId = Check.Id(warehouseId, "warehouse");
        CountDate = countDate;
        Scope = Check.Required(scope, ScopeMaxLength, "Count scope");
    }

    public Guid WarehouseId { get; private set; }
    public DateOnly CountDate { get; private set; }

    /// <summary>What the sheet covers, in words (for example "All items" or "Category: Heels").</summary>
    public string Scope { get; private set; }
    public Guid? SubmittedByUserId { get; private set; }
    public DateTime? SubmittedAtUtc { get; private set; }
    public Guid? ApprovedByUserId { get; private set; }
    public IReadOnlyList<StockCountLine> Lines => _lines;

    public bool IsSubmitted => IsDraft && SubmittedAtUtc is not null;

    public StockCountLine AddItem(Guid productVariantId, int expectedQuantity)
    {
        EnsureCounting();
        if (_lines.Any(l => l.ProductVariantId == productVariantId))
        {
            throw new DomainException("This item is already on the count sheet.");
        }

        var line = new StockCountLine(Id, _lines.Count + 1, productVariantId, expectedQuantity);
        _lines.Add(line);
        return line;
    }

    /// <summary>Records the pieces counted (null clears the count).</summary>
    public void RecordCount(Guid productVariantId, int? countedQuantity)
    {
        EnsureCounting();
        var line = _lines.FirstOrDefault(l => l.ProductVariantId == productVariantId) ?? throw new DomainException("This item is not on the count sheet.");
        line.Record(countedQuantity);
    }

    /// <summary>Counting is finished: the sheet waits for a manager's approval.</summary>
    public void Submit(Guid userId, DateTime nowUtc)
    {
        EnsureCounting();
        ValidateForPosting();
        SubmittedByUserId = Check.Id(userId, "user");
        SubmittedAtUtc = nowUtc;
    }

    /// <summary>The manager sends the sheet back for recounting.</summary>
    public void Reopen()
    {
        EnsureDraft();
        if (SubmittedAtUtc is null)
        {
            throw new DomainException("The count has not been sent for approval.");
        }

        SubmittedAtUtc = null;
        SubmittedByUserId = null;
    }

    /// <summary>Records the cost used for a line's correction when the count is posted.</summary>
    public void SetLineResult(StockCountLine line, decimal unitCost, decimal valueChange)
    {
        ArgumentNullException.ThrowIfNull(line);
        EnsureDraft();
        if (!_lines.Contains(line))
        {
            throw new DomainException("The line does not belong to this count.");
        }

        line.SetResult(unitCost, valueChange);
    }

    public void RecordApproval(Guid approvedByUserId)
    {
        EnsureDraft();
        ApprovedByUserId = Check.Id(approvedByUserId, "approver");
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("The count sheet has no items.");
        }

        var uncounted = _lines.Count(l => l.CountedQuantity is null);
        if (uncounted > 0)
        {
            throw new DomainException(uncounted == 1 ? "1 item has not been counted yet." : $"{uncounted} items have not been counted yet.");
        }
    }

    private void EnsureCounting()
    {
        EnsureDraft();
        if (SubmittedAtUtc is not null)
        {
            throw new DomainException("The count was sent for approval. Ask a manager to send it back to change it.");
        }
    }
}

public sealed class StockCountLine : DocumentLine
{
    private StockCountLine()
    {
    }

    internal StockCountLine(Guid stockCountId, int lineNumber, Guid productVariantId, int expectedQuantity)
    {
        StockCountId = stockCountId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "product variant");
        ExpectedQuantity = expectedQuantity;
    }

    public Guid StockCountId { get; private set; }
    public Guid ProductVariantId { get; private set; }

    /// <summary>Good stock according to the system when the item was put on the sheet.</summary>
    public int ExpectedQuantity { get; private set; }

    /// <summary>Pieces actually counted; null until counted.</summary>
    public int? CountedQuantity { get; private set; }

    /// <summary>Cost per piece used for the correction (set when posted).</summary>
    public decimal UnitCost { get; private set; }

    /// <summary>Change of stock value posted for the difference (set when posted).</summary>
    public decimal ValueChange { get; private set; }

    public int? Difference => CountedQuantity - ExpectedQuantity;

    internal void Record(int? countedQuantity) =>
        CountedQuantity = countedQuantity < 0 ? throw new DomainException("A counted quantity cannot be negative.") : countedQuantity;

    internal void SetResult(decimal unitCost, decimal valueChange)
    {
        UnitCost = Check.UnitCost(unitCost, "Unit cost");
        ValueChange = Check.SignedAmount(valueChange, "Value");
    }
}

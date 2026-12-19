namespace Apex.SolePOS.Domain.Common;

/// <summary>Lifecycle of a business document. Posted and cancelled documents can never change again.</summary>
public enum DocumentStatus
{
    /// <summary>Being prepared; lines may be added, changed or removed. Has no number yet.</summary>
    Draft = 0,

    /// <summary>Final: stock and money have moved. Immutable (database triggers); corrected only by a new document.</summary>
    Posted = 1,

    /// <summary>A draft that was abandoned. Immutable, never had any effect.</summary>
    Cancelled = 2,
}

/// <summary>Kinds of numbered documents (also the key of <c>DocumentSequence</c>).</summary>
public enum DocumentType
{
    Sale = 1,
    SaleReturn = 2,
    Exchange = 3,
    StockAdjustment = 10,
    StockTransfer = 11,
    StockCount = 12,
    PurchaseOrder = 20,
    GoodsReceipt = 21,
    PurchaseInvoice = 22,
    PurchaseReturn = 23,
    SupplierPayment = 24,
    CustomerPayment = 30,
    GiftCard = 31,
    CustomerAccount = 32,
    Loyalty = 33,
    Expense = 40,
    JournalEntry = 41,
    JournalVoucher = 42,
    PaymentVoucher = 43,
    ReceiptVoucher = 44,
    ContraVoucher = 45,
    YearClosing = 46,
    CashierShift = 50,
    OpeningBalance = 60,
}

/// <summary>
/// A numbered business document (sale, return, goods receipt, journal entry…). It is created as a draft, then posted
/// once. The number is assigned when posting, from the branch's <c>DocumentSequence</c>, so numbers have no gaps.
/// Lines are saved while the document is still a draft: the database refuses lines added to a posted document, so a
/// service saves the draft with its lines and then posts it, inside one transaction.
/// </summary>
public abstract class PostableDocument : AuditableEntity
{
    public const int NumberMaxLength = 30;
    public const int NotesMaxLength = 500;

    protected PostableDocument()
    {
    }

    protected PostableDocument(Guid branchId)
    {
        BranchId = Check.Id(branchId, "branch");
        Status = DocumentStatus.Draft;
    }

    public Guid BranchId { get; private set; }

    /// <summary>The printed reference (for example DH-000125). Null while the document is a draft.</summary>
    public string? Number { get; private set; }
    public DocumentStatus Status { get; private set; }
    public DateTime? PostedAtUtc { get; private set; }
    public Guid? PostedByUserId { get; private set; }
    public string? Notes { get; protected set; }

    public bool IsDraft => Status == DocumentStatus.Draft;

    public void EnsureDraft()
    {
        if (Status != DocumentStatus.Draft)
        {
            throw new DomainException($"This {GetType().Name} is {Status.ToString().ToLowerInvariant()} and can no longer be changed.");
        }
    }

    /// <summary>Finalises the document with its number. Validation of the content happens in <see cref="ValidateForPosting"/>.</summary>
    public void Post(string number, DateTime nowUtc, Guid? userId)
    {
        EnsureDraft();
        if (Number is not null && Number != number)
        {
            throw new DomainException($"This document already has the number {Number}.");
        }

        ValidateForPosting();
        Number = Check.Required(number, NumberMaxLength, "Document number");
        Status = DocumentStatus.Posted;
        PostedAtUtc = nowUtc;
        PostedByUserId = userId;
    }

    /// <summary>Posts a document that received its number earlier (see <see cref="AssignNumber"/>).</summary>
    public void Post(DateTime nowUtc, Guid? userId) =>
        Post(Number ?? throw new DomainException("The document has no number yet."), nowUtc, userId);

    /// <summary>
    /// Gives a draft its number before it is posted, for documents handled in several steps that are printed before
    /// they are final (a transfer's delivery note). The number is taken inside the transaction of that step.
    /// </summary>
    protected void AssignNumber(string number)
    {
        EnsureDraft();
        if (Number is not null)
        {
            throw new DomainException($"This document already has the number {Number}.");
        }

        Number = Check.Required(number, NumberMaxLength, "Document number");
    }

    public void Cancel()
    {
        EnsureDraft();
        Status = DocumentStatus.Cancelled;
    }

    public void SetNotes(string? notes)
    {
        EnsureDraft();
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
    }

    /// <summary>Checks the document is complete (has lines, totals add up…) before it is posted.</summary>
    protected abstract void ValidateForPosting();
}

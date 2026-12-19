using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Purchasing;

/// <summary>Amount checks shared by the purchasing documents.</summary>
public static class PurchaseAmounts
{
    /// <summary>A rupee amount (not negative, 2 decimals) below the limit that catches an extra zero.</summary>
    public static decimal Check(decimal amount, string field) =>
        amount > Supplier.MaxAmount
            ? throw new DomainException($"{field} is too large. Check the amount.")
            : Common.Check.Amount(amount, field);
}

/// <summary>What a row of a supplier's account records.</summary>
public enum SupplierEntryKind
{
    /// <summary>What was owed to (or paid in advance to) the supplier when the shop started using the system.</summary>
    OpeningBalance = 0,

    /// <summary>A supplier bill: the shop owes more.</summary>
    Purchase = 1,

    /// <summary>Money paid to the supplier (also an advance, before any bill).</summary>
    Payment = 2,

    /// <summary>Goods sent back: the supplier's credit note.</summary>
    Return = 3,

    /// <summary>A payment entered by mistake, taken back: the amount is owed again.</summary>
    PaymentReversal = 4,
}

/// <summary>
/// One row of a supplier's account (append-only). <see cref="Credit"/> adds to what the shop owes, <see cref="Debit"/>
/// reduces it; a balance below zero is an advance paid to the supplier. Every row is written in the transaction of the
/// document that caused it, with the same amount as that document's journal entry on the Suppliers account, so the
/// suppliers' balances always add up to the account. One row per document (unique).
/// </summary>
public sealed class SupplierLedgerEntry : Entity, IAppendOnly
{
    public const int DescriptionMaxLength = 200;

    private SupplierLedgerEntry()
    {
        Description = string.Empty;
    }

    public SupplierLedgerEntry(Guid branchId, Guid supplierId, SupplierEntryKind kind, DateOnly entryDate, DocumentType documentType, Guid documentId,
        string? documentNumber, string description, decimal debit, decimal credit, DateOnly? dueDate, DateTime createdAtUtc, Guid? userId)
        : this()
    {
        BranchId = Common.Check.Id(branchId, "branch");
        SupplierId = Common.Check.Id(supplierId, "supplier");
        Kind = Common.Check.Defined(kind, "entry kind");
        EntryDate = entryDate;
        DocumentType = Common.Check.Defined(documentType, "document type");
        DocumentId = Common.Check.Id(documentId, "document");
        DocumentNumber = Common.Check.Optional(documentNumber, PostableDocument.NumberMaxLength, "Document number");
        Description = Common.Check.Required(description.Length > DescriptionMaxLength ? description[..(DescriptionMaxLength - 1)] + "…" : description,
            DescriptionMaxLength, "Description");
        Debit = PurchaseAmounts.Check(debit, "Debit");
        Credit = PurchaseAmounts.Check(credit, "Credit");
        if ((Debit > 0) == (Credit > 0))
        {
            throw new DomainException("A supplier account entry is either a debit or a credit.");
        }

        DueDate = dueDate is { } due && due < entryDate ? throw new DomainException("The due date cannot be before the entry date.") : dueDate;
        CreatedAtUtc = createdAtUtc;
        UserId = userId;
    }

    public Guid BranchId { get; private set; }
    public Guid SupplierId { get; private set; }
    public SupplierEntryKind Kind { get; private set; }

    /// <summary>The business date of the document (Pakistan time).</summary>
    public DateOnly EntryDate { get; private set; }
    public DocumentType DocumentType { get; private set; }
    public Guid DocumentId { get; private set; }
    public string? DocumentNumber { get; private set; }
    public string Description { get; private set; }

    /// <summary>Reduces what is owed (payments, returns, advances).</summary>
    public decimal Debit { get; private set; }

    /// <summary>Adds to what is owed (bills, opening balance owed).</summary>
    public decimal Credit { get; private set; }

    /// <summary>When a bill must be paid (bills only).</summary>
    public DateOnly? DueDate { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid? UserId { get; private set; }

    /// <summary>The payment row this row takes back (entered by mistake).</summary>
    public Guid? ReversesEntryId { get; private set; }

    /// <summary>Takes a payment entered by mistake back: the amount is owed again. Each payment at most once.</summary>
    public static SupplierLedgerEntry PaymentReversal(SupplierLedgerEntry payment, Guid documentId, string? journalNumber, DateOnly date, string reason,
        DateTime createdAtUtc, Guid? userId)
    {
        ArgumentNullException.ThrowIfNull(payment);
        return payment.Kind != SupplierEntryKind.Payment
            ? throw new DomainException("Only a payment can be taken back.")
            : new SupplierLedgerEntry(payment.BranchId, payment.SupplierId, SupplierEntryKind.PaymentReversal, date, payment.DocumentType, documentId, journalNumber,
                $"{payment.DocumentNumber} taken back: {reason}", debit: 0, credit: payment.Debit, dueDate: null, createdAtUtc, userId)
            {
                ReversesEntryId = payment.Id,
            };
    }

    /// <summary>The change of what is owed: + for bills, − for payments and returns.</summary>
    public decimal Change => Credit - Debit;
}

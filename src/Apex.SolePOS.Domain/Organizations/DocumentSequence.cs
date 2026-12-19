using System.Globalization;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Organizations;

/// <summary>
/// The next number for one kind of document in one branch (for example the branch's invoice numbers DH-000001,
/// DH-000002…). Numbers are taken inside the posting transaction, so a failed posting does not leave a gap; the
/// row's <c>Version</c> makes two simultaneous postings conflict instead of receiving the same number.
/// </summary>
public sealed class DocumentSequence : AuditableEntity
{
    public const int PrefixMaxLength = 10;
    public const int DefaultPadding = 6;

    private DocumentSequence()
    {
        Prefix = string.Empty;
    }

    /// <param name="period">0 for numbers that never restart, or a year (e.g. 2026) for numbers that restart yearly.</param>
    public DocumentSequence(Guid branchId, DocumentType documentType, string prefix, int period = 0, int padding = DefaultPadding)
        : this()
    {
        BranchId = Check.Id(branchId, "branch");
        DocumentType = Check.Defined(documentType, "document type");
        SetPrefix(prefix);
        Period = period is 0 or (>= 2000 and <= 2999) ? period : throw new DomainException("The numbering period must be 0 or a year.");
        Padding = padding is >= 1 and <= 10 ? padding : throw new DomainException("Use 1 to 10 digits for document numbers.");
        NextNumber = 1;
    }

    public Guid BranchId { get; private set; }
    public DocumentType DocumentType { get; private set; }
    public int Period { get; private set; }
    public string Prefix { get; private set; }
    public long NextNumber { get; private set; }
    public int Padding { get; private set; }

    /// <summary>Default prefixes for documents other than sales (sales use the branch's invoice prefix).</summary>
    public static string DefaultPrefix(DocumentType type) => type switch
    {
        DocumentType.SaleReturn => "SR-",
        DocumentType.Exchange => "EX-",
        DocumentType.StockAdjustment => "ADJ-",
        DocumentType.StockTransfer => "TRF-",
        DocumentType.StockCount => "CNT-",
        DocumentType.PurchaseOrder => "PO-",
        DocumentType.GoodsReceipt => "GRN-",
        DocumentType.PurchaseInvoice => "PI-",
        DocumentType.PurchaseReturn => "PR-",
        DocumentType.SupplierPayment => "SP-",
        DocumentType.CustomerPayment => "CP-",
        DocumentType.Expense => "EXP-",
        DocumentType.JournalEntry => "JV-",
        DocumentType.JournalVoucher => "GV-",
        DocumentType.PaymentVoucher => "PV-",
        DocumentType.ReceiptVoucher => "RV-",
        DocumentType.ContraVoucher => "CV-",
        DocumentType.CashierShift => "SH-",
        _ => "DOC-",
    };

    public void SetPrefix(string prefix)
    {
        var value = prefix?.Trim() ?? string.Empty;
        Prefix = value.Length > PrefixMaxLength ? throw new DomainException($"A prefix must be at most {PrefixMaxLength} characters.") : value.ToUpperInvariant();
    }

    /// <summary>Takes the next number, e.g. "DH-000125".</summary>
    public string Allocate()
    {
        var number = NextNumber;
        NextNumber = checked(NextNumber + 1);
        return Prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(Padding, '0');
    }
}

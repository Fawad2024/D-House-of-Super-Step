using Apex.SolePOS.Domain.Purchasing;

namespace Apex.SolePOS.Application.Purchasing;

// ---------------------------------------------------------------- Suppliers

public sealed record SupplierInput(
    string Name,
    string? CompanyName = null,
    string? ContactPerson = null,
    string? Phone = null,
    string? WhatsApp = null,
    string? Email = null,
    string? Address = null,
    string? TaxNumber = null,
    string? SalesTaxNumber = null,
    int PaymentTermsDays = 0,
    decimal? CreditLimit = null,
    string? Notes = null,
    bool IsActive = true);

/// <summary>A supplier in the list. Money (balance, overdue) is null for people who may not see supplier figures.</summary>
public sealed record SupplierListItem(Guid Id, string Code, string Name, string? CompanyName, string? Phone, bool IsActive, int PaymentTermsDays,
    decimal? CreditLimit, decimal? Balance, decimal? Overdue)
{
    /// <summary>Owed to the supplier (positive) or paid in advance (negative).</summary>
    public bool HasAdvance => Balance < 0;
    public bool IsOverLimit => CreditLimit is { } limit && Balance > limit;
}

/// <summary>Totals of a supplier's account (all time).</summary>
public sealed record SupplierTotals(decimal OpeningBalance, decimal Purchases, decimal Payments, decimal Returns, decimal Balance, decimal Overdue)
{
    public decimal Payable => Math.Max(Balance, 0);
    public decimal Advance => Math.Max(-Balance, 0);
}

public sealed record SupplierDetails(Guid Id, string Code, string Name, string? CompanyName, string? ContactPerson, string? Phone, string? WhatsApp, string? Email,
    string? Address, string? TaxNumber, string? SalesTaxNumber, int PaymentTermsDays, decimal? CreditLimit, string? Notes, bool IsActive,
    bool HasOpeningBalance, SupplierTotals? Totals)
{
    public SupplierInput ToInput() => new(Name, CompanyName, ContactPerson, Phone, WhatsApp, Email, Address, TaxNumber, SalesTaxNumber, PaymentTermsDays,
        CreditLimit, Notes, IsActive);
}

/// <summary>A row of a supplier statement, with the running balance (+ owed, − advance).</summary>
public sealed record SupplierStatementLine(Guid DocumentId, DateOnly Date, SupplierEntryKind Kind, string? Number, string Description, decimal Debit,
    decimal Credit, decimal Balance, DateOnly? DueDate)
{
    public string KindText => SupplierLedgerText.Describe(Kind);
}

public sealed record SupplierStatement(SupplierDetails Supplier, DateOnly? From, DateOnly To, decimal BroughtForward, IReadOnlyList<SupplierStatementLine> Lines,
    decimal ClosingBalance);

/// <summary>A bill not yet fully paid, with what is still open after payments and returns (oldest paid first).</summary>
public sealed record OpenBill(Guid DocumentId, string? Number, string? SupplierInvoiceNumber, DateOnly Date, DateOnly? DueDate, decimal Amount, decimal Open,
    int DaysOverdue)
{
    public bool IsOverdue => DaysOverdue > 0;
}

/// <summary>What a supplier is owed, by how late it is (days after the due date).</summary>
public sealed record SupplierAgeingRow(Guid SupplierId, string Code, string Name, decimal NotDue, decimal Days1To30, decimal Days31To60, decimal Days61To90,
    decimal Over90, decimal Advance)
{
    public decimal Payable => NotDue + Days1To30 + Days31To60 + Days61To90 + Over90;
    public decimal Balance => Payable - Advance;
    public decimal Overdue => Days1To30 + Days31To60 + Days61To90 + Over90;
}

public static class SupplierLedgerText
{
    public static string Describe(SupplierEntryKind kind) => kind switch
    {
        SupplierEntryKind.OpeningBalance => "Opening balance",
        SupplierEntryKind.Purchase => "Purchase",
        SupplierEntryKind.Payment => "Payment",
        SupplierEntryKind.PaymentReversal => "Payment taken back",
        SupplierEntryKind.Return => "Return (credit note)",
        _ => kind.ToString(),
    };
}

// ---------------------------------------------------------------- Payments

public sealed record PaymentMethodOption(Guid Id, string Name, bool RequiresReference);

/// <summary>
/// Money paid to a supplier: against one bill, or on account (an advance when nothing is owed). The key is created
/// once per payment form, so sending the same payment twice records it once.
/// </summary>
public sealed record SupplierPaymentRequest(Guid SupplierId, decimal Amount, DateOnly PaymentDate, Guid PaymentMethodId, string? Reference, Guid IdempotencyKey,
    Guid? PurchaseInvoiceId = null, string? Notes = null);

public sealed record SupplierPaymentResult(Guid Id, string Number, decimal Amount, decimal BalanceAfter, string? JournalNumber, bool AlreadyRecorded);

public sealed record SupplierPaymentItem(Guid Id, string? Number, DateOnly Date, Guid SupplierId, string Supplier, decimal Amount, string Method, string? Reference,
    string? BillNumber, string? Notes, string? EnteredBy, bool IsTakenBack = false);

/// <summary>Everything a payment voucher prints.</summary>
public sealed record PaymentVoucher(SupplierPaymentItem Payment, string SupplierCode, string? SupplierPhone, string? SupplierAddress, decimal BalanceBefore,
    decimal BalanceAfter, DateTime PostedAtUtc)
{
    /// <summary>The shop's details of the day of the payment.</summary>
    public Domain.Settings.BusinessDetails? Business { get; init; }
}

// ---------------------------------------------------------------- Purchases

/// <summary>One size and colour bought: pieces, the supplier's price each and, optionally, a new retail price.</summary>
public sealed record PurchaseLineInput(Guid VariantId, int Quantity, decimal UnitCost, decimal? RetailPrice = null);

/// <summary>
/// The default workflow: the goods arrived with the supplier's bill. Posting receives the stock (at landed cost),
/// records the bill and, when something was paid, the payment, all in one transaction.
/// </summary>
public sealed record DirectPurchaseRequest(
    Guid SupplierId,
    Guid WarehouseId,
    DateOnly PurchaseDate,
    string? SupplierInvoiceNumber,
    IReadOnlyList<PurchaseLineInput> Lines,
    decimal Discount,
    decimal Freight,
    decimal Tax,
    decimal AmountPaid,
    Guid? PaymentMethodId,
    string? PaymentReference,
    Guid IdempotencyKey,
    DateOnly? DueDate = null,
    string? Notes = null);

public sealed record PurchaseTotals(decimal Subtotal, decimal Discount, decimal Freight, decimal Tax)
{
    public decimal Total => Subtotal - Discount + Freight + Tax;

    public static PurchaseTotals Of(IEnumerable<(int Quantity, decimal UnitCost)> lines, decimal discount, decimal freight, decimal tax) =>
        new(lines.Sum(l => Domain.Common.Money.Round(l.Quantity * l.UnitCost)), discount, freight, tax);
}

public sealed record PurchaseResult(Guid InvoiceId, string InvoiceNumber, string? ReceiptNumber, string? PaymentNumber, int Pieces, decimal Total, decimal Paid,
    decimal Outstanding, decimal SupplierBalance, string? Warning);

public enum PurchaseListFilter
{
    All = 0,
    Unpaid = 1,
    Overdue = 2,
}

public sealed record PurchaseListItem(Guid Id, string? Number, DateOnly Date, Guid SupplierId, string Supplier, string SupplierInvoiceNumber, int Pieces,
    decimal? Total, decimal? Paid, DateOnly? DueDate, string? Receipts)
{
    public decimal? Outstanding => Total - Paid;
}

public sealed record PurchaseLineItem(string ArticleNumber, string ProductName, string Item, string Sku, int Quantity, decimal? UnitCost, decimal? LineTotal,
    decimal? LandedUnitCost);

/// <summary>A posted supplier bill with its lines, charges, receipts and payments (what the purchase invoice prints).</summary>
public sealed record PurchaseDetails(PurchaseListItem Summary, string SupplierCode, string? SupplierPhone, string? SupplierAddress, string? SupplierTaxNumber,
    string? Warehouse, IReadOnlyList<PurchaseLineItem> Lines, decimal? Subtotal, decimal? Discount, decimal? Freight, decimal? Tax,
    IReadOnlyList<SupplierPaymentItem> Payments, decimal? Returned, string? Notes, string? EnteredBy, DateTime PostedAtUtc);

// ---------------------------------------------------------------- Purchase orders

public sealed record OrderLineInput(Guid VariantId, int Quantity, decimal UnitCost);

public sealed record PurchaseOrderRequest(Guid SupplierId, DateOnly OrderDate, DateOnly? ExpectedDate, IReadOnlyList<OrderLineInput> Lines, string? Notes = null);

public enum OrderStage
{
    Draft = 0,
    Approved = 1,
    PartlyReceived = 2,
    Received = 3,
    Closed = 4,
    Cancelled = 5,
}

public sealed record PurchaseOrderListItem(Guid Id, string? Number, DateOnly OrderDate, DateOnly? ExpectedDate, Guid SupplierId, string Supplier, int Ordered,
    int Received, decimal? Total, OrderStage Stage, string? Notes)
{
    public int Outstanding => Stage is OrderStage.Closed or OrderStage.Cancelled ? 0 : Math.Max(Ordered - Received, 0);

    public string StageText => Stage switch
    {
        OrderStage.Draft => "Draft",
        OrderStage.Approved => "Approved, waiting for goods",
        OrderStage.PartlyReceived => "Partly received",
        OrderStage.Received => "Received",
        OrderStage.Closed => "Closed",
        OrderStage.Cancelled => "Cancelled",
        _ => Stage.ToString(),
    };

    public bool CanReceive => Stage is OrderStage.Approved or OrderStage.PartlyReceived;
}

public sealed record OrderLineItem(Guid LineId, Guid VariantId, string ArticleNumber, string ProductName, string Item, int Ordered, int Received, decimal? UnitCost)
{
    public int Remaining => Math.Max(Ordered - Received, 0);
}

/// <summary>A goods receipt of an order, and whether a supplier bill already covers it.</summary>
public sealed record ReceiptItem(Guid Id, string? Number, DateOnly Date, string Warehouse, int Pieces, decimal? Value, decimal? Discount, decimal? Freight,
    decimal? Tax, string? BillNumber, string? DeliveryNote)
{
    public bool IsBilled => BillNumber is not null;
}

public sealed record PurchaseOrderDetails(PurchaseOrderListItem Summary, IReadOnlyList<OrderLineItem> Lines, IReadOnlyList<ReceiptItem> Receipts,
    string? ClosedReason);

public sealed record ReceiveLineInput(Guid OrderLineId, int Quantity);

/// <summary>Goods of an approved order arriving (all or part). Prices come from the order.</summary>
public sealed record GoodsReceiptRequest(Guid PurchaseOrderId, Guid WarehouseId, DateOnly ReceivedDate, IReadOnlyList<ReceiveLineInput> Lines,
    decimal Discount = 0, decimal Freight = 0, decimal Tax = 0, string? DeliveryNote = null);

public sealed record GoodsReceiptResult(Guid Id, string Number, int Pieces, decimal Value, string? JournalNumber, bool OrderComplete);

/// <summary>
/// The supplier's bill for goods already received (one or more receipts of the same supplier). It adds what is owed;
/// the stock came in with the receipts.
/// </summary>
public sealed record SupplierBillRequest(Guid SupplierId, string SupplierInvoiceNumber, DateOnly InvoiceDate, DateOnly? DueDate, IReadOnlyList<Guid> ReceiptIds,
    decimal Discount, decimal Freight, decimal Tax, decimal AmountPaid, Guid? PaymentMethodId, string? PaymentReference, Guid IdempotencyKey, string? Notes = null);

// ---------------------------------------------------------------- Returns

/// <summary>Pieces to send back; without a price the supplier credits the last price paid to them (or the article's purchase cost).</summary>
public sealed record ReturnLineInput(Guid VariantId, int Quantity, decimal? UnitCost = null);

/// <summary>Pieces sent back to the supplier; the supplier's credit (quantity × price) reduces what is owed.</summary>
public sealed record PurchaseReturnRequest(Guid SupplierId, Guid WarehouseId, DateOnly ReturnDate, IReadOnlyList<ReturnLineInput> Lines, string Reason,
    Guid? PurchaseInvoiceId = null);

public sealed record PurchaseReturnResult(Guid Id, string Number, int Pieces, decimal Credit, decimal StockValue, decimal SupplierBalance, string? JournalNumber);

public sealed record PurchaseReturnItem(Guid Id, string? Number, DateOnly Date, Guid SupplierId, string Supplier, string Warehouse, int Pieces, decimal? Credit,
    string? Reason, string? BillNumber);

/// <summary>The prices of one size and colour, to fill in a purchase line (cost only for people who may see it).</summary>
public sealed record VariantPrices(Guid VariantId, decimal? CostPrice, decimal SalePrice);

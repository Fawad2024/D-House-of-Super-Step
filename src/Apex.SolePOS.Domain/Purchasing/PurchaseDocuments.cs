using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Purchasing;

/// <summary>An order sent to a supplier. It moves no stock or money; goods receipts do.</summary>
public sealed class PurchaseOrder : PostableDocument
{
    private readonly List<PurchaseOrderLine> _lines = [];

    private PurchaseOrder()
    {
    }

    public PurchaseOrder(Guid branchId, Guid supplierId, DateOnly orderDate, DateOnly? expectedDate, string? notes = null)
        : base(branchId)
    {
        SupplierId = Check.Id(supplierId, "supplier");
        OrderDate = orderDate;
        ExpectedDate = Check.EndNotBeforeStart(orderDate, expectedDate, "The expected delivery");
        SetNotes(notes);
    }

    public Guid SupplierId { get; private set; }
    public DateOnly OrderDate { get; private set; }
    public DateOnly? ExpectedDate { get; private set; }
    public decimal TotalAmount { get; private set; }
    public IReadOnlyList<PurchaseOrderLine> Lines => _lines;

    public PurchaseOrderLine AddLine(Guid productVariantId, int quantity, decimal unitCost)
    {
        EnsureDraft();
        var line = new PurchaseOrderLine(Id, _lines.Count + 1, productVariantId, quantity, unitCost);
        _lines.Add(line);
        TotalAmount = _lines.Sum(l => l.LineTotal);
        return line;
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item to the order.");
        }
    }
}

public sealed class PurchaseOrderLine : DocumentLine
{
    private PurchaseOrderLine()
    {
    }

    internal PurchaseOrderLine(Guid purchaseOrderId, int lineNumber, Guid productVariantId, int quantity, decimal unitCost)
    {
        PurchaseOrderId = purchaseOrderId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "product variant");
        QuantityOrdered = Check.PositiveQuantity(quantity, "Quantity");
        UnitCost = Check.UnitCost(unitCost, "Unit cost");
        LineTotal = Money.Round(QuantityOrdered * UnitCost);
    }

    public Guid PurchaseOrderId { get; private set; }
    public Guid ProductVariantId { get; private set; }
    public int QuantityOrdered { get; private set; }
    public decimal UnitCost { get; private set; }
    public decimal LineTotal { get; private set; }
}

/// <summary>
/// Goods received from a supplier into a warehouse. Posting adds the stock at its landed cost: the purchase price
/// less the discount plus freight and tax, spread over the lines by their value. This is the only purchasing document
/// that moves stock, so a receipt and the supplier's bill can never add the same pieces twice.
/// </summary>
public sealed class GoodsReceipt : PostableDocument
{
    private readonly List<GoodsReceiptLine> _lines = [];

    private GoodsReceipt()
    {
    }

    public GoodsReceipt(Guid branchId, Guid warehouseId, Guid supplierId, Guid? purchaseOrderId, DateOnly receivedDate, string? supplierDeliveryNote)
        : base(branchId)
    {
        WarehouseId = Check.Id(warehouseId, "warehouse");
        SupplierId = Check.Id(supplierId, "supplier");
        PurchaseOrderId = Check.OptionalId(purchaseOrderId);
        ReceivedDate = receivedDate;
        SupplierDeliveryNote = Check.Optional(supplierDeliveryNote, NumberMaxLength * 2, "Delivery note");
    }

    public Guid WarehouseId { get; private set; }
    public Guid SupplierId { get; private set; }
    public Guid? PurchaseOrderId { get; private set; }
    public DateOnly ReceivedDate { get; private set; }
    public string? SupplierDeliveryNote { get; private set; }

    /// <summary>Quantities × purchase prices, before discount, freight and tax.</summary>
    public decimal TotalCost { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public decimal FreightAmount { get; private set; }
    public decimal TaxAmount { get; private set; }

    /// <summary>What the stock is worth: <see cref="TotalCost"/> − discount + freight + tax (the sum of the lines' landed cost).</summary>
    public decimal LandedTotal { get; private set; }
    public IReadOnlyList<GoodsReceiptLine> Lines => _lines;

    public GoodsReceiptLine AddLine(Guid productVariantId, int quantity, decimal unitCost, Guid? purchaseOrderLineId = null)
    {
        EnsureDraft();
        var line = new GoodsReceiptLine(Id, _lines.Count + 1, productVariantId, quantity, unitCost, purchaseOrderLineId);
        _lines.Add(line);
        Recalculate();
        return line;
    }

    public void SetCharges(decimal discount, decimal freight, decimal tax)
    {
        EnsureDraft();
        DiscountAmount = PurchaseAmounts.Check(discount, "Discount");
        FreightAmount = PurchaseAmounts.Check(freight, "Freight");
        TaxAmount = PurchaseAmounts.Check(tax, "Tax");
        Recalculate();
    }

    private void Recalculate()
    {
        TotalCost = _lines.Sum(l => l.LineTotal);
        if (_lines.Count == 0)
        {
            LandedTotal = 0;
            return;
        }

        if (DiscountAmount > TotalCost)
        {
            throw new DomainException("The discount cannot be more than the value of the goods.");
        }

        // Spread by value (by pieces when every price is zero), so the parts add up exactly to the totals.
        var weights = TotalCost > 0 ? _lines.Select(l => l.LineTotal).ToList() : _lines.Select(l => (decimal)l.QuantityReceived).ToList();
        var discounts = Money.Allocate(DiscountAmount, weights);
        var additions = Money.Allocate(FreightAmount + TaxAmount, weights);
        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i].SetLandedCost(_lines[i].LineTotal - discounts[i] + additions[i]);
        }

        LandedTotal = _lines.Sum(l => l.LandedCost);
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item to the goods receipt.");
        }
    }
}

public sealed class GoodsReceiptLine : DocumentLine
{
    private GoodsReceiptLine()
    {
    }

    internal GoodsReceiptLine(Guid goodsReceiptId, int lineNumber, Guid productVariantId, int quantity, decimal unitCost, Guid? purchaseOrderLineId)
    {
        GoodsReceiptId = goodsReceiptId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "product variant");
        QuantityReceived = Check.PositiveQuantity(quantity, "Quantity");
        UnitCost = Check.UnitCost(unitCost, "Unit cost");
        LineTotal = Money.Round(QuantityReceived * UnitCost);
        LandedCost = LineTotal;
        PurchaseOrderLineId = Check.OptionalId(purchaseOrderLineId);
    }

    public Guid GoodsReceiptId { get; private set; }
    public Guid? PurchaseOrderLineId { get; private set; }
    public Guid ProductVariantId { get; private set; }
    public int QuantityReceived { get; private set; }

    /// <summary>The supplier's price per piece.</summary>
    public decimal UnitCost { get; private set; }
    public decimal LineTotal { get; private set; }

    /// <summary>The value the pieces add to stock: the line's share of discount, freight and tax included.</summary>
    public decimal LandedCost { get; private set; }

    /// <summary>Landed cost per piece (4 decimals; the stock gets <see cref="LandedCost"/> exactly).</summary>
    public decimal LandedUnitCost => Money.RoundUnitCost(LandedCost / QuantityReceived);

    internal void SetLandedCost(decimal value) =>
        LandedCost = value < 0 ? throw new DomainException("The discount is more than the value of a line.") : Money.Round(value);
}

/// <summary>
/// The supplier's bill: what the shop owes. It never moves stock: the goods come in with the goods receipts linked to
/// it (<see cref="PurchaseInvoiceReceipt"/>; a direct purchase posts both together). Its own invoice number is stored
/// as printed and in a normalized form; the pair (supplier, normalized number) is unique, so the same bill cannot be
/// entered twice.
/// </summary>
public sealed class PurchaseInvoice : PostableDocument
{
    private readonly List<PurchaseInvoiceLine> _lines = [];

    private PurchaseInvoice()
    {
        SupplierInvoiceNumber = string.Empty;
        NormalizedSupplierInvoiceNumber = string.Empty;
    }

    public PurchaseInvoice(Guid branchId, Guid supplierId, string supplierInvoiceNumber, DateOnly invoiceDate, DateOnly? dueDate)
        : base(branchId)
    {
        SupplierId = Check.Id(supplierId, "supplier");
        SupplierInvoiceNumber = Check.Required(supplierInvoiceNumber, NumberMaxLength * 2, "Supplier invoice number");
        NormalizedSupplierInvoiceNumber = NormalizeNumber(SupplierInvoiceNumber);
        InvoiceDate = invoiceDate;
        DueDate = Check.EndNotBeforeStart(invoiceDate, dueDate, "The due date");
    }

    public Guid SupplierId { get; private set; }
    public string SupplierInvoiceNumber { get; private set; }
    public string NormalizedSupplierInvoiceNumber { get; private set; }
    public DateOnly InvoiceDate { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public decimal Subtotal { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal FreightAmount { get; private set; }
    public decimal TotalAmount { get; private set; }
    public IReadOnlyList<PurchaseInvoiceLine> Lines => _lines;

    /// <summary>"inv-0042 " and "INV 0042" are the same bill: letters and digits only, upper case.</summary>
    public static string NormalizeNumber(string number) =>
        new([.. (number ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant)]);

    public PurchaseInvoiceLine AddLine(Guid productVariantId, int quantity, decimal unitCost)
    {
        EnsureDraft();
        var line = new PurchaseInvoiceLine(Id, _lines.Count + 1, productVariantId, quantity, unitCost);
        _lines.Add(line);
        Recalculate();
        return line;
    }

    public void SetCharges(decimal discount, decimal freight, decimal tax)
    {
        EnsureDraft();
        DiscountAmount = PurchaseAmounts.Check(discount, "Discount");
        FreightAmount = PurchaseAmounts.Check(freight, "Freight");
        TaxAmount = PurchaseAmounts.Check(tax, "Tax");
        Recalculate();
    }

    private void Recalculate()
    {
        Subtotal = _lines.Sum(l => l.LineTotal);
        TotalAmount = Subtotal - DiscountAmount + FreightAmount + TaxAmount;
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item to the invoice.");
        }

        if (DiscountAmount > Subtotal)
        {
            throw new DomainException("The discount cannot be more than the value of the goods.");
        }

        if (NormalizedSupplierInvoiceNumber.Length == 0)
        {
            throw new DomainException("The supplier invoice number needs at least one letter or digit.");
        }
    }
}

public sealed class PurchaseInvoiceLine : DocumentLine
{
    private PurchaseInvoiceLine()
    {
    }

    internal PurchaseInvoiceLine(Guid purchaseInvoiceId, int lineNumber, Guid productVariantId, int quantity, decimal unitCost)
    {
        PurchaseInvoiceId = purchaseInvoiceId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "product variant");
        Quantity = Check.PositiveQuantity(quantity, "Quantity");
        UnitCost = Check.UnitCost(unitCost, "Unit cost");
        LineTotal = Money.Round(Quantity * UnitCost);
    }

    public Guid PurchaseInvoiceId { get; private set; }
    public Guid ProductVariantId { get; private set; }
    public int Quantity { get; private set; }
    public decimal UnitCost { get; private set; }
    public decimal LineTotal { get; private set; }
}

/// <summary>
/// A goods receipt billed by a supplier invoice. A receipt can be billed only once (unique), so its stock is never
/// paid for twice; the receipt, not the bill, put the pieces into stock. Append-only.
/// </summary>
public sealed class PurchaseInvoiceReceipt : Entity, IAppendOnly
{
    private PurchaseInvoiceReceipt()
    {
    }

    public PurchaseInvoiceReceipt(Guid purchaseInvoiceId, Guid goodsReceiptId)
    {
        PurchaseInvoiceId = Check.Id(purchaseInvoiceId, "purchase invoice");
        GoodsReceiptId = Check.Id(goodsReceiptId, "goods receipt");
    }

    public Guid PurchaseInvoiceId { get; private set; }
    public Guid GoodsReceiptId { get; private set; }
}

/// <summary>
/// A purchase order closed before everything arrived: the rest is no longer expected. Recorded once per order
/// (unique), append-only; the order itself, once approved, never changes.
/// </summary>
public sealed class PurchaseOrderClosure : Entity, IAppendOnly
{
    public const int ReasonMaxLength = 200;

    private PurchaseOrderClosure()
    {
    }

    public PurchaseOrderClosure(Guid purchaseOrderId, DateTime closedAtUtc, Guid? closedByUserId, string? reason)
    {
        PurchaseOrderId = Check.Id(purchaseOrderId, "purchase order");
        ClosedAtUtc = closedAtUtc;
        ClosedByUserId = closedByUserId;
        Reason = Check.Optional(reason, ReasonMaxLength, "Reason");
    }

    public Guid PurchaseOrderId { get; private set; }
    public DateTime ClosedAtUtc { get; private set; }
    public Guid? ClosedByUserId { get; private set; }
    public string? Reason { get; private set; }
}

/// <summary>Goods sent back to a supplier. Posting takes the stock out and reduces what is owed.</summary>
public sealed class PurchaseReturn : PostableDocument
{
    public const int ReasonMaxLength = 200;
    private readonly List<PurchaseReturnLine> _lines = [];

    private PurchaseReturn()
    {
    }

    public PurchaseReturn(Guid branchId, Guid warehouseId, Guid supplierId, Guid? purchaseInvoiceId, DateOnly returnDate, string? reason)
        : base(branchId)
    {
        WarehouseId = Check.Id(warehouseId, "warehouse");
        SupplierId = Check.Id(supplierId, "supplier");
        PurchaseInvoiceId = Check.OptionalId(purchaseInvoiceId);
        ReturnDate = returnDate;
        Reason = Check.Optional(reason, ReasonMaxLength, "Reason");
    }

    public Guid WarehouseId { get; private set; }
    public Guid SupplierId { get; private set; }
    public Guid? PurchaseInvoiceId { get; private set; }
    public DateOnly ReturnDate { get; private set; }
    public string? Reason { get; private set; }

    /// <summary>What the supplier credits: quantities × return prices.</summary>
    public decimal TotalAmount { get; private set; }

    /// <summary>The value the pieces had in stock (average cost); the difference to the credit is a purchase price difference.</summary>
    public decimal StockValue { get; private set; }
    public IReadOnlyList<PurchaseReturnLine> Lines => _lines;

    public void RecordStockValue(decimal value)
    {
        EnsureDraft();
        StockValue = Check.Amount(value, "Stock value");
    }

    public PurchaseReturnLine AddLine(Guid productVariantId, int quantity, decimal unitCost)
    {
        EnsureDraft();
        var line = new PurchaseReturnLine(Id, _lines.Count + 1, productVariantId, quantity, unitCost);
        _lines.Add(line);
        TotalAmount = _lines.Sum(l => l.LineTotal);
        return line;
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item to the return.");
        }
    }
}

public sealed class PurchaseReturnLine : DocumentLine
{
    private PurchaseReturnLine()
    {
    }

    internal PurchaseReturnLine(Guid purchaseReturnId, int lineNumber, Guid productVariantId, int quantity, decimal unitCost)
    {
        PurchaseReturnId = purchaseReturnId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "product variant");
        Quantity = Check.PositiveQuantity(quantity, "Quantity");
        UnitCost = Check.UnitCost(unitCost, "Unit cost");
        LineTotal = Money.Round(Quantity * UnitCost);
    }

    public Guid PurchaseReturnId { get; private set; }
    public Guid ProductVariantId { get; private set; }
    public int Quantity { get; private set; }
    public decimal UnitCost { get; private set; }
    public decimal LineTotal { get; private set; }
}

/// <summary>A payment to a supplier (optionally against one invoice). Unique idempotency key against double posting.</summary>
public sealed class SupplierPayment : PostableDocument
{
    public const int ReferenceMaxLength = 100;

    private SupplierPayment()
    {
    }

    public SupplierPayment(Guid branchId, Guid supplierId, Guid? purchaseInvoiceId, Guid paymentMethodId, Guid? bankAccountId, decimal amount,
        DateOnly paymentDate, string? reference, Guid idempotencyKey, string? notes = null)
        : base(branchId)
    {
        SupplierId = Check.Id(supplierId, "supplier");
        PurchaseInvoiceId = Check.OptionalId(purchaseInvoiceId);
        PaymentMethodId = Check.Id(paymentMethodId, "payment method");
        BankAccountId = Check.OptionalId(bankAccountId);
        Amount = Check.PositiveAmount(amount, "Amount");
        PaymentDate = paymentDate;
        Reference = Check.Optional(reference, ReferenceMaxLength, "Reference");
        IdempotencyKey = Check.Id(idempotencyKey, "payment key");
        SetNotes(notes);
        if (Amount > Supplier.MaxAmount)
        {
            throw new DomainException("The amount is too large. Check the amount.");
        }
    }

    public Guid SupplierId { get; private set; }
    public Guid? PurchaseInvoiceId { get; private set; }
    public Guid PaymentMethodId { get; private set; }
    public Guid? BankAccountId { get; private set; }
    public decimal Amount { get; private set; }
    public DateOnly PaymentDate { get; private set; }
    public string? Reference { get; private set; }
    public Guid IdempotencyKey { get; private set; }

    protected override void ValidateForPosting()
    {
    }
}

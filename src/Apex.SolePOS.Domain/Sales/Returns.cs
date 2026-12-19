using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Sales;

/// <summary>How the value of a return went back to the customer (a summary of the refund; the way of paying is on the return).</summary>
public enum RefundMethod
{
    Cash = 0,

    /// <summary>Paid back by card, bank transfer or mobile wallet (recorded by hand).</summary>
    OriginalPayment = 1,

    /// <summary>Put on the customer's account: lowers what they owe, or becomes credit for their next purchase.</summary>
    StoreCredit = 2,

    /// <summary>The whole value went towards the new items of an exchange: no money changed hands for it.</summary>
    Exchange = 3,
}

/// <summary>The state of a returned piece, which decides where it goes.</summary>
public enum ReturnCondition
{
    /// <summary>Unworn, can be sold again: back into saleable stock.</summary>
    Resellable = 0,

    /// <summary>Worn, scuffed or with a damaged box: kept apart in damaged stock.</summary>
    Damaged = 1,

    /// <summary>A manufacturing fault: kept apart in damaged stock (e.g. to send back to the supplier).</summary>
    Defective = 2,
}

/// <summary>
/// Goods brought back by a customer, against a posted sale. Posting puts the pieces back into stock (resellable
/// pieces into saleable stock, the others into damaged stock) and records the refund. The original sale is never
/// changed: what was returned is worked out from the posted returns that point to its lines.
/// <para>
/// The value of the return (<see cref="RefundTotal"/>) is the price the customer paid for those pieces after every
/// discount. Part of it may go towards the new items of an exchange (<see cref="ExchangeCredit"/>); the rest
/// (<see cref="RefundPaid"/>) is paid back or put on the customer's account.
/// </para>
/// </summary>
public sealed class SaleReturn : PostableDocument
{
    public const int ReasonMaxLength = 200;
    public const int ReferenceMaxLength = 100;
    private readonly List<SaleReturnLine> _lines = [];

    private SaleReturn()
    {
    }

    public SaleReturn(Guid branchId, Guid warehouseId, Guid originalSaleId, Guid? cashierShiftId, Guid cashierUserId, Guid idempotencyKey,
        DateOnly businessDate, string? reason)
        : base(branchId)
    {
        WarehouseId = Check.Id(warehouseId, "warehouse");
        OriginalSaleId = Check.Id(originalSaleId, "original sale");
        CashierShiftId = Check.OptionalId(cashierShiftId);
        CashierUserId = Check.Id(cashierUserId, "cashier");
        IdempotencyKey = Check.Id(idempotencyKey, "return key");
        BusinessDate = businessDate;
        Reason = Check.Optional(reason, ReasonMaxLength, "Reason");
    }

    /// <summary>The stock location the counter works from (resellable pieces go back here).</summary>
    public Guid WarehouseId { get; private set; }
    public Guid OriginalSaleId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public Guid? CashierShiftId { get; private set; }
    public Guid CashierUserId { get; private set; }
    public Guid IdempotencyKey { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public RefundMethod RefundMethod { get; private set; }

    /// <summary>The way the money was paid back (cash, bank transfer, wallet, customer credit); null when nothing was paid back.</summary>
    public Guid? RefundPaymentMethodId { get; private set; }

    /// <summary>Transfer or wallet transaction number of the refund (never a card number).</summary>
    public string? RefundReference { get; private set; }

    /// <summary>Notes on the return as a whole.</summary>
    public string? Reason { get; private set; }

    /// <summary>The value of the pieces returned (what the customer paid for them).</summary>
    public decimal RefundTotal { get; private set; }

    /// <summary>The sales tax included in <see cref="RefundTotal"/>.</summary>
    public decimal TaxTotal { get; private set; }

    /// <summary>The part of the value that paid for the new items of an exchange.</summary>
    public decimal ExchangeCredit { get; private set; }

    /// <summary>Loyalty points given back: the share of the points that paid for the returned items.</summary>
    public int PointsBack { get; private set; }

    /// <summary>What those points had paid for; this part of the value goes back as points, not as money.</summary>
    public decimal PointsBackValue { get; private set; }

    /// <summary>
    /// The part paid back (or put on the customer's account): <see cref="RefundTotal"/> − <see cref="ExchangeCredit"/> −
    /// <see cref="PointsBackValue"/>.
    /// </summary>
    public decimal RefundPaid { get; private set; }

    /// <summary>The manager approval of a refund above the limit or of a return outside the return period.</summary>
    public Guid? ApprovalId { get; private set; }

    public IReadOnlyList<SaleReturnLine> Lines => _lines;

    public void SetCustomer(Guid? customerId)
    {
        EnsureDraft();
        CustomerId = Check.OptionalId(customerId);
    }

    public void SetApproval(Guid? approvalId)
    {
        EnsureDraft();
        ApprovalId = Check.OptionalId(approvalId);
    }

    public SaleReturnLine AddLine(Guid originalSaleLineId, Guid productVariantId, int quantity, decimal refundAmount, decimal taxAmount, decimal unitCost,
        ReturnCondition condition, string? reason, Guid stockWarehouseId)
    {
        EnsureDraft();
        if (_lines.Any(l => l.OriginalSaleLineId == originalSaleLineId))
        {
            throw new DomainException("Each sold item can be chosen once in a return.");
        }

        var line = new SaleReturnLine(Id, _lines.Count + 1, originalSaleLineId, productVariantId, quantity, refundAmount, taxAmount, unitCost, condition,
            reason, stockWarehouseId);
        _lines.Add(line);
        RefundTotal = _lines.Sum(l => l.RefundAmount);
        TaxTotal = _lines.Sum(l => l.TaxAmount);
        RefundPaid = RefundTotal - ExchangeCredit - PointsBackValue;
        return line;
    }

    /// <summary>Gives the customer back <paramref name="points"/> that had paid <paramref name="value"/> of the returned items (before <see cref="SetRefund"/>).</summary>
    public void SetPointsBack(int points, decimal value)
    {
        EnsureDraft();
        if (points < 0 || points == 0 != (value == 0) || value > RefundTotal)
        {
            throw new DomainException("The points given back do not match the returned items.");
        }

        PointsBack = points;
        PointsBackValue = Check.Amount(value, "Value of the points");
        RefundPaid = RefundTotal - ExchangeCredit - PointsBackValue;
    }

    /// <summary>
    /// How the value goes back: <paramref name="exchangeCredit"/> towards the new items of an exchange, the rest with
    /// <paramref name="paymentMethodId"/> (<paramref name="method"/> says what kind of refund it is).
    /// </summary>
    public void SetRefund(decimal exchangeCredit, RefundMethod method, Guid? paymentMethodId, string? reference)
    {
        EnsureDraft();
        var credit = Check.Amount(exchangeCredit, "Exchange credit");
        if (credit > RefundTotal - PointsBackValue)
        {
            throw new DomainException("The new items cannot use more than the value of the returned items.");
        }

        ExchangeCredit = credit;
        RefundPaid = RefundTotal - credit - PointsBackValue;
        RefundReference = Check.Optional(reference, ReferenceMaxLength, "Reference");
        if (RefundPaid == 0)
        {
            RefundMethod = credit > 0 ? RefundMethod.Exchange : Check.Defined(method, "refund method");
            RefundPaymentMethodId = null;
            return;
        }

        if (method == RefundMethod.Exchange)
        {
            throw new DomainException("Choose how the rest is paid back.");
        }

        RefundMethod = Check.Defined(method, "refund method");
        RefundPaymentMethodId = Check.Id(paymentMethodId ?? Guid.Empty, "way of paying back");
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("Choose at least one item to return.");
        }

        if (RefundPaid + ExchangeCredit + PointsBackValue != RefundTotal || RefundPaid < 0)
        {
            throw new DomainException("The refund does not match the value of the returned items.");
        }

        if (RefundPaid > 0 && RefundPaymentMethodId is null)
        {
            throw new DomainException("Choose how the money is paid back.");
        }

        if (RefundMethod == RefundMethod.StoreCredit && CustomerId is null)
        {
            throw new DomainException("Choose the customer whose account receives the credit.");
        }
    }
}

public sealed class SaleReturnLine : DocumentLine
{
    public const int ReasonMaxLength = 100;

    private SaleReturnLine()
    {
    }

    internal SaleReturnLine(Guid saleReturnId, int lineNumber, Guid originalSaleLineId, Guid productVariantId, int quantity, decimal refundAmount,
        decimal taxAmount, decimal unitCost, ReturnCondition condition, string? reason, Guid stockWarehouseId)
    {
        SaleReturnId = saleReturnId;
        LineNumber = lineNumber;
        OriginalSaleLineId = Check.Id(originalSaleLineId, "sold item");
        ProductVariantId = Check.Id(productVariantId, "product variant");
        Quantity = Check.PositiveQuantity(quantity, "Quantity");
        RefundAmount = Check.Amount(refundAmount, "Refund");
        TaxAmount = Check.Amount(taxAmount, "Tax");
        if (TaxAmount > RefundAmount)
        {
            throw new DomainException("The tax cannot be more than the refund.");
        }

        UnitCost = Check.UnitCost(unitCost, "Unit cost");
        Condition = Check.Defined(condition, "condition");
        Restock = condition == ReturnCondition.Resellable;
        Reason = Check.Optional(reason, ReasonMaxLength, "Reason");
        StockWarehouseId = Check.Id(stockWarehouseId, "stock location");
    }

    public Guid SaleReturnId { get; private set; }
    public Guid OriginalSaleLineId { get; private set; }
    public Guid ProductVariantId { get; private set; }
    public int Quantity { get; private set; }

    /// <summary>What the customer paid for these pieces (after every discount, tax included).</summary>
    public decimal RefundAmount { get; private set; }
    public decimal TaxAmount { get; private set; }

    /// <summary>The cost per piece recorded on the original sale: the pieces go back into stock at this cost.</summary>
    public decimal UnitCost { get; private set; }
    public ReturnCondition Condition { get; private set; }

    /// <summary>True when the pieces went back into saleable stock; false for damaged or faulty pieces.</summary>
    public bool Restock { get; private set; }

    /// <summary>Why the customer brought it back (size does not fit, faulty…).</summary>
    public string? Reason { get; private set; }

    /// <summary>Where the pieces went: the counter's location, or the location for damaged returns.</summary>
    public Guid StockWarehouseId { get; private set; }

    /// <summary>
    /// The share of a sold line's value for <paramref name="quantity"/> pieces: in proportion, except that the last
    /// pieces take whatever is left, so all returns of a line together never refund more (or less) than was paid.
    /// </summary>
    public static decimal Share(decimal lineAmount, int soldQuantity, decimal alreadyReturnedAmount, int alreadyReturnedQuantity, int quantity)
    {
        if (soldQuantity <= 0 || quantity <= 0 || alreadyReturnedQuantity < 0 || alreadyReturnedQuantity + quantity > soldQuantity)
        {
            throw new DomainException("More pieces cannot be returned than were sold.");
        }

        return alreadyReturnedQuantity + quantity == soldQuantity
            ? Math.Max(lineAmount - alreadyReturnedAmount, 0)
            : Math.Min(Money.Round(lineAmount * quantity / soldQuantity), Math.Max(lineAmount - alreadyReturnedAmount, 0));
    }
}

/// <summary>
/// An exchange: a return and a new sale handled together. The customer pays (or receives) only the difference.
/// The return and the sale are separate posted documents; this record links them.
/// </summary>
public sealed class Exchange : PostableDocument
{
    private Exchange()
    {
    }

    public Exchange(Guid branchId, Guid saleReturnId, Guid newSaleId, DateOnly businessDate)
        : base(branchId)
    {
        SaleReturnId = Check.Id(saleReturnId, "return");
        NewSaleId = Check.Id(newSaleId, "new sale");
        BusinessDate = businessDate;
    }

    public Guid SaleReturnId { get; private set; }
    public Guid NewSaleId { get; private set; }
    public DateOnly BusinessDate { get; private set; }

    /// <summary>New sale total minus the refund: positive when the customer pays more, negative when the shop pays back.</summary>
    public decimal DifferenceAmount { get; private set; }

    public void SetDifference(decimal newSaleTotal, decimal refundTotal)
    {
        EnsureDraft();
        DifferenceAmount = Check.SignedAmount(Check.Amount(newSaleTotal, "Sale total") - Check.Amount(refundTotal, "Refund"), "Difference");
    }

    protected override void ValidateForPosting()
    {
    }
}

/// <summary>
/// A bill put on hold at the counter (customer went to fetch money) so the cashier can serve the next customer.
/// It stores the cart, not a sale: nothing is posted until it is recalled and completed.
/// </summary>
public sealed class HeldSale : AuditableEntity
{
    public const int LabelMaxLength = 50;
    public const int MaxCartBytes = 64 * 1024;

    private HeldSale()
    {
        Label = string.Empty;
        CartJson = "{}";
    }

    public HeldSale(Guid branchId, Guid? counterId, Guid heldByUserId, string label, string cartJson, decimal total, DateTime heldAtUtc)
        : this()
    {
        BranchId = Check.Id(branchId, "branch");
        CounterId = Check.OptionalId(counterId);
        HeldByUserId = Check.Id(heldByUserId, "cashier");
        Label = Check.Required(label, LabelMaxLength, "Label");
        ArgumentNullException.ThrowIfNull(cartJson);
        CartJson = cartJson.Length is > 0 and <= MaxCartBytes ? cartJson : throw new DomainException("The held bill is too large.");
        Total = Check.Amount(total, "Total");
        HeldAtUtc = heldAtUtc;
    }

    public Guid BranchId { get; private set; }
    public Guid? CounterId { get; private set; }
    public Guid HeldByUserId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public string Label { get; private set; }

    /// <summary>The cart (items, quantities, discounts) as JSON.</summary>
    public string CartJson { get; private set; }
    public decimal Total { get; private set; }
    public DateTime HeldAtUtc { get; private set; }
    public DateTime? ResumedAtUtc { get; private set; }

    /// <summary>The sale it became, once completed.</summary>
    public Guid? CompletedSaleId { get; private set; }

    public void SetCustomer(Guid? customerId) => CustomerId = Check.OptionalId(customerId);

    public bool IsWaiting => ResumedAtUtc is null;

    public void Resume(DateTime nowUtc, Guid? saleId)
    {
        if (ResumedAtUtc is not null)
        {
            throw new DomainException("This held bill was already recalled.");
        }

        ResumedAtUtc = nowUtc;
        CompletedSaleId = Check.OptionalId(saleId);
    }
}

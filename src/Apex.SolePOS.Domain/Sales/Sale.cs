using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Promotions;

namespace Apex.SolePOS.Domain.Sales;

public enum PaymentKind
{
    Cash = 0,
    Card = 1,
    BankTransfer = 2,
    MobileWallet = 3,
    GiftCard = 4,
    StoreCredit = 5,
    CustomerAccount = 6,

    /// <summary>The value of items returned in an exchange, paying for the new items (never offered at the till).</summary>
    ExchangeCredit = 7,

    /// <summary>Loyalty points used as money: their value was set aside when they were earned.</summary>
    LoyaltyPoints = 8,
}

/// <summary>Which price list a sale uses.</summary>
public enum SalePriceLevel
{
    Retail = 0,

    /// <summary>The article's wholesale price (the retail price where none is set).</summary>
    Wholesale = 1,
}

/// <summary>
/// A sale at a counter. Built as a draft (lines and payments), then posted once with an invoice number. Posting
/// moves stock and money in the same transaction. <see cref="IdempotencyKey"/> is created by the till when the
/// cashier starts the sale; the database refuses a second sale with the same key, so a double click or a retry after
/// a network hiccup can never record the sale twice.
/// </summary>
public sealed class Sale : PostableDocument
{
    public const int MembershipNameMaxLength = 130;

    private readonly List<SaleLine> _lines = [];
    private readonly List<SalePayment> _payments = [];
    private readonly List<SalePromotion> _promotions = [];

    private Sale()
    {
    }

    public Sale(Guid branchId, Guid warehouseId, Guid? counterId, Guid? cashierShiftId, Guid cashierUserId, Guid idempotencyKey, DateOnly businessDate)
        : base(branchId)
    {
        WarehouseId = Check.Id(warehouseId, "warehouse");
        CounterId = Check.OptionalId(counterId);
        CashierShiftId = Check.OptionalId(cashierShiftId);
        CashierUserId = Check.Id(cashierUserId, "cashier");
        IdempotencyKey = Check.Id(idempotencyKey, "sale key");
        BusinessDate = businessDate;
    }

    public Guid WarehouseId { get; private set; }
    public Guid? CounterId { get; private set; }
    public Guid? CashierShiftId { get; private set; }
    public Guid CashierUserId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public Guid? SalespersonEmployeeId { get; private set; }
    public Guid IdempotencyKey { get; private set; }

    /// <summary>The shop's business date (Pakistan time).</summary>
    public DateOnly BusinessDate { get; private set; }
    public SalePriceLevel PriceLevel { get; private set; }

    /// <summary>The manager approval of a discount above the cashier's limit (null when none was needed).</summary>
    public Guid? DiscountApprovalId { get; private set; }

    public decimal Subtotal { get; private set; }
    public decimal LineDiscountTotal { get; private set; }

    /// <summary>The part of <see cref="LineDiscountTotal"/> given by the shop's offers (nobody approves it, see <see cref="Promotions"/>).</summary>
    public decimal PromotionDiscount { get; private set; }

    /// <summary>Discount on the whole bill, spread over the lines in proportion to their value (<see cref="SaleLine.BillDiscountShare"/>).</summary>
    public decimal BillDiscount { get; private set; }

    /// <summary>The part of <see cref="BillDiscount"/> the customer gets by the shop's own rule, as a member or VIP (nobody approves it).</summary>
    public decimal MembershipDiscount { get; private set; }

    /// <summary>Why there is a <see cref="MembershipDiscount"/>, as printed on the receipt ("Gold 5%").</summary>
    public string? MembershipName { get; private set; }
    public decimal TaxTotal { get; private set; }

    /// <summary>How the tax was rounded (the shop's rule when the sale was made).</summary>
    public TaxRounding TaxRounding { get; private set; }

    /// <summary>Whether discounts lowered the value the tax was worked out on (the shop's rule when the sale was made).</summary>
    public DiscountTaxTreatment DiscountTax { get; private set; }

    /// <summary>Rounding of the bill to a whole rupee (may be negative).</summary>
    public decimal RoundingAdjustment { get; private set; }
    public decimal GrandTotal { get; private set; }
    public decimal AmountPaid { get; private set; }
    public decimal ChangeGiven { get; private set; }

    public IReadOnlyList<SaleLine> Lines => _lines;
    public IReadOnlyList<SalePayment> Payments => _payments;

    /// <summary>What each offer took off each item.</summary>
    public IReadOnlyList<SalePromotion> Promotions => _promotions;

    public void SetCustomer(Guid? customerId)
    {
        EnsureDraft();
        CustomerId = Check.OptionalId(customerId);
    }

    public void SetSalesperson(Guid? employeeId)
    {
        EnsureDraft();
        SalespersonEmployeeId = Check.OptionalId(employeeId);
    }

    public void SetPriceLevel(SalePriceLevel level)
    {
        EnsureDraft();
        PriceLevel = Check.Defined(level, "price list");
    }

    /// <summary>The shop's tax rules for this bill; set before the items so every item is worked out the same way.</summary>
    public void SetTaxPolicy(SaleTaxPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureDraft();
        TaxRounding = Check.Defined(policy.Rounding, "tax rounding");
        DiscountTax = Check.Defined(policy.Discounts, "discount tax treatment");
        if (_lines.Count > 0)
        {
            Recalculate();
        }
    }

    public void SetDiscountApproval(Guid? approvalId)
    {
        EnsureDraft();
        DiscountApprovalId = Check.OptionalId(approvalId);
    }

    /// <summary>All discounts of the bill: on the items and on the whole bill.</summary>
    public decimal TotalDiscount => LineDiscountTotal + BillDiscount;

    /// <summary>The discounts given by the cashier (without offers and the membership discount): these may need a manager.</summary>
    public decimal GivenDiscount => TotalDiscount - MembershipDiscount - PromotionDiscount;

    /// <param name="lineDiscount">The cashier's discount on the item.</param>
    /// <param name="offers">The shop's offers on the item; taken off before the cashier's discount.</param>
    /// <param name="tax">The item's tax group, rate and price basis; without it, <paramref name="taxRatePercent"/> on a price that includes the tax.</param>
    public SaleLine AddLine(Guid productVariantId, int quantity, decimal unitPrice, decimal lineDiscount, decimal taxRatePercent, decimal unitCost, LineOutcome? offers = null,
        LineTax? tax = null)
    {
        EnsureDraft();
        offers ??= LineOutcome.None;
        var line = new SaleLine(Id, _lines.Count + 1, productVariantId, quantity, unitPrice, Check.Amount(lineDiscount, "Discount"), tax ?? LineTax.Included(taxRatePercent),
            unitCost, offers);
        _lines.Add(line);
        foreach (var offer in offers.Promotions)
        {
            _promotions.Add(new SalePromotion(Id, _promotions.Count + 1, line.Id, offer));
        }

        Recalculate();
        return line;
    }

    public void SetBillDiscount(decimal discount, decimal roundingAdjustment)
    {
        EnsureDraft();
        var amount = Check.Amount(discount, "Bill discount");
        if (amount > _lines.Sum(l => l.GrossAmount - l.DiscountAmount))
        {
            throw new DomainException("The discount cannot be more than the bill.");
        }

        BillDiscount = amount;
        MembershipDiscount = 0;
        MembershipName = null;
        RoundingAdjustment = Check.SignedAmount(roundingAdjustment, "Rounding");
        Recalculate();
    }

    /// <summary>
    /// The cashier's discount on the bill, and <paramref name="membershipPercent"/> off what is left for a member or VIP.
    /// Both together are the bill discount that is spread over the items.
    /// </summary>
    public void SetBillDiscount(decimal discount, decimal membershipPercent, string? membershipName)
    {
        SetBillDiscount(discount, 0m);
        var counts = AllForMembers ? _lines.Sum(l => l.GrossAmount - l.DiscountAmount) - discount : MembershipWeights(discount).Sum();
        var membership = Customers.LoyaltyMath.Discount(counts, Check.Percent(membershipPercent, "The membership discount"));
        if (membership > 0)
        {
            BillDiscount += membership;
            MembershipDiscount = membership;
            MembershipName = Check.Required(membershipName, MembershipNameMaxLength, "Membership");
            Recalculate();
        }
    }

    public SalePayment AddPayment(PaymentKind kind, decimal amount, Guid? paymentMethodId, Guid? giftCardId, string? reference)
    {
        EnsureDraft();
        var payment = new SalePayment(Id, _payments.Count + 1, kind, amount, paymentMethodId, giftCardId, reference);
        _payments.Add(payment);
        Recalculate();
        return payment;
    }

    private bool AllForMembers => _lines.TrueForAll(l => l.MembershipShare == 1m);

    /// <summary>What each line counts for the membership discount, after <paramref name="discount"/> on the bill: pieces in an offer may be left out.</summary>
    private List<decimal> MembershipWeights(decimal discount)
    {
        var weights = _lines.Select(l => l.GrossAmount - l.DiscountAmount).ToList();
        var shares = Spread(discount, weights);
        return [.. _lines.Select((l, i) => Money.Round((weights[i] - shares[i]) * l.MembershipShare))];
    }

    private static decimal[] Spread(decimal amount, List<decimal> weights) =>
        amount > 0 && weights.Sum() > 0 ? Money.Allocate(amount, weights) : new decimal[weights.Count];

    private void Recalculate()
    {
        // The bill discount is spread over the lines (rounded to the paisa, the parts add up exactly), so the tax and
        // the sales value of each line are after every discount.
        var weights = _lines.Select(l => l.GrossAmount - l.DiscountAmount).ToList();
        decimal[] shares;
        if (MembershipDiscount == 0 || AllForMembers)
        {
            shares = Spread(BillDiscount, weights);
        }
        else
        {
            // Pieces whose offer excludes the membership discount get no part of it.
            var given = BillDiscount - MembershipDiscount;
            shares = [.. Spread(given, weights).Zip(Spread(MembershipDiscount, MembershipWeights(given)), (a, b) => a + b)];
        }

        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i].ShareBillDiscount(shares[i], DiscountTax);
        }

        if (TaxRounding == TaxRounding.PerBill && _lines.Count > 1)
        {
            // One rounding for the whole bill; the paisas are shared over the items in proportion to their exact tax.
            var exact = _lines.Select(l => l.ExactTax).ToList();
            var total = Money.Round(exact.Sum());
            var parts = total > 0 ? Money.Allocate(total, exact) : new decimal[exact.Count];
            for (var i = 0; i < _lines.Count; i++)
            {
                _lines[i].SetTax(parts[i]);
            }
        }

        Subtotal = _lines.Sum(l => l.GrossAmount);
        LineDiscountTotal = _lines.Sum(l => l.DiscountAmount);
        PromotionDiscount = _lines.Sum(l => l.PromotionAmount);
        TaxTotal = _lines.Sum(l => l.TaxAmount);
        GrandTotal = _lines.Sum(l => l.NetAmount) + RoundingAdjustment;
        AmountPaid = _payments.Sum(p => p.Amount);
        var cashPaid = _payments.Where(p => p.Kind == PaymentKind.Cash).Sum(p => p.Amount);
        ChangeGiven = Math.Min(Math.Max(AmountPaid - GrandTotal, 0), cashPaid);
    }

    protected override void ValidateForPosting()
    {
        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item to the sale.");
        }

        if (GrandTotal < 0)
        {
            throw new DomainException("The discount cannot be more than the bill.");
        }

        if (AmountPaid - ChangeGiven != GrandTotal)
        {
            throw new DomainException("The payments do not cover the bill. Only cash can be given back as change.");
        }
    }
}

/// <summary>One item sold. Amounts are stored, not recomputed, so a reprinted receipt always shows the original figures.</summary>
public sealed class SaleLine : DocumentLine
{
    private SaleLine()
    {
    }

    internal SaleLine(Guid saleId, int lineNumber, Guid productVariantId, int quantity, decimal unitPrice, decimal cashierDiscount, LineTax tax, decimal unitCost,
        LineOutcome offers)
    {
        SaleId = saleId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "product variant");
        Quantity = Check.PositiveQuantity(quantity, "Quantity");
        UnitPrice = Check.Amount(unitPrice, "Price");
        GrossAmount = Money.Round(Quantity * UnitPrice);
        PromotionAmount = Check.Amount(offers.Amount, "Offer");
        DiscountAmount = PromotionAmount + cashierDiscount;
        MembershipShare = offers.MembershipShare;
        if (DiscountAmount > GrossAmount)
        {
            throw new DomainException("A discount cannot be more than the price.");
        }

        _tax = tax;
        TaxRatePercent = Check.Percent(tax.Rate, "Tax rate");
        TaxCategoryId = Check.OptionalId(tax.CategoryId);
        TaxIncluded = tax.PriceIncludesTax;
        TaxExempt = tax.IsExempt;
        UnitCost = Check.UnitCost(unitCost, "Unit cost");
        ShareBillDiscount(0, DiscountTaxTreatment.AfterDiscount);
    }

    public Guid SaleId { get; private set; }
    public Guid ProductVariantId { get; private set; }
    public int Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal GrossAmount { get; private set; }

    /// <summary>The discounts on this item: the shop's offers and the cashier's.</summary>
    public decimal DiscountAmount { get; private set; }

    /// <summary>The part of <see cref="DiscountAmount"/> given by the shop's offers.</summary>
    public decimal PromotionAmount { get; private set; }

    /// <summary>How much of the line may get the membership discount; only while the bill is worked out, not stored.</summary>
    internal decimal MembershipShare { get; private set; } = 1m;

    /// <summary>This line's part of the discount on the whole bill.</summary>
    public decimal BillDiscountShare { get; private set; }
    public decimal TaxRatePercent { get; private set; }
    public decimal TaxAmount { get; private set; }

    /// <summary>The item's tax group when sold (null: none).</summary>
    public Guid? TaxCategoryId { get; private set; }

    /// <summary>True when the price included the tax; false when the tax was added on top of the price.</summary>
    public bool TaxIncluded { get; private set; } = true;

    /// <summary>Sold as exempt from sales tax (reported apart).</summary>
    public bool TaxExempt { get; private set; }

    /// <summary>
    /// What the customer pays for the line: gross amount less its own discount and its part of the bill discount, plus
    /// the tax when it is added on top of the price (<see cref="TaxIncluded"/> false). It always includes <see cref="TaxAmount"/>.
    /// </summary>
    public decimal NetAmount { get; private set; }

    /// <summary>The line's value before the tax is added on top (equals <see cref="NetAmount"/> when the price includes the tax).</summary>
    public decimal ValueBeforeAddedTax => TaxIncluded ? NetAmount : NetAmount - TaxAmount;

    /// <summary>The unrounded tax, only while the bill is worked out.</summary>
    internal decimal ExactTax { get; private set; }

    private LineTax? _tax;

    /// <summary>Average cost per piece when sold, for profit reports.</summary>
    public decimal UnitCost { get; private set; }

    internal void ShareBillDiscount(decimal share, DiscountTaxTreatment discounts)
    {
        BillDiscountShare = Check.Amount(share, "Bill discount");
        var value = GrossAmount - DiscountAmount - BillDiscountShare;
        if (value < 0)
        {
            throw new DomainException("A discount cannot be more than the price.");
        }

        var tax = _tax ?? new LineTax(TaxCategoryId, TaxRatePercent, TaxIncluded, TaxExempt);
        ExactTax = tax.ExactTax(value, GrossAmount, discounts);
        _value = value;
        SetTax(Money.Round(ExactTax));
    }

    private decimal _value;

    internal void SetTax(decimal tax)
    {
        TaxAmount = tax;
        NetAmount = TaxIncluded ? _value : _value + tax;
    }
}

/// <summary>
/// What one offer took off one item of a sale, with the name it had then. The history and the effectiveness of offers are
/// read from these rows; they are locked with the sale.
/// </summary>
public sealed class SalePromotion : DocumentLine
{
    private SalePromotion()
    {
        Name = string.Empty;
    }

    internal SalePromotion(Guid saleId, int lineNumber, Guid saleLineId, LinePromotion offer)
    {
        SaleId = saleId;
        LineNumber = lineNumber;
        SaleLineId = saleLineId;
        PromotionId = Check.OptionalId(offer.PromotionId);
        CouponId = Check.OptionalId(offer.CouponId);
        Name = Check.Required(offer.Name, Promotion.NameMaxLength, "Offer name");
        Pieces = Check.PositiveQuantity(offer.Pieces, "Pieces");
        Amount = Check.PositiveAmount(offer.Amount, "Offer");
    }

    public Guid SaleId { get; private set; }
    public Guid SaleLineId { get; private set; }

    /// <summary>Null when an exchange kept the price that was paid (no offer of its own).</summary>
    public Guid? PromotionId { get; private set; }
    public Guid? CouponId { get; private set; }
    public string Name { get; private set; }
    public int Pieces { get; private set; }
    public decimal Amount { get; private set; }
}

/// <summary>A payment of a sale (cash, card, wallet, gift card…). Part of the sale: locked once the sale is posted.</summary>
public sealed class SalePayment : DocumentLine
{
    public const int ReferenceMaxLength = 100;

    private SalePayment()
    {
    }

    internal SalePayment(Guid saleId, int lineNumber, PaymentKind kind, decimal amount, Guid? paymentMethodId, Guid? giftCardId, string? reference)
    {
        SaleId = saleId;
        LineNumber = lineNumber;
        Kind = Check.Defined(kind, "payment type");
        Amount = Check.PositiveAmount(amount, "Payment");
        PaymentMethodId = Check.OptionalId(paymentMethodId);
        GiftCardId = Check.OptionalId(giftCardId);
        Reference = Check.Optional(reference, ReferenceMaxLength, "Reference");
        if (Kind == PaymentKind.Card && LooksLikeCardNumber(Reference))
        {
            throw new DomainException("Do not type the card number. Type only the slip or approval number from the card machine.");
        }

        if (Kind == PaymentKind.GiftCard && GiftCardId is null)
        {
            throw new DomainException("Choose the gift card.");
        }
    }

    public Guid SaleId { get; private set; }
    public PaymentKind Kind { get; private set; }
    public Guid? PaymentMethodId { get; private set; }
    public Guid? GiftCardId { get; private set; }
    public decimal Amount { get; private set; }

    /// <summary>Card slip, transfer or wallet transaction number (never a card number).</summary>
    public string? Reference { get; private set; }

    /// <summary>True when <paramref name="text"/> holds 12 or more digits in a row (spaces and dashes ignored): a full card number is never stored.</summary>
    public static bool LooksLikeCardNumber(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var run = 0;
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c))
            {
                if (++run >= 12)
                {
                    return true;
                }
            }
            else if (c is not (' ' or '-'))
            {
                run = 0;
            }
        }

        return false;
    }
}

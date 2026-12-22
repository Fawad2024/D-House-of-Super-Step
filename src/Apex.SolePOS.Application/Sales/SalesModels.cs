using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Application.Sales;

/// <summary>A way of paying offered at the till.</summary>
public sealed record TillPaymentMethod(Guid Id, string Name, PaymentKind Kind, bool RequiresReference);

/// <summary>
/// What the till needs when it opens: where it sells from, the ways of paying, the shop's rules and what the signed-in
/// cashier may do (the screen uses the flags only to show or hide buttons; the service checks every action again).
/// </summary>
public sealed record TillInfo(
    string? CounterName,
    Guid WarehouseId,
    string WarehouseName,
    IReadOnlyList<TillPaymentMethod> PaymentMethods,
    SalesSettings Settings,
    string? ReceiptPrinter,
    bool CashDrawer)
{
    /// <summary>The loyalty rules, for showing what points are worth.</summary>
    public LoyaltySettings Loyalty { get; init; } = LoyaltySettings.Default;

    /// <summary>The devices of this computer (all optional): scanner, drawer command, customer display.</summary>
    public HardwareSettings Hardware { get; init; } = HardwareSettings.None;

    /// <summary>The shop's tax rules, so the till shows the same tax the sale will record.</summary>
    public SaleTaxPolicy TaxPolicy { get; init; } = SaleTaxPolicy.Default;

    /// <summary>True when the shop is registered for sales tax and charges it.</summary>
    public bool ChargesTax { get; init; }

    /// <summary>Shown at the till when the business must report sales to FBR but reporting is not live.</summary>
    public string? FbrNotice { get; init; }

    /// <summary>Who may be chosen as the salesperson, and the signed-in person when they are one of them.</summary>
    public IReadOnlyList<Employees.NamedOption> Salespeople { get; init; } = [];
    public Guid? OwnEmployeeId { get; init; }

    /// <summary>The offers running today, without those that need a coupon (their codes are never sent to the till).</summary>
    public IReadOnlyList<PromotionRule> Offers { get; init; } = [];

    /// <summary>The shop has coupons that can be used today.</summary>
    public bool HasCoupons { get; init; }
    public bool CanDiscount { get; init; }
    public bool CanApproveDiscounts { get; init; }
    public bool CanHold { get; init; }
    public bool CanResume { get; init; }
    public bool CanCancelDraft { get; init; }
    public bool CanReprint { get; init; }
    public bool CanSetCreditLimit { get; init; }

    /// <summary>The shop works in shifts but this computer is no counter: it can sell, and its cash is in no shift.</summary>
    public bool OutsideShifts { get; init; }

    /// <summary>The shift open on this counter (its number and cashier); null when none is open.</summary>
    public string? ShiftNumber { get; init; }
    public string? ShiftCashier { get; init; }

    /// <summary>True when the shop sells only while a shift is open and this computer is a counter.</summary>
    public bool ShiftRequired { get; init; }
    public bool CanOpenShift { get; init; }
}

/// <summary>One size and colour of an article at the till. Purchase costs are never included.</summary>
public sealed record TillVariant(
    Guid VariantId,
    Guid? ColourId,
    string? Colour,
    Guid? SizeId,
    string? Size,
    int SizeOrder,
    string? Width,
    string Sku,
    decimal RetailPrice,
    decimal WholesalePrice,
    int Available,
    bool IsActive)
{
    public decimal Price(SalePriceLevel level) => level == SalePriceLevel.Wholesale ? WholesalePrice : RetailPrice;

    /// <summary>"Black / 38".</summary>
    public string Label => string.Join(" / ", new[] { Colour, Size, Width }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : "Standard";

    /// <summary>True when it can be sold now: switched on and in stock here.</summary>
    public bool CanSell => IsActive && Available > 0;
}

/// <summary>An article found at the till, with its sizes and colours.</summary>
/// <param name="ScannedVariantId">The size and colour of a scanned barcode or item code (null for an article number).</param>
public sealed record TillArticle(
    Guid ProductId,
    string ArticleNumber,
    string Name,
    string? Brand,
    decimal TaxRatePercent,
    byte[]? Thumbnail,
    IReadOnlyList<TillVariant> Variants,
    Guid? ScannedVariantId)
{
    public bool HasWholesalePrice { get; init; }
    public Guid CategoryId { get; init; }
    public Guid? BrandId { get; init; }
    public IReadOnlyCollection<Guid> CollectionIds { get; init; } = [];

    /// <summary>The article's sales tax today (group, rate, price basis); none when the shop does not charge sales tax.</summary>
    public LineTax Tax { get; init; } = LineTax.None;

    /// <summary>True when the tax is added on top of the price at the till.</summary>
    public bool TaxAddedOnTop => Tax.Rate > 0 && !Tax.PriceIncludesTax;

    /// <summary>The item as the offers see it.</summary>
    public BillItem BillItem(TillVariant variant, int quantity, decimal price)
    {
        ArgumentNullException.ThrowIfNull(variant);
        return new BillItem(new PromotionItem(ProductId, CategoryId, BrandId, CollectionIds, variant.ColourId, variant.SizeId, quantity, price), TaxRatePercent) { Tax = Tax };
    }
}

/// <summary>One of several articles matching a search.</summary>
public sealed record TillMatch(Guid ProductId, string ArticleNumber, string Name, string? Brand, decimal PriceFrom, decimal? PriceTo, int Available, byte[]? Thumbnail);

/// <summary>The result of a search: one article (exact match), or a list to choose from (possibly empty).</summary>
public sealed record TillLookup(TillArticle? Article, IReadOnlyList<TillMatch> Matches);

/// <summary>An item on the bill. <paramref name="UnitPrice"/> is the price the cashier saw: it is checked against the price list.</summary>
/// <param name="Discount">Discount on the line in rupees (a percentage is converted by the till).</param>
public sealed record SaleLineInput(Guid VariantId, int Quantity, decimal UnitPrice, decimal Discount = 0);

/// <summary>One payment. <paramref name="GiftCardNumber"/> only for gift cards; <paramref name="Reference"/> is a slip or transaction number, never a card number.</summary>
public sealed record SalePaymentInput(Guid PaymentMethodId, decimal Amount, string? Reference = null, string? GiftCardNumber = null);

/// <summary>
/// A sale to complete. <paramref name="IdempotencyKey"/> is created when the bill starts and stays the same when the
/// cashier presses Complete again (after an error or a double click): the sale is recorded once.
/// </summary>
public sealed record CompleteSaleRequest(
    Guid IdempotencyKey,
    IReadOnlyList<SaleLineInput> Lines,
    IReadOnlyList<SalePaymentInput> Payments,
    decimal BillDiscount = 0,
    Guid? CustomerId = null,
    SalePriceLevel PriceLevel = SalePriceLevel.Retail,
    string? Notes = null)
{
    /// <summary>A manager's approval for a discount above the cashier's limit, or a price below an article's lowest price.</summary>
    public ManagerApprovalRequest? DiscountApproval { get; init; }
    public string? CouponCode { get; init; }

    /// <summary>Offers the cashier took off this bill.</summary>
    public IReadOnlyList<Guid> LeftOutOffers { get; init; } = [];

    /// <summary>The employee who sold it, for their sales and commission; null for none.</summary>
    public Guid? SalespersonId { get; init; }

    /// <summary>The total the customer was told: when the offers changed meanwhile, the sale is refused instead of charging another amount.</summary>
    public decimal? ExpectedTotal { get; init; }
}

/// <summary>The completed sale.</summary>
/// <param name="AlreadyRecorded">True when the same sale had already been completed (a repeated request): nothing new was saved.</param>
public sealed record SaleResult(
    Guid SaleId,
    string Number,
    int Pieces,
    decimal Total,
    decimal Paid,
    decimal Change,
    decimal OnCredit,
    bool AlreadyRecorded);

/// <summary>An item of a held bill (what was on the screen).</summary>
public sealed record HeldLine(Guid VariantId, int Quantity, decimal UnitPrice, decimal Discount);

/// <summary>A bill put aside, to be completed later.</summary>
public sealed record HoldRequest(IReadOnlyList<HeldLine> Lines, decimal BillDiscount, Guid? CustomerId, SalePriceLevel PriceLevel, string? Label)
{
    public string? CouponCode { get; init; }
    public IReadOnlyList<Guid> LeftOutOffers { get; init; } = [];
    public Guid? SalespersonId { get; init; }
}

public sealed record HeldBillItem(Guid Id, string Label, int Pieces, decimal Total, DateTime HeldAtUtc, string HeldBy, string? Customer);

/// <summary>An item of a resumed bill with what the till shows for it today.</summary>
public sealed record ResumedLine(TillArticle Article, TillVariant Variant, int Quantity, decimal UnitPrice, decimal Discount);

/// <summary>A held bill brought back to the till. <paramref name="Notes"/> lists items that changed while it waited.</summary>
public sealed record ResumedBill(IReadOnlyList<ResumedLine> Lines, decimal BillDiscount, TillCustomer? Customer, SalePriceLevel PriceLevel, IReadOnlyList<string> Notes)
{
    public TillCoupon? Coupon { get; init; }
    public IReadOnlyList<Guid> LeftOutOffers { get; init; } = [];
    public Guid? SalespersonId { get; init; }
}

/// <summary>A registered customer at the till, with what they owe on credit.</summary>
public sealed record TillCustomer(Guid Id, string Code, string Name, string? Phone, decimal CreditLimit, decimal Balance)
{
    /// <summary>How much more may be bought on credit.</summary>
    public decimal AvailableCredit => Math.Max(CreditLimit - Balance, 0);
    public string? MembershipNumber { get; init; }
    public CustomerCategory Category { get; init; }

    /// <summary>Points the customer can use today.</summary>
    public int Points { get; init; }
    public MemberBenefit Benefit { get; init; } = MemberBenefit.None;

    /// <summary>On how many bills this customer already used the offers that have a limit for each customer.</summary>
    public IReadOnlyDictionary<Guid, int> OfferUses { get; init; } = new Dictionary<Guid, int>();
}

/// <summary>The quick registration at the till; the rest of the details can be added on the Customers page.</summary>
/// <param name="JoinMembership">Joins the loyalty programme with a new membership number.</param>
/// <param name="AllowsMessages">The customer agreed to receive messages.</param>
public sealed record NewCustomerRequest(string Name, string? Phone, decimal CreditLimit = 0, string? WhatsAppNumber = null, string? PreferredSize = null,
    bool JoinMembership = false, bool AllowsMessages = false);

/// <summary>The receipt of a sale. <paramref name="IsReprint"/> marks a copy printed again later.</summary>
public sealed record ReceiptData(
    Guid SaleId,
    string Number,
    DateTime PostedAtUtc,
    string Cashier,
    string? Counter,
    string? Customer,
    string? CustomerPhone,
    SalePriceLevel PriceLevel,
    IReadOnlyList<ReceiptLine> Lines,
    decimal Subtotal,
    decimal ItemDiscounts,
    decimal BillDiscount,
    decimal Tax,
    decimal Total,
    IReadOnlyList<ReceiptPayment> Payments,
    decimal Paid,
    decimal Change,
    decimal OnCredit,
    string? Notes,
    bool IsReprint)
{
    public int Pieces => Lines.Sum(l => l.Quantity);

    /// <summary>What each of the shop's offers took off (together part of <see cref="ItemDiscounts"/>).</summary>
    public IReadOnlyList<ReceiptOffer> Offers { get; init; } = [];
    public decimal OfferDiscount => Offers.Sum(o => o.Amount);

    /// <summary>The part of <see cref="BillDiscount"/> given for the membership or VIP category.</summary>
    public decimal MembershipDiscount { get; init; }
    public string? MembershipName { get; init; }
    public int PointsUsed { get; init; }
    public int PointsEarned { get; init; }

    /// <summary>The customer's points after this sale; null when the sale moved no points.</summary>
    public int? PointsBalance { get; init; }

    /// <summary>The shop's details printed on the receipt: those of the day of the sale (<c>ReceiptSnapshots</c>).</summary>
    public BusinessDetails? Business { get; init; }

    /// <summary>What the customer owed in all right after this sale; only for a sale (partly) on the customer's account.</summary>
    public decimal? CustomerBalance { get; init; }

    /// <summary>The part of <see cref="Tax"/> added on top of prices without tax (the rest is inside the prices).</summary>
    public decimal TaxAdded { get; init; }

    /// <summary>The invoice number FBR gave this sale, once FBR accepted it (never made up; null otherwise).</summary>
    public string? FbrInvoiceNumber { get; init; }
}

public sealed record ReceiptLine(string ArticleNumber, string Name, string Item, int Quantity, decimal UnitPrice, decimal Discount, decimal Total)
{
    public string? Size { get; init; }
    public string? Colour { get; init; }

    /// <summary>The offers on this item (part of <see cref="Discount"/>).</summary>
    public IReadOnlyList<ReceiptOffer> Offers { get; init; } = [];
}

public sealed record ReceiptOffer(string Name, decimal Amount);

public sealed record ReceiptPayment(string Method, decimal Amount, string? Reference);

/// <summary>A sale in the history. <paramref name="Profit"/> only for people who may see profit.</summary>
public sealed record SaleListItem(
    Guid Id,
    string Number,
    DateTime PostedAtUtc,
    string Cashier,
    string? Customer,
    int Pieces,
    decimal Total,
    decimal Discount,
    string PaidBy,
    decimal OnCredit,
    decimal? Profit);

/// <summary>Filter of the sale history. Without "View all sales" only the person's own sales of today are listed.</summary>
public sealed record SaleQuery(DateOnly? From = null, DateOnly? To = null, string? Search = null, int Take = 300);

public sealed record SaleHistory(IReadOnlyList<SaleListItem> Sales, bool OnlyOwnToday, bool ShowsProfit)
{
    public decimal Total => Sales.Sum(s => s.Total);
}

/// <summary>A sale with its receipt, and its cost and profit when the person may see them.</summary>
public sealed record SaleDetails(ReceiptData Receipt, decimal? Cost, decimal? Profit, string? DiscountApprovedBy)
{
    /// <summary>The employee the sale counts for.</summary>
    public string? Salesperson { get; init; }
}

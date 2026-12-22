using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.Application.Sales;

/// <summary>A coupon accepted at the till: its code and the offer it opens.</summary>
public sealed record TillCoupon(Guid Id, string Code, PromotionRule Offer);

/// <summary>Pieces taken in exchange for the same article at the same list price keep what was paid for them.</summary>
public sealed record KeptPrice(int Pieces, decimal Value, string Name);

/// <summary>An item of a bill as the calculation needs it.</summary>
public sealed record BillItem(PromotionItem Item, decimal TaxRatePercent)
{
    public KeptPrice? Kept { get; init; }

    /// <summary>The item's tax group, rate on the day and price basis (without it: the rate on a price including the tax).</summary>
    public LineTax? Tax { get; init; }
    public decimal Gross => Money.Round(Item.Quantity * Item.UnitPrice);
}

/// <summary>The offers that may be used on a bill, with what is known about the customer.</summary>
public sealed record BillOffers(IReadOnlyList<PromotionRule> Rules, PromotionContext Context, Guid? CouponId = null)
{
    public static BillOffers For(DateOnly today, SalePriceLevel level, IReadOnlyList<PromotionRule> rules, TillCustomer? customer, TillCoupon? coupon = null,
        IReadOnlyCollection<Guid>? leftOut = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return new BillOffers(coupon is null ? rules : [.. rules, coupon.Offer], new PromotionContext(today, level)
        {
            HasCustomer = customer is not null,
            IsMember = customer?.MembershipNumber is not null,
            Category = customer?.Category,
            UsesByCustomer = customer?.OfferUses ?? new Dictionary<Guid, int>(),
            CouponPromotionId = coupon?.Offer.Id,
            LeftOut = leftOut ?? [],
        }, coupon?.Id);
    }
}

/// <summary>The figures of a bill.</summary>
/// <param name="Given">The cashier's own discounts, on items and on the bill.</param>
public sealed record BillTotals(decimal Subtotal, decimal Offers, decimal Given, decimal Membership, decimal Tax, decimal Total)
{
    public static BillTotals Empty { get; } = new(0m, 0m, 0m, 0m, 0m, 0m);
}

/// <summary>
/// Works out a bill: first the shop's offers, then the cashier's discount on an item, then the cashier's discount on the
/// bill, then the membership discount. The till shows these figures while the cashier types and <see cref="SaleService"/>
/// uses the same calculation when it posts the sale, so what the customer is told is what is recorded.
/// </summary>
public static class BillCalculator
{
    /// <summary>The offers of each item, in the order of the bill.</summary>
    public static IReadOnlyList<LineOutcome> Offers(IReadOnlyList<BillItem> items, BillOffers offers)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(offers);
        var result = PromotionEngine.Apply([.. items.Select(i => i.Kept is { } kept ? i.Item with { Quantity = i.Item.Quantity - kept.Pieces } : i.Item)], offers.Rules, offers.Context);
        return [.. items.Zip(result.Lines, (item, outcome) =>
        {
            var lines = outcome.Promotions.Select(p => p.PromotionId == offers.Context.CouponPromotionId ? p with { CouponId = offers.CouponId } : p).ToList();
            if (item.Kept is not { } kept)
            {
                return outcome with { Promotions = lines };
            }

            // The kept pieces already had every discount of their own sale.
            var less = Money.Round(kept.Pieces * item.Item.UnitPrice) - kept.Value;
            if (less > 0)
            {
                lines.Add(new LinePromotion(null, kept.Name, kept.Pieces, less));
            }

            var left = item.Gross - lines.Sum(l => l.Amount);
            return outcome with { Promotions = lines, MembershipShare = left <= 0 ? 0m : outcome.MembershipShare * (left - kept.Value) / left };
        })];
    }

    /// <param name="lineDiscounts">The cashier's discount on each item, in rupees.</param>
    /// <param name="policy">The shop's tax rules (rounding, discounts); the default rules when not given.</param>
    public static BillTotals Total(IReadOnlyList<BillItem> items, IReadOnlyList<LineOutcome> offers, IReadOnlyList<decimal> lineDiscounts, decimal billDiscount, MemberBenefit benefit,
        SaleTaxPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(offers);
        ArgumentNullException.ThrowIfNull(lineDiscounts);
        ArgumentNullException.ThrowIfNull(benefit);
        if (items.Count == 0)
        {
            return BillTotals.Empty;
        }

        var sale = new Sale(Anyone, Anyone, null, null, Anyone, Anyone, DateOnly.MinValue);
        Fill(sale, [.. items.Select((item, i) => new BillLine(item.Item.ProductId, item.Item.Quantity, item.Item.UnitPrice, lineDiscounts[i], item.TaxRatePercent, offers[i])
            {
                Tax = item.Tax,
            })], billDiscount, benefit, policy);
        return new BillTotals(sale.Subtotal, sale.PromotionDiscount, sale.GivenDiscount, sale.MembershipDiscount, sale.TaxTotal, sale.GrandTotal);
    }

    /// <summary>No member discount at wholesale prices, which are already reduced; a member still earns points.</summary>
    public static MemberBenefit Benefit(MemberBenefit? benefit, SalePriceLevel level) =>
        benefit is null ? MemberBenefit.None : level == SalePriceLevel.Wholesale ? benefit with { DiscountPercent = 0m, DiscountName = null } : benefit;

    /// <summary>
    /// The prices kept in an exchange: for each new item, the pieces of the same article at the same list price that came
    /// back (another size or colour), with what was really paid for them. Returned pieces are used once, in the order given.
    /// </summary>
    public static IReadOnlyList<KeptPrice?> Kept(string saleNumber, IEnumerable<(Guid ProductId, decimal UnitPrice, decimal Paid)> returnedPieces, IEnumerable<PromotionItem> newItems)
    {
        ArgumentNullException.ThrowIfNull(returnedPieces);
        ArgumentNullException.ThrowIfNull(newItems);
        var back = returnedPieces.ToList();
        var result = new List<KeptPrice?>();
        foreach (var item in newItems)
        {
            var same = back.Where(p => p.ProductId == item.ProductId && p.UnitPrice == item.UnitPrice).Take(item.Quantity).ToList();
            foreach (var piece in same)
            {
                back.Remove(piece);
            }

            result.Add(same.Count == 0 ? null : new KeptPrice(same.Count, same.Sum(p => p.Paid), $"Same price as on {saleNumber}"));
        }

        return result;
    }

    private static readonly Guid Anyone = new("00000000-0000-0000-0000-000000000001");

    internal sealed record BillLine(Guid VariantId, int Quantity, decimal UnitPrice, decimal Discount, decimal TaxRatePercent, LineOutcome Offers, decimal UnitCost = 0m)
    {
        public LineTax? Tax { get; init; }
    }

    internal static void Fill(Sale sale, IReadOnlyList<BillLine> lines, decimal billDiscount, MemberBenefit benefit, SaleTaxPolicy? policy = null)
    {
        sale.SetTaxPolicy(policy ?? SaleTaxPolicy.Default);
        foreach (var line in lines)
        {
            sale.AddLine(line.VariantId, line.Quantity, line.UnitPrice, line.Discount, line.TaxRatePercent, line.UnitCost, line.Offers, line.Tax);
        }

        sale.SetBillDiscount(billDiscount, benefit.DiscountPercent, benefit.DiscountName);
    }
}

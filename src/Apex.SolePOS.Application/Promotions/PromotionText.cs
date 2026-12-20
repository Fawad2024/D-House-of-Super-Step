using System.Globalization;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Promotions;

namespace Apex.SolePOS.Application.Promotions;

/// <summary>Offers in plain words, the same on the till, the Promotions page and in the audit log.</summary>
public static class PromotionText
{
    public static string Name(PromotionType type) => type switch
    {
        PromotionType.Percentage => "Percentage discount",
        PromotionType.FixedAmount => "Fixed amount discount",
        PromotionType.Article => "Discount on articles",
        PromotionType.Category => "Discount on a category",
        PromotionType.Brand => "Discount on a brand",
        PromotionType.SizeClearance => "Size clearance",
        PromotionType.ColourClearance => "Colour clearance",
        PromotionType.BuyOneGetOne => "Buy one get one",
        PromotionType.BuyTwo => "Buy two get a discount",
        PromotionType.Bundle => "Bundle",
        PromotionType.MinimumBill => "Minimum bill amount",
        PromotionType.Membership => "Membership discount",
        PromotionType.Coupon => "Coupon code",
        _ => "Wholesale discount",
    };

    /// <summary>What the customer gets: "20% off", "Buy 1, get 1 free", "Rs 500 off the bill".</summary>
    public static string Gives(PromotionTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var off = terms.DiscountType == DiscountType.Percentage ? $"{Number(terms.Value)}%" : TillMath.Rs(terms.Value);
        return PromotionRules.MethodOf(terms.Type) switch
        {
            PromotionMethod.CheaperPieces => $"Buy {terms.BuyQuantity}, get {terms.GetQuantity} " + (terms.Value == 100 ? "free" : $"at {off} off"),
            PromotionMethod.Set => $"{off} off the set",
            PromotionMethod.Bill => $"{off} off the bill",
            _ => $"{off} off" + (terms.DiscountType == DiscountType.FixedAmount ? " each" : string.Empty),
        };
    }

    /// <summary>What the bill needs for it: "from 2 pieces, members only"; empty when nothing.</summary>
    public static string Needs(PromotionTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return string.Join(", ", new[]
        {
            terms.MinimumQuantity > 1 ? $"from {terms.MinimumQuantity} pieces" : null,
            terms.MinimumAmount > 0 ? $"from {TillMath.Rs(terms.MinimumAmount)}" : null,
            terms.MembersOnly ? "members only" : null,
            terms.CustomerCategory is { } category ? $"{Name(category)} customers only" : null,
            terms.Prices switch { PromotionPrices.Wholesale => "wholesale bills", PromotionPrices.Both => "retail and wholesale bills", _ => null },
            terms.MaxUses is { } most ? $"on the first {most:#,##0} bills" : null,
            terms.MaxUsesPerCustomer is { } each ? (each == 1 ? "once per customer" : $"{each} times per customer") : null,
        }.OfType<string>());
    }

    public static string Name(CustomerCategory category) => category == CustomerCategory.Vip ? "VIP" : category.ToString();

    public static string Name(PromotionTargetKind kind, bool plural = true) => kind switch
    {
        PromotionTargetKind.Article => plural ? "Articles" : "Article",
        PromotionTargetKind.Category => plural ? "Categories" : "Category",
        PromotionTargetKind.Brand => plural ? "Brands" : "Brand",
        PromotionTargetKind.Collection => plural ? "Collections" : "Collection",
        PromotionTargetKind.Colour => plural ? "Colours" : "Colour",
        _ => plural ? "Sizes" : "Size",
    };

    public static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}

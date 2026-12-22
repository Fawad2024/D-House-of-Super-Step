using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Sales;

/// <summary>How the sales tax of a bill is rounded to the paisa.</summary>
public enum TaxRounding
{
    /// <summary>Each item's tax is rounded on its own (the bill's tax is the sum of the items).</summary>
    PerLine = 0,

    /// <summary>The bill's tax is worked out exactly and rounded once; it is then shared over the items to the paisa.</summary>
    PerBill = 1,
}

/// <summary>Whether discounts lower the value the tax is worked out on.</summary>
public enum DiscountTaxTreatment
{
    /// <summary>Tax on the price after every discount (offers, the cashier's, the bill's, membership).</summary>
    AfterDiscount = 0,

    /// <summary>Tax on the full price before discounts (only where the shop's accountant says the law requires it).</summary>
    OnFullPrice = 1,
}

/// <summary>The shop's tax rules for a bill, stored on the sale so a reprint or a return works with the same rules.</summary>
public sealed record SaleTaxPolicy(TaxRounding Rounding, DiscountTaxTreatment Discounts)
{
    public static SaleTaxPolicy Default { get; } = new(TaxRounding.PerLine, DiscountTaxTreatment.AfterDiscount);
}

/// <summary>
/// The sales tax of one item: its tax group, the rate in force on the sale's day, whether the price already includes the
/// tax and whether the item is exempt. <see cref="None"/> when the shop does not charge sales tax.
/// </summary>
public sealed record LineTax(Guid? CategoryId, decimal RatePercent, bool PriceIncludesTax, bool IsExempt)
{
    public static LineTax None { get; } = new(null, 0m, true, false);

    /// <summary>A rate on a price that includes the tax, without a tax group (older callers).</summary>
    public static LineTax Included(decimal ratePercent) => ratePercent == 0 ? None : new(null, ratePercent, true, false);

    public decimal Rate => IsExempt ? 0m : RatePercent;

    /// <summary>
    /// The exact (unrounded) tax of an item. <paramref name="value"/> is what is left of the price after every discount;
    /// <paramref name="gross"/> the full price. With prices that include the tax, the tax is the tax part of the amount;
    /// otherwise it is added on top.
    /// </summary>
    public decimal ExactTax(decimal value, decimal gross, DiscountTaxTreatment discounts)
    {
        if (Rate == 0 || value == 0)
        {
            return 0m;
        }

        var basis = discounts == DiscountTaxTreatment.OnFullPrice ? gross : value;
        var tax = PriceIncludesTax ? basis * Rate / (100m + Rate) : basis * Rate / 100m;

        // Included in the price, the tax can never be more than what the customer pays.
        return PriceIncludesTax ? Math.Min(tax, value) : tax;
    }

    /// <summary>The tax worked out on one item and rounded to the paisa.</summary>
    public decimal Tax(decimal value, decimal gross, DiscountTaxTreatment discounts) => Money.Round(ExactTax(value, gross, discounts));
}

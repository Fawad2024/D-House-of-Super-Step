using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>The sale's own arithmetic: discounts spread over the items, tax inside the price, change and card references.</summary>
public sealed class SaleRulesTests
{
    private static Sale NewSale() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, Guid.CreateVersion7(), Guid.CreateVersion7(), new DateOnly(2026, 12, 15));

    [Fact]
    public void The_bill_discount_is_spread_over_the_items_by_their_value_and_adds_up_exactly()
    {
        var sale = NewSale();
        sale.AddLine(Guid.CreateVersion7(), 1, 1_000m, 0m, 0m, 0m);
        sale.AddLine(Guid.CreateVersion7(), 1, 1_000m, 0m, 0m, 0m);
        sale.AddLine(Guid.CreateVersion7(), 1, 1_000m, 0m, 0m, 0m);

        sale.SetBillDiscount(100m, 0m);

        Assert.Equal(100m, sale.Lines.Sum(l => l.BillDiscountShare));
        Assert.All(sale.Lines, l => Assert.InRange(l.BillDiscountShare, 33.33m, 33.34m));
        Assert.Equal(2_900m, sale.GrandTotal);
        Assert.Equal(2_900m, sale.Lines.Sum(l => l.NetAmount));
        Assert.Equal(100m, sale.TotalDiscount);
    }

    [Fact]
    public void Item_discounts_lower_an_items_share_of_the_bill_discount()
    {
        var sale = NewSale();
        sale.AddLine(Guid.CreateVersion7(), 2, 4_500m, 1_000m, 0m, 2_500m); // 9,000 − 1,000 = 8,000
        sale.AddLine(Guid.CreateVersion7(), 1, 2_000m, 0m, 0m, 1_200m);

        sale.SetBillDiscount(1_000m, 0m);

        Assert.Equal([800m, 200m], sale.Lines.Select(l => l.BillDiscountShare));
        Assert.Equal((1_000m, 1_000m, 2_000m, 9_000m), (sale.LineDiscountTotal, sale.BillDiscount, sale.TotalDiscount, sale.GrandTotal));
        Assert.Throws<DomainException>(() => sale.SetBillDiscount(10_000.01m, 0m));
    }

    [Fact]
    public void Tax_is_worked_out_inside_the_price_after_discounts()
    {
        var sale = NewSale();
        sale.AddLine(Guid.CreateVersion7(), 1, 1_180m, 0m, 18m, 800m);
        Assert.Equal(180m, sale.TaxTotal);

        sale.SetBillDiscount(118m, 0m);
        Assert.Equal((1_062m, 162m), (sale.GrandTotal, sale.TaxTotal));
    }

    [Fact]
    public void Only_cash_gives_change_and_the_payments_must_cover_the_bill()
    {
        var sale = NewSale();
        sale.AddLine(Guid.CreateVersion7(), 1, 4_500m, 0m, 0m, 2_500m);
        sale.AddPayment(PaymentKind.Card, 2_000m, null, null, "004512");
        sale.AddPayment(PaymentKind.Cash, 3_000m, null, null, null);
        Assert.Equal((5_000m, 500m), (sale.AmountPaid, sale.ChangeGiven));
        sale.Post("DH-000001", DateTime.UtcNow, Guid.CreateVersion7());
        Assert.Equal(DocumentStatus.Posted, sale.Status);

        var shortPaid = NewSale();
        shortPaid.AddLine(Guid.CreateVersion7(), 1, 4_500m, 0m, 0m, 2_500m);
        shortPaid.AddPayment(PaymentKind.Card, 5_000m, null, null, null);
        Assert.Throws<DomainException>(() => shortPaid.Post("DH-000002", DateTime.UtcNow, Guid.CreateVersion7()));
    }

    [Theory]
    [InlineData("4111111111111111", true)]
    [InlineData("4111 1111 1111 1111", true)]
    [InlineData("4111-1111-1111", true)]
    [InlineData("004512", false)]
    [InlineData("APPR 123456 / 7890", false)]
    [InlineData("12345678901", false)]
    [InlineData(null, false)]
    public void A_card_reference_that_looks_like_a_card_number_is_recognised(string? reference, bool looksLikeCard)
    {
        Assert.Equal(looksLikeCard, SalePayment.LooksLikeCardNumber(reference));
    }

    [Fact]
    public void A_card_payment_never_stores_a_card_number()
    {
        var sale = NewSale();
        sale.AddLine(Guid.CreateVersion7(), 1, 4_500m, 0m, 0m, 2_500m);
        var refused = Assert.Throws<DomainException>(() => sale.AddPayment(PaymentKind.Card, 4_500m, null, null, "4111 1111 1111 1111"));
        Assert.Contains("card number", refused.Message, StringComparison.Ordinal);

        // A wallet's transaction number may be long: only cards are checked.
        sale.AddPayment(PaymentKind.MobileWallet, 4_500m, null, null, "202612151234567890");
    }

    [Fact]
    public void Payment_methods_say_where_they_are_offered()
    {
        Assert.Equal(PaymentUse.Sales, SystemPaymentMethods.All.Single(d => d.Name == SystemPaymentMethods.DebitCard).Use);
        Assert.Equal(PaymentUse.Purchases, SystemPaymentMethods.All.Single(d => d.Name == SystemPaymentMethods.Cheque).Use);
        Assert.Equal(PaymentUse.Both, SystemPaymentMethods.All.Single(d => d.Name == SystemPaymentMethods.Cash).Use);
        Assert.Throws<DomainException>(() => new PaymentMethod(Guid.CreateVersion7(), "Voucher", PaymentKind.Cash, false).SetUse(PaymentUse.None));
    }
}

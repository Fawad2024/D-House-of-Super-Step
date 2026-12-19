using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>A return's own arithmetic: the value of returned pieces, the refund split and the return policy check.</summary>
public sealed class ReturnRulesTests
{
    private static SaleReturn NewReturn() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, Guid.CreateVersion7(), Guid.CreateVersion7(), new DateOnly(2026, 12, 18), null);

    [Theory]
    [InlineData("13200", 3, "0", 0, 1, "4400")] // one of three pairs that cost 13,200 together
    [InlineData("13200", 3, "4400", 1, 2, "8800")] // the last two take exactly what is left
    [InlineData("10000", 3, "0", 0, 1, "3333.33")] // rounded to the paisa…
    [InlineData("10000", 3, "3333.33", 1, 1, "3333.33")]
    [InlineData("10000", 3, "6666.66", 2, 1, "3333.34")] // …and the last piece takes the remainder, so the total is exact
    public void The_value_of_returned_pieces_is_their_share_of_what_was_paid_and_never_more(string paid, int sold, string returnedAmount, int returned,
        int quantity, string expected)
    {
        Assert.Equal(D(expected), SaleReturnLine.Share(D(paid), sold, D(returnedAmount), returned, quantity));
    }

    private static decimal D(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(3, 0, 4)]
    [InlineData(3, 3, 1)]
    [InlineData(3, 1, 0)]
    public void More_pieces_than_were_sold_cannot_be_returned(int sold, int returned, int quantity)
    {
        Assert.Throws<DomainException>(() => SaleReturnLine.Share(1_000m, sold, 0m, returned, quantity));
    }

    [Fact]
    public void The_refund_and_the_exchange_credit_always_add_up_to_the_value_returned()
    {
        var saleReturn = NewReturn();
        saleReturn.AddLine(Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 4_500m, 686.44m, 2_500m, ReturnCondition.Resellable, "Size", Guid.CreateVersion7());
        saleReturn.AddLine(Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 3_000m, 0m, 1_000m, ReturnCondition.Damaged, "Worn", Guid.CreateVersion7());
        Assert.Equal((7_500m, 686.44m, true, false), (saleReturn.RefundTotal, saleReturn.TaxTotal, saleReturn.Lines[0].Restock, saleReturn.Lines[1].Restock));

        // New items worth 6,000 use 6,000; 1,500 is paid back.
        var cash = Guid.CreateVersion7();
        saleReturn.SetRefund(6_000m, RefundMethod.Cash, cash, null);
        Assert.Equal((6_000m, 1_500m, RefundMethod.Cash, (Guid?)cash), (saleReturn.ExchangeCredit, saleReturn.RefundPaid, saleReturn.RefundMethod, saleReturn.RefundPaymentMethodId));

        // All of it used by the new items: an exchange with nothing paid back.
        saleReturn.SetRefund(7_500m, RefundMethod.Cash, cash, null);
        Assert.Equal((0m, RefundMethod.Exchange, (Guid?)null), (saleReturn.RefundPaid, saleReturn.RefundMethod, saleReturn.RefundPaymentMethodId));

        Assert.Throws<DomainException>(() => saleReturn.SetRefund(7_500.01m, RefundMethod.Cash, cash, null)); // more than the value
        Assert.Throws<DomainException>(() => saleReturn.SetRefund(0m, RefundMethod.Cash, null, null)); // paid back, but how?
        Assert.Throws<DomainException>(() => saleReturn.SetRefund(0m, RefundMethod.Exchange, cash, null));

        // Customer credit needs the customer.
        saleReturn.SetRefund(0m, RefundMethod.StoreCredit, Guid.CreateVersion7(), null);
        Assert.Throws<DomainException>(() => saleReturn.Post("SR-000001", DateTime.UtcNow, null));
        saleReturn.SetCustomer(Guid.CreateVersion7());
        saleReturn.Post("SR-000001", DateTime.UtcNow, null);
        Assert.Throws<DomainException>(() => saleReturn.SetRefund(0m, RefundMethod.Cash, cash, null)); // posted: locked
    }

    [Fact]
    public void A_return_line_is_checked_when_it_is_added()
    {
        var saleReturn = NewReturn();
        var soldLine = Guid.CreateVersion7();
        Assert.Throws<DomainException>(() => saleReturn.AddLine(soldLine, Guid.CreateVersion7(), 1, 100m, 101m, 0m, ReturnCondition.Resellable, null, Guid.CreateVersion7()));
        Assert.Throws<DomainException>(() => saleReturn.AddLine(soldLine, Guid.CreateVersion7(), 0, 100m, 0m, 0m, ReturnCondition.Resellable, null, Guid.CreateVersion7()));
        Assert.Throws<DomainException>(() => saleReturn.AddLine(soldLine, Guid.CreateVersion7(), 1, 100m, 0m, 0m, (ReturnCondition)9, null, Guid.CreateVersion7()));
        saleReturn.AddLine(soldLine, Guid.CreateVersion7(), 1, 100m, 0m, 0m, ReturnCondition.Defective, "Sole came off", Guid.CreateVersion7());
        Assert.Throws<DomainException>(() => saleReturn.AddLine(soldLine, Guid.CreateVersion7(), 1, 100m, 0m, 0m, ReturnCondition.Resellable, null, Guid.CreateVersion7()));
        Assert.Throws<DomainException>(() => NewReturn().Post("SR-000002", DateTime.UtcNow, null)); // nothing returned
    }

    [Theory]
    [InlineData(null, null, "0", null)]
    [InlineData(7, 30, "5000", null)]
    [InlineData(-1, null, "0", "days")]
    [InlineData(null, 3651, "0", "days")]
    [InlineData(null, null, "-1", "refund limit")]
    [InlineData(null, null, "10.005", "refund limit")]
    public void The_return_policy_is_checked_before_it_is_saved(int? returnDays, int? exchangeDays, string limit, string? error)
    {
        var message = new ReturnPolicy(returnDays, exchangeDays, D(limit), true, null).Check();
        if (error is null)
        {
            Assert.Null(message);
        }
        else
        {
            Assert.Contains(error, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void No_return_period_is_assumed_by_default()
    {
        Assert.Equal((null, null, 0m, true, null), (ReturnPolicy.Default.ReturnDays, ReturnPolicy.Default.ExchangeDays, ReturnPolicy.Default.RefundApprovalLimit,
            ReturnPolicy.Default.MoneyRefunds, ReturnPolicy.Default.DamagedReturnsLocationId));
    }
}

using Apex.SolePOS.Application.Sales;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>What the cashier types at the till: discounts as amounts or percentages, and cash received.</summary>
public sealed class TillMathTests
{
    [Theory]
    [InlineData("", 4500, 0)]
    [InlineData("500", 4500, 500)]
    [InlineData(" 1,000 ", 4500, 1000)]
    [InlineData("10%", 4500, 450)]
    [InlineData("12.5 %", 3999, 499.88)]
    [InlineData("100%", 4500, 4500)]
    public void A_discount_is_an_amount_or_a_percentage_of_the_price(string text, decimal of, decimal expected)
    {
        Assert.Equal(expected, TillMath.Discount(text, of, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("101%")]
    [InlineData("5000")]
    [InlineData("10.555")]
    public void A_wrong_discount_is_refused_with_a_message(string text)
    {
        Assert.Null(TillMath.Discount(text, 4500, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("5000", "5000")]
    [InlineData("5,000.50", "5000.50")]
    [InlineData("x", null)]
    [InlineData("-1", null)]
    [InlineData("1.234", null)]
    public void Cash_received_is_read_as_an_amount(string text, string? expected)
    {
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), TillMath.Amount(text));
    }

    [Fact]
    public void Amounts_are_shown_in_rupees() => Assert.Equal("Rs 3,500", TillMath.Rs(3_500m));
}

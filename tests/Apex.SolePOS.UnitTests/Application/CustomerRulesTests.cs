using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>Phone numbers as people write them, the loyalty rules, and the points that go back with returned items.</summary>
public sealed class CustomerRulesTests
{
    [Theory]
    [InlineData("0300-1234567", "923001234567")]
    [InlineData("+92 300 1234567", "923001234567")]
    [InlineData("00923001234567", "923001234567")]
    [InlineData("3001234567", "923001234567")]
    [InlineData("+971 50 1234567", "971501234567")]
    [InlineData("081-2823456", null)] // a landline in Quetta
    [InlineData("0300-123456", null)] // a digit is missing
    [InlineData("", null)]
    [InlineData(null, null)]
    public void WhatsApp_gets_the_number_with_its_country_code_or_none(string? typed, string? expected) =>
        Assert.Equal(expected, PhoneNumbers.ForWhatsApp(typed));

    [Theory]
    [InlineData("0300-1234567")]
    [InlineData("+92 300 1234567")]
    [InlineData("0092 300 1234567")]
    [InlineData("3001234567")]
    public void One_number_is_recognised_in_every_spelling(string typed) => Assert.Equal("3001234567", PhoneNumbers.Core(typed));

    [Fact]
    public void The_prepared_message_survives_the_link()
    {
        var link = PhoneNumbers.WhatsAppLink("923001234567", "Rs 1,500 & thank you\nD House #1");
        Assert.Equal("https", link.Scheme);
        Assert.Equal("wa.me", link.Host);
        Assert.Equal("/923001234567", link.AbsolutePath);
        Assert.Equal("Rs 1,500 & thank you\nD House #1", Uri.UnescapeDataString(link.Query["?text=".Length..]));
    }

    [Fact]
    public void Loyalty_rules_start_switched_off_and_must_make_sense()
    {
        Assert.False(LoyaltySettings.Default.PointsEnabled);
        Assert.Null(LoyaltySettings.Default.Check());
        Assert.NotNull((LoyaltySettings.Default with { RupeesPerPoint = 0 }).Check());
        Assert.NotNull((LoyaltySettings.Default with { PointValue = 100 }).Check()); // worth as much as was spent
        Assert.NotNull((LoyaltySettings.Default with { MinimumRedeem = 0 }).Check());
        Assert.NotNull((LoyaltySettings.Default with { ExpiryMonths = 0 }).Check());
        Assert.NotNull((LoyaltySettings.Default with { VipDiscountPercent = 101 }).Check());
    }

    [Fact]
    public void Points_go_back_by_the_value_of_the_items_and_add_up_when_everything_is_returned()
    {
        var sale = new SalePoints(Used: 100, UsedValue: 200m, Earned: 31, SaleTotal: 3_000m, ReturnedBefore: 0m);
        var (first, firstValue) = sale.Back(1_000m);
        Assert.Equal(first * 2m, firstValue);
        var rest = sale with { ReturnedBefore = 1_000m };
        Assert.Equal(100, first + rest.Back(2_000m).Points);
        Assert.Equal(31, sale.TakenBack(1_000m) + rest.TakenBack(2_000m));
        Assert.Equal((0, 0m), SalePoints.None.Back(500m));
    }

    [Fact]
    public void The_customers_page_needs_its_permission()
    {
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Customers, p => p == Permissions.CustomersView));
        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Customers, p => p == Permissions.SalesCreate));
    }
}

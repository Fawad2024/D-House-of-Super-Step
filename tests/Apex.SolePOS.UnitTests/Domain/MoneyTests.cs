using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class MoneyTests
{
    [Theory]
    [InlineData("10.005", "10.01")]
    [InlineData("10.004", "10.00")]
    [InlineData("-10.005", "-10.01")]
    [InlineData("2.675", "2.68")]
    [InlineData("0", "0")]
    public void Round_uses_half_away_from_zero(string input, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            Money.Round(decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Decimal_arithmetic_is_exact_where_binary_floating_point_is_not()
    {
        Assert.Equal(0.3m, 0.1m + 0.2m);
    }

    [Fact]
    public void Allocate_parts_always_sum_to_the_rounded_total()
    {
        var parts = Money.Allocate(100m, [1m, 1m, 1m]);
        Assert.Equal(100m, parts.Sum());
        Assert.Equal([33.34m, 33.33m, 33.33m], parts);
    }

    [Fact]
    public void Allocate_is_proportional_to_weights()
    {
        var parts = Money.Allocate(1000m, [3000m, 1000m]);
        Assert.Equal([750m, 250m], parts);
    }

    [Fact]
    public void Allocate_handles_negative_totals()
    {
        var parts = Money.Allocate(-10m, [1m, 1m, 1m]);
        Assert.Equal(-10m, parts.Sum());
    }

    [Fact]
    public void Allocate_rejects_all_zero_weights()
    {
        Assert.Throws<ArgumentException>(() => Money.Allocate(10m, [0m, 0m]));
    }

    [Fact]
    public void Allocate_rejects_negative_weights()
    {
        Assert.Throws<ArgumentException>(() => Money.Allocate(10m, [1m, -1m]));
    }
}

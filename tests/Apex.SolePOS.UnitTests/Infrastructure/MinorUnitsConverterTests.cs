using Apex.SolePOS.Persistence.Conventions;

namespace Apex.SolePOS.UnitTests.Infrastructure;

/// <summary>Money on SQLite is stored as whole minor units; the conversion must be exact both ways.</summary>
public sealed class MinorUnitsConverterTests
{
    [Theory]
    [InlineData("0", 2, 0L)]
    [InlineData("0.01", 2, 1L)]
    [InlineData("1234.50", 2, 123_450L)]
    [InlineData("1234.5", 2, 123_450L)]
    [InlineData("-75.25", 2, -7_525L)]
    [InlineData("92233720368547758.07", 2, long.MaxValue)]
    [InlineData("12.3456", 4, 123_456L)]
    [InlineData("0.0001", 4, 1L)]
    public void Amounts_become_exact_minor_units_and_come_back_unchanged(string text, int scale, long minor)
    {
        var value = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(minor, MinorUnitsConverter.ToMinorUnits(value, scale));
        var back = MinorUnitsConverter.FromMinorUnits(minor, scale);
        Assert.Equal(value, back);
        Assert.Equal(scale, back.Scale); // 1234.5 reads back as 1234.50
    }

    [Theory]
    [InlineData("10.005", 2)]
    [InlineData("0.001", 2)]
    [InlineData("1.00001", 4)]
    [InlineData("92233720368547758.08", 2)]
    public void Amounts_that_cannot_be_stored_exactly_are_refused_not_rounded(string text, int scale)
    {
        var value = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Throws<InvalidOperationException>(() => MinorUnitsConverter.ToMinorUnits(value, scale));
    }

    [Fact]
    public void Many_small_amounts_add_up_exactly()
    {
        // 0.1 + 0.2 is not 0.3 in binary floating point; in minor units it is.
        var total = Enumerable.Repeat(0.10m, 1_000).Sum(v => MinorUnitsConverter.ToMinorUnits(v, 2));
        Assert.Equal(100.00m, MinorUnitsConverter.FromMinorUnits(total, 2));
        Assert.Equal(-1m, MinorUnitsConverter.FromMinorUnits(-100, 2));
        Assert.Equal(long.MinValue, MinorUnitsConverter.ToMinorUnits(MinorUnitsConverter.FromMinorUnits(long.MinValue, 2), 2));
    }
}

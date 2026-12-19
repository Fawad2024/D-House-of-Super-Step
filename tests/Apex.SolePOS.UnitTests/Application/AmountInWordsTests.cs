using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.UnitTests.Application;

public sealed class AmountInWordsTests
{
    [Theory]
    [InlineData(0, "Zero")]
    [InlineData(15, "Fifteen")]
    [InlineData(40, "Forty")]
    [InlineData(105, "One Hundred Five")]
    [InlineData(20_000, "Twenty Thousand")]
    [InlineData(1_25_430, "One Lakh Twenty Five Thousand Four Hundred Thirty")]
    [InlineData(3_00_00_000, "Three Crore")]
    public void Numbers_use_thousand_lakh_and_crore(long number, string expected) => Assert.Equal(expected, AmountInWords.Words(number));

    [Fact]
    public void Rupees_include_paisa_when_there_are_any()
    {
        Assert.Equal("Rupees Forty Thousand Five Hundred Only", AmountInWords.Rupees(40_500m));
        Assert.Equal("Rupees Ten Thousand Eighty Three and Thirty Three Paisa Only", AmountInWords.Rupees(10_083.33m));
    }
}

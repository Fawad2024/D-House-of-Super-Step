namespace Apex.SolePOS.Application.Common;

/// <summary>Rupee amounts in words for vouchers, in the Pakistani style (thousand, lakh, crore).</summary>
public static class AmountInWords
{
    private static readonly string[] Ones =
    [
        "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen",
        "Sixteen", "Seventeen", "Eighteen", "Nineteen",
    ];

    private static readonly string[] Tens = ["", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"];

    public static string Rupees(decimal amount)
    {
        amount = Math.Round(Math.Abs(amount), 2, MidpointRounding.AwayFromZero);
        var rupees = (long)decimal.Truncate(amount);
        var paisa = (int)((amount - rupees) * 100);
        var text = "Rupees " + Words(rupees);
        if (paisa > 0)
        {
            text += " and " + Words(paisa) + " Paisa";
        }

        return text + " Only";
    }

    public static string Words(long number)
    {
        if (number < 20)
        {
            return Ones[number];
        }

        if (number < 100)
        {
            return Tens[number / 10] + (number % 10 == 0 ? string.Empty : " " + Ones[number % 10]);
        }

        if (number < 1_000)
        {
            return Ones[number / 100] + " Hundred" + (number % 100 == 0 ? string.Empty : " " + Words(number % 100));
        }

        if (number < 1_00_000)
        {
            return Words(number / 1_000) + " Thousand" + (number % 1_000 == 0 ? string.Empty : " " + Words(number % 1_000));
        }

        if (number < 1_00_00_000)
        {
            return Words(number / 1_00_000) + " Lakh" + (number % 1_00_000 == 0 ? string.Empty : " " + Words(number % 1_00_000));
        }

        return Words(number / 1_00_00_000) + " Crore" + (number % 1_00_00_000 == 0 ? string.Empty : " " + Words(number % 1_00_00_000));
    }
}

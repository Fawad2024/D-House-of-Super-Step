namespace Apex.SolePOS.Application.Customers;

/// <summary>
/// Pakistani and foreign phone numbers as people type them: 0300-1234567, +92 300 1234567 and 00923001234567 are the
/// same number.
/// </summary>
public static class PhoneNumbers
{
    private const string Pakistan = "92";

    public static string Digits(string? text) => text is null ? string.Empty : new string([.. text.Where(char.IsAsciiDigit)]);

    /// <summary>The digits without the leading zero or the code of Pakistan, for comparing and searching.</summary>
    public static string Core(string? text)
    {
        var digits = Digits(text);
        if (digits.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }

        return digits.Length == 12 && digits.StartsWith(Pakistan, StringComparison.Ordinal) ? digits[2..]
            : digits.Length > 1 && digits[0] == '0' ? digits[1..]
            : digits;
    }

    /// <summary>The ways <paramref name="phone"/> can be stored (digits only).</summary>
    internal static List<string> SameAs(string phone) =>
        Core(phone) is { Length: > 0 } core ? [core, "0" + core, Pakistan + core, "00" + Pakistan + core, "00" + core] : [];

    /// <summary>The number with its country code as WhatsApp wants it; null when it is not a complete mobile number.</summary>
    public static string? ForWhatsApp(string? text)
    {
        var digits = Digits(text);
        if (digits.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }
        else if (digits.StartsWith("03", StringComparison.Ordinal) && digits.Length == 11)
        {
            digits = Pakistan + digits[1..];
        }
        else if (digits.StartsWith('3') && digits.Length == 10)
        {
            digits = Pakistan + digits;
        }

        if (digits.StartsWith(Pakistan, StringComparison.Ordinal))
        {
            return digits.Length == 12 && digits[2] == '3' ? digits : null;
        }

        return digits.Length is >= 11 and <= 15 && digits[0] != '0' ? digits : null;
    }

    /// <summary>Opens a WhatsApp chat with the text already typed. The person presses Send; the system cannot.</summary>
    public static Uri WhatsAppLink(string number, string text) => new($"https://wa.me/{Digits(number)}?text={Uri.EscapeDataString(text)}");
}

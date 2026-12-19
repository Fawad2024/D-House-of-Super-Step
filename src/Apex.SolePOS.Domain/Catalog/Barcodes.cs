using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Catalog;

public enum BarcodeKind
{
    /// <summary>EAN-13 (13 digits with a check digit), the usual retail barcode.</summary>
    Ean13 = 0,
    Ean8 = 1,

    /// <summary>UPC-A (12 digits with a check digit).</summary>
    UpcA = 2,

    /// <summary>Code 128: letters and digits, used for the shop's own labels.</summary>
    Code128 = 3,
}

public static class Barcodes
{
    public const int MaxLength = 48;

    /// <summary>Null when the value is valid for the kind, otherwise a message for the user.</summary>
    public static string? Check(string? value, BarcodeKind kind)
    {
        var code = value?.Trim() ?? string.Empty;
        return kind switch
        {
            BarcodeKind.Ean13 => CheckDigits(code, 13, "EAN-13"),
            BarcodeKind.Ean8 => CheckDigits(code, 8, "EAN-8"),
            BarcodeKind.UpcA => CheckDigits(code, 12, "UPC-A"),
            BarcodeKind.Code128 => code.Length is > 0 and <= MaxLength && code.All(c => c is >= ' ' and <= '~')
                ? null
                : $"A Code 128 barcode has 1-{MaxLength} letters, digits or symbols.",
            _ => "Choose a barcode type.",
        };
    }

    /// <summary>The GS1 check digit (EAN/UPC) for the given digits without their check digit.</summary>
    public static int CheckDigit(ReadOnlySpan<char> digitsWithoutCheck)
    {
        var sum = 0;
        for (var i = 0; i < digitsWithoutCheck.Length; i++)
        {
            var digit = digitsWithoutCheck[digitsWithoutCheck.Length - 1 - i] - '0';
            sum += i % 2 == 0 ? digit * 3 : digit;
        }

        return (10 - (sum % 10)) % 10;
    }

    /// <summary>
    /// The likely kind of a scanned or typed manufacturer barcode: 13, 12 or 8 digits are EAN-13, UPC-A or EAN-8
    /// (their check digit is verified by <see cref="Check"/>); anything else is Code 128.
    /// </summary>
    public static BarcodeKind Detect(string? value)
    {
        var code = value?.Trim() ?? string.Empty;
        if (code.Length > 0 && code.All(char.IsAsciiDigit))
        {
            return code.Length switch
            {
                13 => BarcodeKind.Ean13,
                12 => BarcodeKind.UpcA,
                8 => BarcodeKind.Ean8,
                _ => BarcodeKind.Code128,
            };
        }

        return BarcodeKind.Code128;
    }

    public static string Parse(string? value, BarcodeKind kind) =>
        Check(value, kind) is { } error ? throw new DomainException(error) : value!.Trim();

    private static string? CheckDigits(string code, int length, string name)
    {
        if (code.Length != length || !code.All(char.IsAsciiDigit))
        {
            return $"An {name} barcode has exactly {length} digits.";
        }

        return CheckDigit(code.AsSpan(0, length - 1)) == code[^1] - '0' ? null : $"The last digit of this {name} barcode is wrong. Check the number.";
    }
}

/// <summary>
/// Builds the internal SKU of a variant from the article number and the colour and size codes, for example
/// B-2081-BLK-42. Only A–Z, 0–9 and "-" are used. The SKU is unique in the database; when a generated SKU is already
/// taken, a suffix (-2, -3…) is added by <see cref="WithSuffix"/>.
/// </summary>
public static class Sku
{
    public const int MaxLength = 40;

    public static string Create(string normalizedArticleNumber, string? colourCode, string? sizeCode, string? widthCode = null)
    {
        var tail = string.Join('-', new[] { colourCode, sizeCode, widthCode }.Select(Clean).Where(p => p.Length > 0));
        var article = Clean(normalizedArticleNumber);
        if (article.Length == 0)
        {
            throw new DomainException("A SKU needs an article number.");
        }

        var room = MaxLength - 4 - (tail.Length == 0 ? 0 : tail.Length + 1); // keep room for a "-NNN" suffix
        if (room < 1)
        {
            throw new DomainException("The colour and size codes are too long to build a SKU.");
        }

        article = article.Length > room ? article[..room].TrimEnd('-') : article;
        return tail.Length == 0 ? article : $"{article}-{tail}";
    }

    public static string WithSuffix(string sku, int attempt) => attempt <= 1 ? sku : $"{sku}-{attempt}";

    private static string Clean(string? part)
    {
        var chars = (part ?? string.Empty).ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        var text = new string(chars);
        while (text.Contains("--", StringComparison.Ordinal))
        {
            text = text.Replace("--", "-", StringComparison.Ordinal);
        }

        return text.Trim('-');
    }
}

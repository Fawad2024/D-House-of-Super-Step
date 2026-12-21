using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Catalog;

/// <summary>
/// The bars of a printed barcode: one entry per module (true = black bar), without the quiet zones, which are given
/// in modules on each side. Printing draws each module as a whole number of printer dots.
/// </summary>
public sealed record BarcodeSymbol(BarcodeKind Kind, string Value, IReadOnlyList<bool> Modules, int QuietLeft, int QuietRight)
{
    /// <summary>The width in modules including both quiet zones.</summary>
    public int TotalModules => Modules.Count + QuietLeft + QuietRight;
}

/// <summary>
/// Machine-readable symbols for labels: EAN-13, EAN-8 and UPC-A for manufacturers' barcodes exactly as entered, and
/// Code 128 for the shop's own codes. Nothing here makes up a manufacturer's number: the value is printed as stored.
/// </summary>
public static class BarcodeSymbols
{
    // EAN/UPC digit patterns, 7 modules each: L (odd parity), G (even parity) and R (right half).
    private static readonly string[] L = ["0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011"];
    private static readonly string[] G = ["0100111", "0110011", "0011011", "0100001", "0011101", "0111001", "0000101", "0010001", "0001001", "0010111"];
    private static readonly string[] R = ["1110010", "1100110", "1101100", "1000010", "1011100", "1001110", "1010000", "1000100", "1001000", "1110100"];

    /// <summary>Which of the six left digits of an EAN-13 use G patterns, chosen by the first digit.</summary>
    private static readonly string[] Parity = ["LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL"];

    public static BarcodeSymbol Create(string value, BarcodeKind kind)
    {
        var code = Barcodes.Parse(value, kind);
        return kind switch
        {
            BarcodeKind.Ean13 => new(kind, code, Ean13(code), 11, 7),
            BarcodeKind.UpcA => new(kind, code, Ean13("0" + code), 9, 9), // UPC-A is an EAN-13 starting with 0
            BarcodeKind.Ean8 => new(kind, code, Ean8(code), 7, 7),
            BarcodeKind.Code128 => new(kind, code, FromWidths(Code128.EncodeCompact(code)), 10, 10),
            _ => throw new DomainException("Choose a barcode type."),
        };
    }

    private static List<bool> Ean13(string digits)
    {
        var modules = new List<bool>(95);
        Add(modules, "101");
        var parity = Parity[digits[0] - '0'];
        for (var i = 1; i <= 6; i++)
        {
            Add(modules, (parity[i - 1] == 'L' ? L : G)[digits[i] - '0']);
        }

        Add(modules, "01010");
        for (var i = 7; i <= 12; i++)
        {
            Add(modules, R[digits[i] - '0']);
        }

        Add(modules, "101");
        return modules;
    }

    private static List<bool> Ean8(string digits)
    {
        var modules = new List<bool>(67);
        Add(modules, "101");
        for (var i = 0; i < 4; i++)
        {
            Add(modules, L[digits[i] - '0']);
        }

        Add(modules, "01010");
        for (var i = 4; i < 8; i++)
        {
            Add(modules, R[digits[i] - '0']);
        }

        Add(modules, "101");
        return modules;
    }

    private static List<bool> FromWidths(IReadOnlyList<int> widths)
    {
        var modules = new List<bool>();
        for (var i = 0; i < widths.Count; i++)
        {
            modules.AddRange(Enumerable.Repeat(i % 2 == 0, widths[i]));
        }

        return modules;
    }

    private static void Add(List<bool> modules, string pattern) => modules.AddRange(pattern.Select(c => c == '1'));
}

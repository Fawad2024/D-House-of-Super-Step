using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Catalog;

/// <summary>
/// Code 128 (code set B) symbols for the shop's own labels: printable ASCII, with the modulo-103 check symbol.
/// <see cref="Encode"/> returns the widths of the bars and spaces (bar first) in modules, without quiet zones.
/// </summary>
public static class Code128
{
    public const int StartB = 104;
    public const int Stop = 106;

    /// <summary>Bar/space widths of the 107 symbols (each 11 modules; the stop symbol 13).</summary>
    private static readonly string[] Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    public static int SymbolCount => Patterns.Length;

    public static string PatternOf(int symbol) => Patterns[symbol];

    /// <summary>The symbol values: start B, the data, the check symbol and stop.</summary>
    public static IReadOnlyList<int> Symbols(string value)
    {
        var text = Barcodes.Parse(value, BarcodeKind.Code128);
        var symbols = new List<int>(text.Length + 3) { StartB };
        var sum = StartB;
        for (var i = 0; i < text.Length; i++)
        {
            var symbol = text[i] - 32;
            symbols.Add(symbol);
            sum += symbol * (i + 1);
        }

        symbols.Add(sum % 103);
        symbols.Add(Stop);
        return symbols;
    }

    public const int StartC = 105;
    public const int CodeB = 100;
    public const int CodeC = 99;

    /// <summary>Widths in modules of alternating bars and spaces, starting and ending with a bar.</summary>
    public static IReadOnlyList<int> Encode(string value) => Widths(Symbols(value));

    /// <summary>
    /// The shortest usual encoding for labels: runs of digits go two to a symbol (code set C), everything else in code
    /// set B. A scanner reads exactly the same text as from <see cref="Encode"/>; the bars are only narrower.
    /// </summary>
    public static IReadOnlyList<int> EncodeCompact(string value) => Widths(SymbolsCompact(value));

    /// <summary>The symbol values of <see cref="EncodeCompact"/>: start, data with code set changes, check symbol and stop.</summary>
    public static IReadOnlyList<int> SymbolsCompact(string value)
    {
        var text = Barcodes.Parse(value, BarcodeKind.Code128);
        var symbols = new List<int>(text.Length + 4);
        var inC = DigitRun(text, 0) is var first && (first == text.Length ? first >= 2 && first % 2 == 0 : first >= 4);
        symbols.Add(inC ? StartC : StartB);
        var i = 0;
        while (i < text.Length)
        {
            var run = DigitRun(text, i);
            if (inC)
            {
                if (run >= 2)
                {
                    symbols.Add(((text[i] - '0') * 10) + (text[i + 1] - '0'));
                    i += 2;
                    continue;
                }

                symbols.Add(CodeB);
                inC = false;
            }

            // In code set B: change to C for an even number of digits worth it (at least 4 at the end, 6 in between).
            var atEnd = i + run == text.Length;
            if (run >= (atEnd ? 4 : 6))
            {
                if (run % 2 == 1)
                {
                    symbols.Add(text[i] - 32);
                    i++;
                }

                symbols.Add(CodeC);
                inC = true;
                continue;
            }

            symbols.Add(text[i] - 32);
            i++;
        }

        var sum = symbols[0];
        for (var position = 1; position < symbols.Count; position++)
        {
            sum += symbols[position] * position;
        }

        symbols.Add(sum % 103);
        symbols.Add(Stop);
        return symbols;
    }

    private static int DigitRun(string text, int from)
    {
        var end = from;
        while (end < text.Length && char.IsAsciiDigit(text[end]))
        {
            end++;
        }

        return end - from;
    }

    private static List<int> Widths(IReadOnlyList<int> symbols)
    {
        var widths = new List<int>();
        foreach (var symbol in symbols)
        {
            widths.AddRange(Patterns[symbol].Select(c => c - '0'));
        }

        return widths.Count % 2 == 1 ? widths : throw new DomainException("Internal barcode error.");
    }
}

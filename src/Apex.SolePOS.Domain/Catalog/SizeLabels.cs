using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Catalog;

/// <summary>
/// Reading and writing shoe sizes. Sizes are text, never whole numbers only: "37.5", "7½", "10K", "XL" and
/// "Free Size" are all valid. Half sizes are written with a decimal point ("7½", "7 1/2" and "7,5" become "7.5").
/// </summary>
public static class SizeLabels
{
    public const string FreeSize = "Free Size";
    public const string FreeSizeCode = "FS";
    public const int MaxSizesPerEntry = 60;

    /// <summary>The usual name of each size system (also the name of its size group).</summary>
    public static string SystemName(SizeSystem system) => system switch
    {
        SizeSystem.EU => "EU",
        SizeSystem.UK => "UK",
        SizeSystem.US => "US",
        SizeSystem.Kids => "Kids",
        SizeSystem.Custom => "Custom",
        SizeSystem.FreeSize => FreeSize,
        _ => system.ToString(),
    };

    /// <summary>The display form of one size, or throws <see cref="DomainException"/> when it cannot be a size.</summary>
    public static string Normalize(string? text)
    {
        var value = Collapse(ExpandHalves(text ?? string.Empty));
        if (value.Length == 0)
        {
            throw new DomainException("Enter a size.");
        }

        if (string.Equals(value, FreeSize, StringComparison.OrdinalIgnoreCase) || string.Equals(value, "free", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, FreeSizeCode, StringComparison.OrdinalIgnoreCase))
        {
            return FreeSize;
        }

        if (TryNumber(value, out var number))
        {
            return Format(number);
        }

        if (value.Length > Size.LabelMaxLength || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '/' or ' ' or '-' or '+'))
        {
            throw new DomainException($"'{value}' is not a size. Use numbers such as 37 or 7.5, or short labels such as S, XL or 10K.");
        }

        return value.ToUpperInvariant();
    }

    /// <summary>
    /// Reads a list of sizes typed by a person: "36, 37, 38", "36 37 38", ranges "36-41" (whole sizes) and, with
    /// <paramref name="halfSizes"/>, "36-41" also adds 36.5, 37.5… Duplicates are removed; the order typed is kept.
    /// </summary>
    public static IReadOnlyList<string> ParseList(string? text, bool halfSizes = false)
    {
        var tokens = ExpandHalves(text ?? string.Empty)
            .Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sizes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in tokens)
        {
            foreach (var size in Expand(token, halfSizes))
            {
                if (seen.Add(size))
                {
                    sizes.Add(size);
                }

                if (sizes.Count > MaxSizesPerEntry)
                {
                    throw new DomainException($"Enter at most {MaxSizesPerEntry} sizes at a time.");
                }
            }
        }

        return sizes;
    }

    /// <summary>The numeric value of a size such as "37.5", or null for labels such as "XL".</summary>
    public static decimal? NumericValue(string? label) => TryNumber(label ?? string.Empty, out var value) ? value : null;

    /// <summary>Short code used in SKUs: "36" → "36", "37.5" → "37H", "Free Size" → "FS", "10 K" → "10K".</summary>
    public static string Code(string label)
    {
        if (label == FreeSize)
        {
            return FreeSizeCode;
        }

        if (TryNumber(label, out var number))
        {
            var whole = decimal.Truncate(number);
            var fraction = number - whole;
            var wholeText = whole.ToString(CultureInfo.InvariantCulture);
            return fraction == 0 ? wholeText : fraction == 0.5m ? wholeText + "H" : Format(number).Replace('.', 'P');
        }

        var code = new string(label.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        return code.Length == 0 ? throw new DomainException($"'{label}' has no letters or digits to use in a SKU.")
            : code.Length > Size.CodeMaxLength ? code[..Size.CodeMaxLength] : code;
    }

    /// <summary>Sort position: numeric sizes by value (36 before 36.5 before 37), labels after them in the order added.</summary>
    public static int SortOrder(string label, int positionIfNotNumeric) =>
        TryNumber(label, out var number) && number < 10_000 ? (int)decimal.Round(number * 100) : 1_000_000 + positionIfNotNumeric;

    private static IEnumerable<string> Expand(string token, bool halfSizes)
    {
        var dash = token.IndexOf('-', 1);
        if (dash > 0 && TryNumber(token[..dash], out var from) && TryNumber(token[(dash + 1)..], out var to))
        {
            if (to < from)
            {
                throw new DomainException($"The size range {token} goes backwards. Write the smaller size first, e.g. 36-41.");
            }

            var step = halfSizes || from % 1 != 0 || to % 1 != 0 ? 0.5m : 1m;
            if ((to - from) / step >= MaxSizesPerEntry)
            {
                throw new DomainException($"The size range {token} is too long.");
            }

            for (var size = from; size <= to; size += step)
            {
                yield return Format(size);
            }

            yield break;
        }

        yield return Normalize(token);
    }

    private static bool TryNumber(string text, out decimal value)
    {
        var cleaned = text.Trim().Replace(',', '.');
        return decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && value > 0 && value < 100_000 && decimal.Round(value, 2) == value;
    }

    private static string Format(decimal number) => number.ToString("0.##", CultureInfo.InvariantCulture);

    private static string ExpandHalves(string text)
    {
        var value = text.Replace(" 1/2", ".5", StringComparison.Ordinal).Replace("1/2", ".5", StringComparison.Ordinal)
            .Replace(" ½", ".5", StringComparison.Ordinal).Replace("½", ".5", StringComparison.Ordinal)
            .Replace('–', '-').Replace('—', '-');
        value = Regex.Replace(value, @"free\s*size", FreeSizeCode, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return Regex.Replace(value, @"\s*-\s*", "-", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    private static string Collapse(string text)
    {
        var builder = new StringBuilder();
        foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            builder.Append(builder.Length == 0 ? string.Empty : " ").Append(part);
        }

        return builder.ToString();
    }
}

/// <summary>Short colour codes for SKUs (Black → BLK, Beige → BEI).</summary>
public static class ColourCodes
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Black"] = "BLK", ["White"] = "WHT", ["Off White"] = "OWT", ["Brown"] = "BRN", ["Dark Brown"] = "DBR", ["Tan"] = "TAN",
        ["Beige"] = "BEI", ["Cream"] = "CRM", ["Camel"] = "CML", ["Maroon"] = "MRN", ["Navy"] = "NVY", ["Navy Blue"] = "NVY",
        ["Blue"] = "BLU", ["Grey"] = "GRY", ["Gray"] = "GRY", ["Silver"] = "SLV", ["Gold"] = "GLD", ["Golden"] = "GLD",
        ["Red"] = "RED", ["Green"] = "GRN", ["Olive"] = "OLV", ["Pink"] = "PNK", ["Peach"] = "PCH", ["Purple"] = "PRP",
        ["Mustard"] = "MST", ["Skin"] = "SKN", ["Nude"] = "NUD", ["Copper"] = "CPR", ["Bronze"] = "BRZ", ["Orange"] = "ORG",
        ["Yellow"] = "YLW", ["Multi"] = "MLT", ["Multicolour"] = "MLT", ["Multicolor"] = "MLT", ["Khaki"] = "KHK", ["Coffee"] = "COF",
    };

    /// <summary>A suggested code; the caller makes it unique (BLK, BLK2…).</summary>
    public static string Suggest(string colourName)
    {
        var name = string.Join(' ', (colourName ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (Known.TryGetValue(name, out var code))
        {
            return code;
        }

        var words = name.Split(' ').Select(w => new string(w.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant()).Where(w => w.Length > 0).ToList();
        if (words.Count == 0)
        {
            throw new DomainException("A colour name needs letters or digits.");
        }

        var text = words.Count == 1 ? words[0] : string.Concat(words.Take(words.Count - 1).Select(w => w[0])) + words[^1];
        return text.Length > 3 ? text[..3] : text;
    }
}

/// <summary>The categories a new shop starts with (reference data; the owner can rename, add and switch them off).</summary>
public static class DefaultCategories
{
    public static IReadOnlyList<string> Names { get; } =
    [
        "Ladies Shoes", "Ladies Heels", "Ladies Sandals", "Ladies Slippers", "Ladies Boots", "Pumps", "Flats", "Sneakers",
        "Casual Shoes", "Formal Shoes", "Men's Shoes", "Men's Boots", "Kids' Shoes", "School Shoes", "Sports Shoes", "Accessories",
    ];

    /// <summary>The default category whose cost of sales is kept apart from footwear.</summary>
    public const string Accessories = "Accessories";
}

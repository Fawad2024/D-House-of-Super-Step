using System.Text;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Catalog;

/// <summary>
/// Rules for the shop's article numbers (the reference printed on the box and the shelf).
/// <list type="bullet">
/// <item>Always text, never a number: "00125" keeps its leading zeros and is a different article from "125".</item>
/// <item>Letters, digits and the separators <c>- / . _</c> and spaces are allowed: 00125, 1056, B-2081, LAD-001.</item>
/// <item>The display form is kept as typed (only surrounding spaces are removed and inner runs of spaces collapsed).</item>
/// <item>Duplicates are found on the normalized form: upper case, spaces removed and dash variants (–, —) turned into
/// "-". So "lad-001", "LAD-001" and "LAD –001" are the same article; "B-2081" and "B2081" are not.</item>
/// </list>
/// The internal database id is separate; changing the article number never breaks history.
/// </summary>
public static class ArticleNumber
{
    public const int MaxLength = 30;

    /// <summary>Null when the value is acceptable, otherwise a message for the user.</summary>
    public static string? Check(string? value)
    {
        var display = Display(value);
        if (display.Length == 0)
        {
            return "Enter the article number.";
        }

        if (display.Length > MaxLength)
        {
            return $"The article number must be at most {MaxLength} characters.";
        }

        foreach (var c in display)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '/' or '.' or '_' or ' ') && !IsDash(c))
            {
                return "Use only letters, digits, spaces and - / . _ in the article number.";
            }
        }

        return display.Any(char.IsAsciiLetterOrDigit) ? null : "The article number must contain a letter or a digit.";
    }

    /// <summary>The form shown to people: trimmed, inner runs of white space collapsed, otherwise exactly as typed.</summary>
    public static string Display(string? value)
    {
        var builder = new StringBuilder();
        var space = false;
        foreach (var c in (value ?? string.Empty).Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>The form used for uniqueness and searching.</summary>
    public static string Normalize(string? value)
    {
        var builder = new StringBuilder();
        foreach (var c in value ?? string.Empty)
        {
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            builder.Append(IsDash(c) ? '-' : char.ToUpperInvariant(c));
        }

        return builder.ToString();
    }

    /// <summary>Validates and returns (display, normalized), or throws <see cref="DomainException"/>.</summary>
    public static (string Display, string Normalized) Parse(string? value) =>
        Check(value) is { } error ? throw new DomainException(error) : (Display(value), Normalize(value));

    private static bool IsDash(char c) => c is '‐' or '‑' or '‒' or '–' or '—' or '―' or '−';
}

using System.Text.RegularExpressions;

namespace Apex.SolePOS.Application.Support;

/// <summary>
/// Takes private details out of free text before it goes into the support log: secrets, everything in quotation marks
/// (names, paths and typed values are quoted in error messages), e-mail addresses, telephone, CNIC, tax and account
/// numbers, user folders and server names. When unsure it removes too much rather than too little.
/// </summary>
public static partial class SupportRedactor
{
    public const string Removed = "[removed]";

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        // The names of database constraints are ours, not the shop's, and they say what went wrong: kept.
        var constraint = Constraint().Match(text);
        var result = Secret().Replace(text, "$1=" + Removed);
        result = Bearer().Replace(result, "Bearer " + Removed);
        result = UrlUser().Replace(result, "$1" + Removed + "@");
        result = Quoted().Replace(result, Removed);
        result = Email().Replace(result, Removed);
        result = NetworkFolder().Replace(result, @"\\" + Removed);
        result = UserFolder().Replace(result, "$1" + Removed);
        result = Iban().Replace(result, Removed);
        result = LongNumber().Replace(result, Removed);
        return constraint.Success ? result + " (" + constraint.Value + ")" : result;
    }

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|pin|secret|token|api[_-]?key|recovery key)\b\s*[=:]\s*(""[^""]*""|'[^']*'|[^\s;,]+)", RegexOptions.CultureInvariant)]
    private static partial Regex Secret();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.CultureInvariant)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"(?i)(\b[a-z]+://)[^\s/@]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UrlUser();

    [GeneratedRegex(@"""[^""]*""|'[^']*'|“[^”]*”|‘[^’]*’|«[^»]*»", RegexOptions.CultureInvariant)]
    private static partial Regex Quoted();

    [GeneratedRegex(@"[\p{L}\p{N}._%+\-]+@[\p{L}\p{N}.\-]+\.\p{L}{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"\\\\[^\\\s]+", RegexOptions.CultureInvariant)]
    private static partial Regex NetworkFolder();

    [GeneratedRegex(@"(?i)(\\Users\\)[^\\\r\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex UserFolder();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}[ ]?[A-Z]{4}(?:[ ]?\d{4}){4}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Iban();

    // Seven or more digits, also with spaces, dashes or dots between them: phones, CNIC, NTN, STRN, cards, accounts.
    [GeneratedRegex(@"\+?\(?\d(?:[\s\-.()]?\d){6,}", RegexOptions.CultureInvariant)]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"(?:UNIQUE|CHECK|FOREIGN KEY|NOT NULL) constraint failed(?:: [A-Za-z_]+(?:\.[A-Za-z_]+)?(?:, [A-Za-z_]+\.[A-Za-z_]+)*)?", RegexOptions.CultureInvariant)]
    private static partial Regex Constraint();
}

using System.Security.Cryptography;
using System.Text;

namespace Apex.SolePOS.Application.Security;

/// <summary>
/// The owner recovery key: 25 random characters (125 bits) from the Crockford base-32 alphabet, shown once to the
/// owner and stored only as a hash. It is the owner's own key, not a developer master password: nobody else, including
/// the developer, can create or recover it. Grouped as XXXXX-XXXXX-XXXXX-XXXXX-XXXXX for writing down.
/// </summary>
public static class RecoveryKey
{
    public const int Length = 25;
    private const int GroupSize = 5;

    /// <summary>No I, L, O or U, so the key cannot be misread.</summary>
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string Generate()
    {
        var builder = new StringBuilder(Length + (Length / GroupSize));
        for (var i = 0; i < Length; i++)
        {
            if (i > 0 && i % GroupSize == 0)
            {
                builder.Append('-');
            }

            builder.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        }

        return builder.ToString();
    }

    /// <summary>
    /// The form that is hashed and compared: upper case without spaces or dashes; O is read as 0 and I or L as 1,
    /// as in Crockford base 32. Returns null when the input cannot be a recovery key.
    /// </summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var builder = new StringBuilder(Length);
        foreach (var c in input.ToUpperInvariant())
        {
            switch (c)
            {
                case ' ' or '-' or '\t':
                    continue;
                case 'O':
                    builder.Append('0');
                    break;
                case 'I' or 'L':
                    builder.Append('1');
                    break;
                default:
                    if (!Alphabet.Contains(c, StringComparison.Ordinal))
                    {
                        return null;
                    }

                    builder.Append(c);
                    break;
            }
        }

        return builder.Length == Length ? builder.ToString() : null;
    }
}

using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Application.Security;

public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    public static string Requirements =>
        $"At least {MinLength} characters, containing at least one letter and one digit, and different from the username.";

    /// <summary>Returns null when the password is acceptable, otherwise a message for the user.</summary>
    public static string? Check(string? password, string? username)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
        {
            return $"Password must be at least {MinLength} characters long.";
        }

        if (password.Length > MaxLength)
        {
            return $"Password must be at most {MaxLength} characters long.";
        }

        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
        {
            return "Password must contain at least one letter and one digit.";
        }

        if (!string.IsNullOrWhiteSpace(username) && string.Equals(password.Trim(), username.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return "Password must be different from the username.";
        }

        return null;
    }

    public static void Validate(string? password, string? username)
    {
        if (Check(password, username) is { } error)
        {
            throw new AppValidationException(error);
        }
    }
}

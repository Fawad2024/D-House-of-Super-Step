using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.Application.Security;

/// <summary>
/// Rules for the optional sign-in PIN. A PIN is weaker than a password, so it is only allowed when an administrator
/// has turned PIN sign-in on, only for roles that cannot manage users or settings, and it always goes together with
/// the username. Failed PIN attempts count towards the same lockout as passwords.
/// </summary>
public static class PinPolicy
{
    public const int Length = 6;

    public static string Requirements => $"Exactly {Length} digits. Avoid easy PINs such as 111111 or 123456.";

    /// <summary>Null when the PIN is acceptable, otherwise a message for the user.</summary>
    public static string? Check(string? pin)
    {
        if (pin is null || pin.Length != Length || !pin.All(char.IsAsciiDigit))
        {
            return $"The PIN must be exactly {Length} digits.";
        }

        var allSame = pin.All(c => c == pin[0]);
        var ascending = Enumerable.Range(1, Length - 1).All(i => pin[i] - pin[i - 1] == 1);
        var descending = Enumerable.Range(1, Length - 1).All(i => pin[i - 1] - pin[i] == 1);
        return allSame || ascending || descending ? "This PIN is too easy to guess. Choose another one." : null;
    }

    /// <summary>Administrator-level roles (users, roles, permissions, settings or restore) must always use their password.</summary>
    public static bool IsAllowedFor(IReadOnlySet<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return !permissions.Overlaps(Permissions.Administrative);
    }
}

using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Application.Security;

/// <summary>
/// Session and screen-lock settings an administrator can change (stored in AppSettings), plus the fixed limits that
/// protect sign-in.
/// </summary>
public sealed record SecurityPolicy(int AutoLockMinutes, int SessionHours)
{
    public const int DefaultAutoLockMinutes = 5;
    public const int MinAutoLockMinutes = 1;
    public const int MaxAutoLockMinutes = 120;
    public const int DefaultSessionHours = 12;
    public const int MinSessionHours = 1;
    public const int MaxSessionHours = 24;

    /// <summary>Failed sign-in attempts from one computer (any usernames) that pause sign-in there.</summary>
    public const int MachineFailureLimit = 10;

    /// <summary>The window in which <see cref="MachineFailureLimit"/> failures are counted, and the length of the pause.</summary>
    public static readonly TimeSpan MachineFailureWindow = TimeSpan.FromMinutes(10);

    /// <summary>An API session ends when it has not been used for this long.</summary>
    public static readonly TimeSpan ApiIdleTimeout = TimeSpan.FromMinutes(30);

    public static SecurityPolicy Default { get; } = new(DefaultAutoLockMinutes, DefaultSessionHours);

    public TimeSpan AutoLockAfter => TimeSpan.FromMinutes(AutoLockMinutes);
    public TimeSpan SessionLifetime => TimeSpan.FromHours(SessionHours);

    /// <summary>Null when the settings are valid, otherwise a message for the user.</summary>
    public string? Check() =>
        AutoLockMinutes is < MinAutoLockMinutes or > MaxAutoLockMinutes
            ? $"Lock the screen after {MinAutoLockMinutes} to {MaxAutoLockMinutes} minutes without use."
            : SessionHours is < MinSessionHours or > MaxSessionHours
                ? $"End sessions after {MinSessionHours} to {MaxSessionHours} hours."
                : null;

    internal static async Task<SecurityPolicy> ReadAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var values = await AppSettingsStore.ReadAsync(db, [AppSettingKeys.AutoLockMinutes, AppSettingKeys.SessionHours], cancellationToken);
        return new SecurityPolicy(
            ReadInt(values, AppSettingKeys.AutoLockMinutes, DefaultAutoLockMinutes, MinAutoLockMinutes, MaxAutoLockMinutes),
            ReadInt(values, AppSettingKeys.SessionHours, DefaultSessionHours, MinSessionHours, MaxSessionHours));
    }

    internal async Task WriteAsync(IAppDbContext db, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.AutoLockMinutes, AutoLockMinutes.ToString(CultureInfo.InvariantCulture), nowUtc, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.SessionHours, SessionHours.ToString(CultureInfo.InvariantCulture), nowUtc, cancellationToken);
    }

    private static int ReadInt(IReadOnlyDictionary<string, string> values, string key, int fallback, int min, int max) =>
        values.TryGetValue(key, out var raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) &&
        value >= min && value <= max
            ? value
            : fallback;
}

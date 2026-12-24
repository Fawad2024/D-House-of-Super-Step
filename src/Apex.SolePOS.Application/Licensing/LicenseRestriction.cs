using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.SystemData;

namespace Apex.SolePOS.Application.Licensing;

/// <summary>
/// The read-only rule of an expired licence, applied by the database context to every save (so it holds for every
/// screen and for counters working through a shop server). From <see cref="ReadOnlyFromUtc"/> on, only the records
/// that signing in, sessions, the audit log, settings, backups, printing and the licence itself need may be written;
/// every business record stays exactly as it is and can still be viewed, printed, exported and backed up. Nothing is
/// ever deleted or locked because of the licence.
/// </summary>
public sealed class LicenseRestriction
{
    private static readonly HashSet<Type> AlwaysAllowed =
    [
        typeof(User), typeof(UserSession), typeof(LoginHistory), typeof(AuditLogEntry), typeof(AppSetting), typeof(BackupHistory),
        typeof(License), typeof(Notification), typeof(Terminal), typeof(PrintHistory),
    ];

    private volatile Snapshot _current = new(null, string.Empty);

    /// <summary>When saving business records stops (null: never).</summary>
    public DateTime? ReadOnlyFromUtc => _current.FromUtc;

    public string Message => _current.Message;

    public void Set(DateTime? readOnlyFromUtc, string message) => _current = new Snapshot(readOnlyFromUtc, message);

    public bool IsReadOnly(DateTime nowUtc) => _current.FromUtc is { } from && nowUtc >= from;

    /// <summary>Whether a record of this type may still be saved while read-only.</summary>
    public static bool IsAllowed(Type entityType) => AlwaysAllowed.Contains(entityType);

    private sealed record Snapshot(DateTime? FromUtc, string Message);
}

using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;

namespace Apex.SolePOS.Application.Common;

internal static class AuditTrail
{
    /// <summary>Adds an audit entry to the unit of work; it is saved together with the change it describes.</summary>
    public static void Record(IAppDbContext db, DateTime nowUtc, Guid? userId, string? username, string action,
        string? entityType = null, string? entityId = null, string? details = null) =>
        db.AuditLogs.Add(new AuditLogEntry(nowUtc, userId, username, action, entityType, entityId, details, Environment.MachineName));

    public static void Record(IAppDbContext db, DateTime nowUtc, AuthenticatedUser? user, string action,
        string? entityType = null, string? entityId = null, string? details = null) =>
        Record(db, nowUtc, user?.UserId, user?.Username, action, entityType, entityId, details);
}

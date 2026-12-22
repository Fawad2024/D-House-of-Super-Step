using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;

namespace Apex.SolePOS.Application.Common;

internal static class AuditTrail
{
    /// <summary>
    /// Adds an audit entry to the unit of work; it is saved together with the change it describes. Add old and new
    /// values, a reason or the approving manager with <see cref="AuditLogEntry.With"/>; branch and counter are added
    /// when it is saved.
    /// </summary>
    public static AuditLogEntry Record(IAppDbContext db, DateTime nowUtc, Guid? userId, string? username, string action,
        string? entityType = null, string? entityId = null, string? details = null)
    {
        var entry = new AuditLogEntry(nowUtc, userId, username, action, entityType, entityId, details, Environment.MachineName);
        db.AuditLogs.Add(entry);
        return entry;
    }

    public static AuditLogEntry Record(IAppDbContext db, DateTime nowUtc, AuthenticatedUser? user, string action,
        string? entityType = null, string? entityId = null, string? details = null) =>
        Record(db, nowUtc, user?.UserId, user?.Username, action, entityType, entityId, details);
}

/// <summary>
/// Old and new values for the audit log: a small JSON object of plain names and display values. Only values that
/// matter for the change go in; never passwords, PINs, keys or tokens.
/// </summary>
internal static class AuditValues
{
    /// <summary>Names whose values are purchase costs: the audit log hides them from people who may not see costs.</summary>
    public const string CostPrefix = "Cost";

    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string? Of(params (string Name, object? Value)[] values)
    {
        var kept = values.Where(v => v.Value is not null).ToDictionary(v => v.Name, v => Text(v.Value));
        return kept.Count == 0 ? null : JsonSerializer.Serialize(kept, Options);
    }

    public static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Text(object? value) => value switch
    {
        decimal d => Money(d),
        bool b => b ? "Yes" : "No",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value?.ToString() ?? string.Empty,
    };
}

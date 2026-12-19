using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Services;

public sealed record AuditLogItem(DateTime OccurredAtUtc, string? Username, string Action, string? EntityType, string? Details, string MachineName);

public sealed class AuditLogService(IAppDbContextFactory dbFactory, IUserContext userContext)
{
    public const int MaxRows = 1000;

    /// <summary>
    /// Most recent entries first, optionally filtered by text in the user, action or details, and by an exact action code.
    /// </summary>
    public async Task<IReadOnlyList<AuditLogItem>> GetRecentAsync(string? search, int take = 500, string? action = null,
        CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.AuditLogView);
        take = Math.Clamp(take, 1, MaxRows);

        await using var db = dbFactory.CreateDbContext();
        var query = db.AuditLogs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(action))
        {
            query = query.Where(a => a.Action == action);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = $"%{search.Trim()}%";
            query = query.Where(a =>
                EF.Functions.Like(a.Action, term) ||
                (a.Username != null && EF.Functions.Like(a.Username, term)) ||
                (a.Details != null && EF.Functions.Like(a.Details, term)));
        }

        return await query
            .OrderByDescending(a => a.OccurredAtUtc)
            .Take(take)
            .Select(a => new AuditLogItem(a.OccurredAtUtc, a.Username, a.Action, a.EntityType, a.Details, a.MachineName))
            .ToListAsync(cancellationToken);
    }
}

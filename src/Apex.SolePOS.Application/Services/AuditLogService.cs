using System.Text.Json;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Services;

public sealed record AuditLogItem(DateTime OccurredAtUtc, string? Username, string Action, string? EntityType, string? Details, string MachineName)
{
    /// <summary>The event ID.</summary>
    public Guid Id { get; init; }

    public string? EntityId { get; init; }
    public string? Branch { get; init; }
    public string? Counter { get; init; }

    /// <summary>Values before and after the change as "Name: value" lines (purchase costs hidden from people who may not see them).</summary>
    public string? OldValues { get; init; }

    public string? NewValues { get; init; }
    public string? Reason { get; init; }
    public string? ApprovedBy { get; init; }
}

/// <summary>The operations of <see cref="AuditLogService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IAuditLogService
{
    Task<IReadOnlyList<AuditLogItem>> GetRecentAsync(string? search, int take = 500, string? action = null,
            CancellationToken cancellationToken = default);
}

/// <summary>Reads the audit log. Nobody can change or delete entries: there is no such method, and the database refuses it.</summary>
public sealed class AuditLogService(IAppDbContextFactory dbFactory, IUserContext userContext) : IAuditLogService
{
    public const int MaxRows = 1000;
    public const string Hidden = "(hidden: purchase cost)";

    /// <summary>
    /// Most recent entries first, optionally filtered by text in the user, action, details, reason or approving
    /// manager, and by an exact action code.
    /// </summary>
    public async Task<IReadOnlyList<AuditLogItem>> GetRecentAsync(string? search, int take = 500, string? action = null,
        CancellationToken cancellationToken = default)
    {
        var viewer = userContext.Demand(Permissions.AuditLogView);
        var seesCosts = viewer.HasPermission(Permissions.DashboardPurchaseCosts);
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
                (a.Details != null && EF.Functions.Like(a.Details, term)) ||
                (a.Reason != null && EF.Functions.Like(a.Reason, term)) ||
                (a.ApprovedBy != null && EF.Functions.Like(a.ApprovedBy, term)));
        }

        var rows = await query
            .OrderByDescending(a => a.OccurredAtUtc)
            .Take(take)
            .Select(a => new
            {
                a.Id, a.OccurredAtUtc, a.Username, a.Action, a.EntityType, a.EntityId, a.Details, a.MachineName, a.Counter, a.OldValues, a.NewValues,
                a.Reason, a.ApprovedBy,
                Branch = db.Branches.IgnoreQueryFilters().Where(b => b.Id == a.BranchId).Select(b => b.Name).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(a => new AuditLogItem(a.OccurredAtUtc, a.Username, a.Action, a.EntityType, a.Details, a.MachineName)
        {
            Id = a.Id,
            EntityId = a.EntityId,
            Branch = a.Branch,
            Counter = a.Counter,
            OldValues = Lines(a.OldValues, seesCosts),
            NewValues = Lines(a.NewValues, seesCosts),
            Reason = a.Reason,
            ApprovedBy = a.ApprovedBy,
        })];
    }

    /// <summary>"Name: value" per line; purchase costs are hidden unless <paramref name="seesCosts"/>.</summary>
    internal static string? Lines(string? json, bool seesCosts)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
            return string.Join(Environment.NewLine, values.Select(v =>
                $"{v.Key}: {(!seesCosts && v.Key.StartsWith(AuditValues.CostPrefix, StringComparison.Ordinal) ? Hidden : v.Value)}"));
        }
        catch (JsonException)
        {
            return seesCosts ? json : null;
        }
    }
}

using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Services;

/// <summary>The outcome of a permission change: how many people were signed out so the change applies to them at once.</summary>
public sealed record RolePermissionsChange(int Added, int Removed, int UsersAffected, int SessionsEnded);

/// <summary>The operations of <see cref="RoleManagementService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IRoleManagementService
{
    IReadOnlyList<PermissionDefinition> GetPermissionCatalog();
    Task<Guid> CreateRoleAsync(string name, string description, Guid? copyFromRoleId = null, CancellationToken cancellationToken = default);
    Task UpdateRoleAsync(Guid roleId, string name, string description, CancellationToken cancellationToken = default);
    Task<RolePermissionsChange> SetPermissionsAsync(Guid roleId, IReadOnlyCollection<string> permissions,
            CancellationToken cancellationToken = default);
    Task DeleteRoleAsync(Guid roleId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Custom roles and the permissions of every role. The Owner role cannot be changed; built-in roles cannot be
/// renamed or deleted. A user cannot give a role more than they may do themselves (see <see cref="AccessControl"/>).
/// </summary>
public sealed class RoleManagementService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    IUserContext userContext,
    ILogger<RoleManagementService> logger) : IRoleManagementService
{
    /// <summary>Every permission, grouped as in the editor (reference data; any signed-in user who can see users).</summary>
    public IReadOnlyList<PermissionDefinition> GetPermissionCatalog()
    {
        userContext.Demand(Permissions.UsersView);
        return Permissions.Definitions;
    }

    /// <summary>Creates a custom role, optionally starting from another role's permissions.</summary>
    public async Task<Guid> CreateRoleAsync(string name, string description, Guid? copyFromRoleId = null, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.RolesManage);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.RolesManage, cancellationToken);
        var role = Guard.Domain(() => new Role(name, description, isSystem: false));
        await EnsureNameFreeAsync(db, role, cancellationToken);

        var details = $"Created role '{role.Name}'.";
        if (copyFromRoleId is { } sourceId)
        {
            var source = await db.Roles.AsNoTracking().Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == sourceId, cancellationToken)
                ?? throw new AppValidationException("The role to copy no longer exists.");
            if (!actor.Covers(source.PermissionCodes))
            {
                throw new PermissionDeniedException($"The role '{source.Name}' allows things you are not allowed to do, so you cannot copy it.");
            }

            foreach (var code in source.PermissionCodes)
            {
                role.Grant(code);
            }

            details = $"Created role '{role.Name}' as a copy of '{source.Name}' ({source.PermissionCodes.Count} permissions).";
        }

        db.Roles.Add(role);
        AuditTrail.Record(db, now, actor.Session, AuditActions.RoleCreated, nameof(Role), role.Id.ToString(), details);
        await SaveAsync(db, role.Name, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("User {Actor} created role {Role}", actor.Session.Username, role.Name);
        return role.Id;
    }

    /// <summary>Renames a custom role or changes the description of any role except the Owner.</summary>
    public async Task UpdateRoleAsync(Guid roleId, string name, string description, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.RolesManage);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.RolesManage, cancellationToken);
        var role = await LoadRoleAsync(db, roleId, cancellationToken);
        EnsureCanEdit(actor, role);
        var before = $"{role.Name}: {role.Description}";
        Guard.Domain(() => role.Update(name, description));
        if (before == $"{role.Name}: {role.Description}")
        {
            return;
        }

        await EnsureNameFreeAsync(db, role, cancellationToken);
        AuditTrail.Record(db, now, actor.Session, AuditActions.RoleUpdated, nameof(Role), role.Id.ToString(), $"'{before}' is now '{role.Name}: {role.Description}'.");
        await SaveAsync(db, role.Name, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Makes the role's permissions exactly <paramref name="permissions"/>. Everyone holding the role is signed out,
    /// so the new permissions apply from their next sign-in instead of continuing with the old ones.
    /// </summary>
    public async Task<RolePermissionsChange> SetPermissionsAsync(Guid roleId, IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        userContext.Demand(Permissions.PermissionsManage);
        var unknown = permissions.Where(p => !Permissions.All.ContainsKey(p)).ToList();
        if (unknown.Count > 0)
        {
            throw new AppValidationException($"Unknown permission: {string.Join(", ", unknown)}.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PermissionsManage, cancellationToken);
        var role = await LoadRoleAsync(db, roleId, cancellationToken);
        EnsureCanEdit(actor, role);

        var wanted = permissions.ToHashSet(StringComparer.Ordinal);
        var current = role.PermissionCodes;
        var added = wanted.Except(current).Order(StringComparer.Ordinal).ToList();
        var removed = current.Except(wanted).Order(StringComparer.Ordinal).ToList();
        if (added.Count == 0 && removed.Count == 0)
        {
            return new RolePermissionsChange(0, 0, 0, 0);
        }

        if (!actor.Covers(added))
        {
            var missing = added.Where(p => !actor.Permissions.Contains(p)).Select(p => Permissions.All[p]);
            throw new PermissionDeniedException($"You can only give permissions you have yourself. You do not have: {string.Join(", ", missing)}.");
        }

        Guard.Domain(() => role.SetPermissions(wanted));
        var members = await db.UserRoles.Where(r => r.RoleId == role.Id).Select(r => r.UserId).ToListAsync(cancellationToken);
        var ended = await AccessControl.EndSessionsAsync(db, members, SessionEndReason.AccessChanged, actor.User.Id, now, cancellationToken);
        var details = $"Role '{role.Name}'." +
                      (added.Count > 0 ? $" Added: {string.Join(", ", added.Select(p => Permissions.All[p]))}." : string.Empty) +
                      (removed.Count > 0 ? $" Removed: {string.Join(", ", removed.Select(p => Permissions.All.GetValueOrDefault(p, p)))}." : string.Empty) +
                      (ended > 0 ? $" {ended} open session(s) ended." : string.Empty);
        AuditTrail.Record(db, now, actor.Session, AuditActions.RolePermissionsChanged, nameof(Role), role.Id.ToString(), details)
            .With(AuditValues.Of(("Removed", removed.Count == 0 ? null : string.Join(", ", removed.Select(p => Permissions.All.GetValueOrDefault(p, p))))),
                AuditValues.Of(("Added", added.Count == 0 ? null : string.Join(", ", added.Select(p => Permissions.All[p])))));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("User {Actor} changed the permissions of role {Role}: +{Added} -{Removed}", actor.Session.Username, role.Name, added.Count,
            removed.Count);
        return new RolePermissionsChange(added.Count, removed.Count, members.Count, ended);
    }

    /// <summary>Deletes a custom role that nobody holds (including disabled accounts, whose history refers to it).</summary>
    public async Task DeleteRoleAsync(Guid roleId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.RolesManage);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.RolesManage, cancellationToken);
        var role = await LoadRoleAsync(db, roleId, cancellationToken);
        if (role.IsSystem)
        {
            throw new AppValidationException("Built-in roles cannot be deleted.");
        }

        EnsureCanEdit(actor, role);
        var members = await db.UserRoles.CountAsync(r => r.RoleId == role.Id, cancellationToken);
        if (members > 0)
        {
            throw new AppValidationException($"{members} user(s) still have the role '{role.Name}'. Give them another role first.");
        }

        db.Roles.Remove(role);
        AuditTrail.Record(db, now, actor.Session, AuditActions.RoleDeleted, nameof(Role), role.Id.ToString(),
            $"Deleted role '{role.Name}' ({role.Permissions.Count} permissions).");
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static void EnsureCanEdit(Actor actor, Role role)
    {
        if (AccessControl.CannotEditRole(actor, role) is { } reason)
        {
            throw new PermissionDeniedException(reason);
        }
    }

    private static async Task<Role> LoadRoleAsync(IAppDbContext db, Guid roleId, CancellationToken cancellationToken) =>
        await db.Roles.Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken)
        ?? throw new NotFoundException("The role no longer exists.");

    private static async Task EnsureNameFreeAsync(IAppDbContext db, Role role, CancellationToken cancellationToken)
    {
        if (await db.Roles.AnyAsync(r => r.Id != role.Id && r.NormalizedName == role.NormalizedName, cancellationToken))
        {
            throw new AppValidationException($"A role named '{role.Name}' already exists.");
        }
    }

    private static async Task SaveAsync(IAppDbContext db, string roleName, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            throw new AppValidationException($"A role named '{roleName}' already exists.", ex);
        }
    }
}

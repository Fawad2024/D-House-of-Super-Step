using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Security;

/// <summary>
/// The signed-in user as stored right now (not as remembered at sign-in): used by every operation that changes
/// accounts, roles or permissions, so an access change made on another computer takes effect immediately.
/// </summary>
internal sealed record Actor(AuthenticatedUser Session, User User, IReadOnlySet<string> Permissions)
{
    public bool IsOwner => User.Roles.Any(r => r.Role?.IsOwner == true);

    /// <summary>Whether the actor holds every permission in <paramref name="permissions"/>.</summary>
    public bool Covers(IEnumerable<string> permissions) => permissions.All(Permissions.Contains);
}

/// <summary>
/// Rules that stop privilege escalation and protect the owner. Every rule is checked here, in the application layer,
/// whatever the screen shows:
/// <list type="bullet">
/// <item>You can only give access you have yourself (roles and permissions).</item>
/// <item>You cannot change an account or a role that has access you do not have.</item>
/// <item>Only an owner can make someone an owner or change an owner's account; the Owner role cannot be edited.</item>
/// <item>You cannot change your own roles, status or the roles you hold.</item>
/// <item>At least one active owner always remains.</item>
/// </list>
/// </summary>
internal static class AccessControl
{
    public const string NotAllowedToChangeAccount =
        "This account has access that you do not have, so you cannot change it. Ask the owner.";

    /// <summary>
    /// Checks the permission in the session, then again against the database: the account must still be active, the
    /// session still open and the permission still granted.
    /// </summary>
    public static async Task<Actor> DemandCurrentAsync(IAppDbContext db, IUserContext userContext, string permission,
        CancellationToken cancellationToken)
    {
        var session = userContext.Demand(permission);
        var user = await db.Users.Include(u => u.Roles).ThenInclude(r => r.Role!).ThenInclude(r => r.Permissions)
            .SingleOrDefaultAsync(u => u.Id == session.UserId, cancellationToken);
        if (user is not { IsActive: true })
        {
            throw new PermissionDeniedException("Your account is no longer active. Sign in again.") { Permission = permission };
        }

        if (session.SessionId is { } sessionId &&
            await db.UserSessions.AnyAsync(s => s.Id == sessionId && s.EndedAtUtc != null, cancellationToken))
        {
            throw new PermissionDeniedException("Your session has ended. Sign in again.") { Permission = permission };
        }

        var permissions = PermissionsOf(user);
        return permissions.Contains(permission)
            ? new Actor(session, user, permissions)
            : throw new PermissionDeniedException(
                $"Your role no longer allows this ({Permissions.All.GetValueOrDefault(permission, permission)}). Sign in again to see your current access.")
            {
                Permission = permission,
            };
    }

    /// <summary>The union of the permissions of all the user's roles (roles and their permissions must be loaded).</summary>
    public static HashSet<string> PermissionsOf(User user) =>
        user.Roles.SelectMany(r => r.Role?.Permissions ?? throw new InvalidOperationException("User roles were not loaded."))
            .Select(p => p.Permission)
            .ToHashSet(StringComparer.Ordinal);

    public static bool IsOwner(User user) => user.Roles.Any(r => r.Role?.IsOwner == true);

    /// <summary>Why <paramref name="actor"/> may not change <paramref name="target"/>, or null when allowed.</summary>
    public static string? CannotManage(Actor actor, User target)
    {
        if (target.Id == actor.User.Id)
        {
            return "You cannot change your own account here. Ask another administrator, or use 'Change password' for your password.";
        }

        if (IsOwner(target) && !actor.IsOwner)
        {
            return "Only an owner can change an owner's account.";
        }

        return actor.Covers(PermissionsOf(target)) ? null : NotAllowedToChangeAccount;
    }

    public static void EnsureCanManage(Actor actor, User target)
    {
        if (CannotManage(actor, target) is { } reason)
        {
            // Changing your own account here is a rule of the screen, not a question of access.
            throw target.Id == actor.User.Id ? new AppValidationException(reason) : new PermissionDeniedException(reason);
        }
    }

    /// <summary>Why <paramref name="actor"/> may not give <paramref name="role"/> to someone, or null when allowed.</summary>
    public static string? CannotAssign(Actor actor, Role role)
    {
        if (role.IsOwner && !actor.IsOwner)
        {
            return "Only an owner can give the Owner role.";
        }

        return actor.Covers(role.PermissionCodes)
            ? null
            : $"The role '{role.Name}' allows things you are not allowed to do, so you cannot give it.";
    }

    /// <summary>Why <paramref name="actor"/> may not change the permissions of <paramref name="role"/>, or null when allowed.</summary>
    public static string? CannotEditRole(Actor actor, Role role)
    {
        if (role.IsOwner)
        {
            return "The Owner role always has every permission and cannot be changed.";
        }

        if (actor.IsOwner)
        {
            return null;
        }

        if (actor.User.HasRole(role.Id))
        {
            return "You cannot change a role you hold yourself. Ask the owner.";
        }

        return actor.Covers(role.PermissionCodes)
            ? null
            : $"The role '{role.Name}' allows things you are not allowed to do, so you cannot change it.";
    }

    /// <summary>Refuses a change that would leave no active owner (deactivating or removing the Owner role of the last one).</summary>
    public static async Task EnsureAnotherActiveOwnerAsync(IAppDbContext db, User user, CancellationToken cancellationToken)
    {
        if (!user.IsActive || !IsOwner(user))
        {
            return;
        }

        var ownerName = Role.Normalize(SystemRoles.Owner);
        var otherActiveOwners = await db.Users.CountAsync(
            u => u.Id != user.Id && u.IsActive && u.Roles.Any(r => r.Role!.NormalizedName == ownerName), cancellationToken);
        if (otherActiveOwners == 0)
        {
            throw new AppValidationException("This is the last active owner. Make another person an owner first.");
        }
    }

    /// <summary>
    /// Ends the open sessions of <paramref name="userIds"/> so their next action needs a new sign-in with their new
    /// access. Returns the number of sessions ended.
    /// </summary>
    public static async Task<int> EndSessionsAsync(IAppDbContext db, IReadOnlyCollection<Guid> userIds, SessionEndReason reason,
        Guid? endedByUserId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (userIds.Count == 0)
        {
            return 0;
        }

        var sessions = await db.UserSessions.Where(s => userIds.Contains(s.UserId) && s.EndedAtUtc == null).ToListAsync(cancellationToken);
        foreach (var session in sessions)
        {
            session.End(nowUtc, reason, endedByUserId);
        }

        return sessions.Count;
    }

    /// <summary>The audit text for a session end, in plain words.</summary>
    public static string Describe(SessionEndReason reason) => reason switch
    {
        SessionEndReason.SignedOut => "Signed out",
        SessionEndReason.ApplicationClosed => "Application closed",
        SessionEndReason.Expired => "Expired",
        SessionEndReason.Terminated => "Ended by an administrator",
        SessionEndReason.AccessChanged => "Access changed",
        SessionEndReason.LockedOut => "Locked after wrong passwords",
        _ => reason.ToString(),
    };

    /// <summary>Makes sure a role id list only contains existing roles; returns them with their permissions.</summary>
    public static async Task<List<Role>> LoadRolesAsync(IAppDbContext db, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken)
    {
        if (roleIds.Count == 0)
        {
            throw new AppValidationException("Choose at least one role.");
        }

        var roles = await db.Roles.Include(r => r.Permissions).Where(r => roleIds.Contains(r.Id)).ToListAsync(cancellationToken);
        return roles.Count == roleIds.Distinct().Count() ? roles : throw new AppValidationException("A chosen role no longer exists. Refresh and try again.");
    }
}

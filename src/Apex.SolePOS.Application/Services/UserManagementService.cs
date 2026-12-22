using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Services;

public sealed record UserSummary(
    Guid Id,
    string Username,
    string DisplayName,
    Guid RoleId,
    string RoleName,
    bool IsActive,
    bool IsLockedOut,
    bool MustChangePassword,
    DateTime? LastLoginUtc,
    DateTime CreatedAtUtc)
{
    public IReadOnlyList<Guid> RoleIds { get; init; } = [];
    public bool IsOwner { get; init; }
    public bool HasPin { get; init; }
    public int OpenSessions { get; init; }
    public string? EmployeeName { get; init; }
    public string BranchNames { get; init; } = string.Empty;
}

public sealed record RoleSummary(Guid Id, string Name, string Description, bool IsSystem, IReadOnlyList<string> Permissions)
{
    public bool IsOwner { get; init; }
    public int MemberCount { get; init; }

    /// <summary>Why the signed-in user may not change this role's permissions, or null when they may.</summary>
    public string? EditRestriction { get; init; }

    /// <summary>Why the signed-in user may not give this role to someone, or null when they may.</summary>
    public string? AssignRestriction { get; init; }
}

public sealed record CreateUserRequest(string Username, string DisplayName, Guid RoleId, string TemporaryPassword, string ConfirmPassword)
{
    /// <summary>All roles of the new user; when empty, <see cref="CreateUserRequest.RoleId"/> alone.</summary>
    public IReadOnlyList<Guid> RoleIds { get; init; } = [];

    /// <summary>The branch to work in; when null, the branch of this computer.</summary>
    public Guid? BranchId { get; init; }
    public Guid? CounterId { get; init; }

    /// <summary>An existing employee record (without an account) to link to the new user.</summary>
    public Guid? EmployeeId { get; init; }
}

public sealed record UserBranchInfo(Guid BranchId, string BranchName, Guid? CounterId, string? CounterName, bool IsDefault);

public sealed record LinkedEmployee(Guid Id, string Code, string FullName, string? Designation);

public sealed record UserDetails(
    Guid Id,
    string Username,
    string DisplayName,
    bool IsActive,
    bool IsLockedOut,
    DateTime? LockoutEndUtc,
    bool MustChangePassword,
    bool HasPin,
    DateTime? LastLoginUtc,
    DateTime PasswordChangedAtUtc,
    DateTime CreatedAtUtc,
    IReadOnlyList<Guid> RoleIds,
    IReadOnlyList<UserBranchInfo> Branches,
    LinkedEmployee? Employee,
    bool IsOwner,
    bool IsCurrentUser,
    string? EditRestriction);

public sealed record CounterOption(Guid Id, string Code, string Name);

public sealed record BranchOption(Guid Id, string Code, string Name, bool IsDefault, IReadOnlyList<CounterOption> Counters);

/// <summary>An employee record that can be linked to an account (salary is never included).</summary>
public sealed record EmployeeOption(Guid Id, string Code, string FullName, string? Designation, Guid? UserId);

public sealed record NewEmployeeRecord(string Code, string? Designation, string? Phone, DateOnly JoinedOn);

public sealed record LoginHistoryRow(DateTime OccurredAtUtc, string UsernameAttempted, SignInMethod Method, bool Succeeded, string Result, string MachineName);

public sealed record SessionSummary(
    Guid Id,
    Guid UserId,
    string Username,
    string DisplayName,
    string MachineName,
    SessionClient Client,
    string? BranchName,
    DateTime StartedAtUtc,
    DateTime LastActivityAtUtc,
    DateTime? ExpiresAtUtc,
    bool IsCurrent);

/// <summary>The operations of <see cref="UserManagementService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IUserManagementService
{
    Task<IReadOnlyList<UserSummary>> GetUsersAsync(CancellationToken cancellationToken = default);
    Task<UserDetails> GetUserAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RoleSummary>> GetRolesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BranchOption>> GetBranchesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeOption>> GetEmployeesAsync(CancellationToken cancellationToken = default);
    Task<Guid> CreateUserAsync(CreateUserRequest request, CancellationToken cancellationToken = default);
    Task UpdateUserAsync(Guid userId, string username, string displayName, CancellationToken cancellationToken = default);
    Task SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken = default);
    Task ChangeRoleAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default);
    Task SetRolesAsync(Guid userId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken = default);
    Task SetBranchesAsync(Guid userId, IReadOnlyCollection<BranchAssignment> assignments, Guid defaultBranchId,
            CancellationToken cancellationToken = default);
    Task ResetPasswordAsync(Guid userId, string temporaryPassword, string confirmPassword, CancellationToken cancellationToken = default);
    Task RequirePasswordChangeAsync(Guid userId, CancellationToken cancellationToken = default);
    Task RemovePinAsync(Guid userId, CancellationToken cancellationToken = default);
    Task UnlockAsync(Guid userId, CancellationToken cancellationToken = default);
    Task LinkEmployeeAsync(Guid userId, Guid? employeeId, CancellationToken cancellationToken = default);
    Task<Guid> CreateEmployeeForUserAsync(Guid userId, NewEmployeeRecord record, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LoginHistoryRow>> GetLoginHistoryAsync(Guid userId, int take = 200, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AuditLogItem>> GetActivityAsync(Guid userId, int take = 200, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SessionSummary>> GetOpenSessionsAsync(Guid? userId = null, CancellationToken cancellationToken = default);
    Task TerminateSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);
    Task<int> TerminateAllSessionsAsync(Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Staff accounts: creating and editing them, roles, branches and counters, passwords and PINs, employee records,
/// sign-in history, activity and sessions. Accounts are never deleted: a disabled account keeps its history.
/// See <see cref="AccessControl"/> for the rules that stop privilege escalation.
/// </summary>
public sealed class UserManagementService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    IUserContext userContext,
    ILogger<UserManagementService> logger) : IUserManagementService
{
    public const int MaxHistoryRows = 500;

    public async Task<IReadOnlyList<UserSummary>> GetUsersAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.UsersView);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var users = await db.Users.AsNoTracking()
            .Include(u => u.Roles).ThenInclude(r => r.Role)
            .Include(u => u.Branches)
            .OrderBy(u => u.Username).ToListAsync(cancellationToken);
        var branches = await db.Branches.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        var employees = await db.Employees.AsNoTracking().Where(e => e.UserId != null)
            .ToDictionaryAsync(e => e.UserId!.Value, e => e.FullName, cancellationToken);
        var openSessions = await db.UserSessions.AsNoTracking().Where(s => s.EndedAtUtc == null)
            .GroupBy(s => s.UserId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

        return users.Select(u => new UserSummary(
                u.Id, u.Username, u.DisplayName, u.PrimaryRole?.Id ?? Guid.Empty, RoleNames(u), u.IsActive,
                u.IsLockedOut(now), u.MustChangePassword, u.LastLoginUtc, u.CreatedAtUtc)
            {
                RoleIds = [.. u.Roles.Select(r => r.RoleId)],
                IsOwner = AccessControl.IsOwner(u),
                HasPin = u.HasPin,
                OpenSessions = openSessions.GetValueOrDefault(u.Id),
                EmployeeName = employees.GetValueOrDefault(u.Id),
                BranchNames = string.Join(", ", u.Branches.OrderByDescending(b => b.IsDefault)
                    .Select(b => branches.GetValueOrDefault(b.BranchId)).OfType<string>()),
            })
            .ToList();
    }

    public async Task<UserDetails> GetUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var viewer = userContext.Demand(Permissions.UsersView);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var user = await LoadUserAsync(db, userId, cancellationToken, tracking: false);
        var branchIds = user.Branches.Select(b => b.BranchId).ToList();
        var branchNames = await db.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        var counterIds = user.Branches.Select(b => b.CounterId).OfType<Guid>().ToList();
        var counterNames = await db.Counters.AsNoTracking().IgnoreQueryFilters().Where(c => counterIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var employee = await db.Employees.AsNoTracking().Where(e => e.UserId == user.Id)
            .Select(e => new LinkedEmployee(e.Id, e.Code, e.FullName, e.Designation)).FirstOrDefaultAsync(cancellationToken);

        string? restriction;
        if (!viewer.HasPermission(Permissions.UsersManage))
        {
            restriction = "You can view accounts but not change them.";
        }
        else
        {
            var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.UsersManage, cancellationToken);
            restriction = AccessControl.CannotManage(actor, user);
        }

        return new UserDetails(user.Id, user.Username, user.DisplayName, user.IsActive, user.IsLockedOut(now), user.LockoutEndUtc,
            user.MustChangePassword, user.HasPin, user.LastLoginUtc, user.PasswordChangedAtUtc, user.CreatedAtUtc,
            [.. user.Roles.Select(r => r.RoleId)],
            [.. user.Branches.OrderByDescending(b => b.IsDefault).Select(b => new UserBranchInfo(b.BranchId, branchNames.GetValueOrDefault(b.BranchId, "?"),
                b.CounterId, b.CounterId is { } c ? counterNames.GetValueOrDefault(c) : null, b.IsDefault))],
            employee, AccessControl.IsOwner(user), user.Id == viewer.UserId, restriction);
    }

    /// <summary>The roles, with what the signed-in user may do with each.</summary>
    public async Task<IReadOnlyList<RoleSummary>> GetRolesAsync(CancellationToken cancellationToken = default)
    {
        var viewer = userContext.Demand(Permissions.UsersView);
        await using var db = dbFactory.CreateDbContext();
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).ToListAsync(cancellationToken);
        var members = await db.UserRoles.AsNoTracking().GroupBy(r => r.RoleId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        Actor? actor = viewer.HasPermission(Permissions.UsersManage) || viewer.HasPermission(Permissions.PermissionsManage)
            ? await AccessControl.DemandCurrentAsync(db, userContext, Permissions.UsersView, cancellationToken)
            : null;

        return roles
            .OrderBy(r => SystemRoleOrder(r.Name)).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new RoleSummary(r.Id, r.Name, r.Description, r.IsSystem,
                r.Permissions.Select(p => p.Permission).Order(StringComparer.Ordinal).ToList())
            {
                IsOwner = r.IsOwner,
                MemberCount = members.GetValueOrDefault(r.Id),
                EditRestriction = actor is null || !viewer.HasPermission(Permissions.PermissionsManage)
                    ? "You can view roles but not change them."
                    : AccessControl.CannotEditRole(actor, r),
                AssignRestriction = actor is null || !viewer.HasPermission(Permissions.UsersManage)
                    ? "You cannot give roles to users."
                    : AccessControl.CannotAssign(actor, r),
            })
            .ToList();
    }

    /// <summary>Active branches with their active counters, for assigning staff.</summary>
    public async Task<IReadOnlyList<BranchOption>> GetBranchesAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.UsersView);
        await using var db = dbFactory.CreateDbContext();
        var branches = await db.Branches.AsNoTracking().Where(b => b.IsActive).OrderByDescending(b => b.IsDefault).ThenBy(b => b.Name)
            .ToListAsync(cancellationToken);
        var counters = await db.Counters.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Code).ToListAsync(cancellationToken);
        return branches.Select(b => new BranchOption(b.Id, b.Code, b.Name, b.IsDefault,
                counters.Where(c => c.BranchId == b.Id).Select(c => new CounterOption(c.Id, c.Code, c.Name)).ToList()))
            .ToList();
    }

    /// <summary>Employee records that can be linked to an account (no salary information).</summary>
    public async Task<IReadOnlyList<EmployeeOption>> GetEmployeesAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.UsersManage);
        await using var db = dbFactory.CreateDbContext();
        return await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName)
            .Select(e => new EmployeeOption(e.Id, e.Code, e.FullName, e.Designation, e.UserId))
            .ToListAsync(cancellationToken);
    }

    public async Task<Guid> CreateUserAsync(CreateUserRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        userContext.Demand(Permissions.UsersManage);
        if (request.TemporaryPassword != request.ConfirmPassword)
        {
            throw new AppValidationException("The passwords do not match.");
        }

        PasswordPolicy.Validate(request.TemporaryPassword, request.Username);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.UsersManage, cancellationToken);
        var roleIds = request.RoleIds.Count > 0 ? request.RoleIds.Distinct().ToList() : [request.RoleId];
        var roles = await AccessControl.LoadRolesAsync(db, roleIds, cancellationToken);
        EnsureCanAssign(actor, roles);

        var user = Guard.Domain(() => new User(request.Username, request.DisplayName, passwordHasher.Hash(request.TemporaryPassword),
            roleIds, now, mustChangePassword: true));

        // Staff whose role allows the full menu start with it; everyone else starts with the simple menu.
        user.SetPreferences(UiTheme.Light,
            roles.Any(r => r.HasPermission(Permissions.NavigationAdvanced)) ? NavigationMode.Advanced : NavigationMode.Simple);

        if (await db.Users.AnyAsync(u => u.NormalizedUsername == user.NormalizedUsername, cancellationToken))
        {
            throw new AppValidationException($"The username '{user.Username}' is already taken.");
        }

        // New staff work in the chosen branch, or in the branch of the computer they were created on.
        var branchId = request.BranchId ?? (await BranchContext.FindAsync(db, tracking: false, cancellationToken))?.Branch.Id;
        if (branchId is { } id)
        {
            await EnsureBranchAndCounterAsync(db, new BranchAssignment(id, request.CounterId), cancellationToken);
            Guard.Domain(() => user.SetBranches([new BranchAssignment(id, request.CounterId)], id));
        }

        db.Users.Add(user);
        var details = $"Created user '{user.Username}' with role(s) {string.Join(", ", roles.Select(r => r.Name).Order(StringComparer.Ordinal))}.";
        if (request.EmployeeId is { } employeeId)
        {
            var employee = await LoadEmployeeAsync(db, employeeId, cancellationToken);
            if (employee.UserId is not null)
            {
                throw new AppValidationException($"The employee record of {employee.FullName} already belongs to another account.");
            }

            employee.LinkUser(user.Id);
            details += $" Linked to employee {employee.Code} ({employee.FullName}).";
        }

        AuditTrail.Record(db, now, actor.Session, AuditActions.UserCreated, nameof(User), user.Id.ToString(), details)
            .With(newValues: AuditValues.Of(("User name", user.Username), ("Name", user.DisplayName),
                ("Roles", string.Join(", ", roles.Select(r => r.Name).Order(StringComparer.Ordinal)))));
        await SaveAsync(db, $"The username '{user.Username}' is already taken.", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("User {Actor} created user {Username}", actor.Session.Username, user.Username);
        return user.Id;
    }

    /// <summary>Changes the name and username. The person signs in with the new username from now on.</summary>
    public async Task UpdateUserAsync(Guid userId, string username, string displayName, CancellationToken cancellationToken = default)
    {
        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            var before = $"{user.DisplayName} ({user.Username})";
            Guard.Domain(() =>
            {
                user.ChangeUsername(username);
                user.ChangeDisplayName(displayName);
            });
            if (await db.Users.AnyAsync(u => u.Id != user.Id && u.NormalizedUsername == user.NormalizedUsername, cancellationToken))
            {
                throw new AppValidationException($"The username '{user.Username}' is already taken.");
            }

            var after = $"{user.DisplayName} ({user.Username})";
            if (before == after)
            {
                return false;
            }

            AuditTrail.Record(db, now, actor.Session, AuditActions.UserUpdated, nameof(User), user.Id.ToString(), $"'{before}' is now '{after}'.");
            return true;
        }, cancellationToken, duplicateMessage: "That username is already taken.");
    }

    /// <summary>Enables or disables an account. A disabled account cannot sign in; its history is kept.</summary>
    public async Task SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken = default)
    {
        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            if (user.IsActive == active)
            {
                return false;
            }

            if (!active)
            {
                await AccessControl.EnsureAnotherActiveOwnerAsync(db, user, cancellationToken);
                user.Deactivate();
                await AccessControl.EndSessionsAsync(db, [user.Id], SessionEndReason.AccessChanged, actor.User.Id, now, cancellationToken);
            }
            else
            {
                user.Activate();
            }

            AuditTrail.Record(db, now, actor.Session, active ? AuditActions.UserActivated : AuditActions.UserDeactivated,
                    nameof(User), user.Id.ToString(), $"User '{user.Username}'.")
                .With(AuditValues.Of(("Active", !active)), AuditValues.Of(("Active", active)));
            return true;
        }, cancellationToken);
    }

    /// <summary>Replaces all the user's roles with one role.</summary>
    public Task ChangeRoleAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default) =>
        SetRolesAsync(userId, [roleId], cancellationToken);

    /// <summary>
    /// Sets the user's roles (at least one). Their permissions are the union of the roles. Open sessions end, so the
    /// new access applies at once.
    /// </summary>
    public async Task SetRolesAsync(Guid userId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            var roles = await AccessControl.LoadRolesAsync(db, roleIds, cancellationToken);
            var wanted = roles.Select(r => r.Id).ToHashSet();
            if (wanted.SetEquals(user.Roles.Select(r => r.RoleId)))
            {
                return false;
            }

            // Only the roles being added need checking: removing access is never an escalation.
            EnsureCanAssign(actor, roles.Where(r => !user.HasRole(r.Id)));
            if (AccessControl.IsOwner(user) && !roles.Any(r => r.IsOwner))
            {
                await AccessControl.EnsureAnotherActiveOwnerAsync(db, user, cancellationToken);
            }

            var previous = RoleNames(user);
            Guard.Domain(() => user.SetRoles(wanted));
            var current = string.Join(", ", roles.Select(r => r.Name).Order(StringComparer.Ordinal));
            await AccessControl.EndSessionsAsync(db, [user.Id], SessionEndReason.AccessChanged, actor.User.Id, now, cancellationToken);
            AuditTrail.Record(db, now, actor.Session, AuditActions.UserRoleChanged, nameof(User), user.Id.ToString(),
                    $"User '{user.Username}': roles changed from '{previous}' to '{current}'.")
                .With(AuditValues.Of(("Roles", previous)), AuditValues.Of(("Roles", current)));
            return true;
        }, cancellationToken);
    }

    /// <summary>Sets the branches the user may work in, the counter in each, and the default branch.</summary>
    public async Task SetBranchesAsync(Guid userId, IReadOnlyCollection<BranchAssignment> assignments, Guid defaultBranchId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            foreach (var assignment in assignments)
            {
                await EnsureBranchAndCounterAsync(db, assignment, cancellationToken);
            }

            var before = Describe(user.Branches.Select(b => new BranchAssignment(b.BranchId, b.CounterId)), user.Branches.FirstOrDefault(b => b.IsDefault)?.BranchId);
            Guard.Domain(() => user.SetBranches(assignments, defaultBranchId));
            var after = Describe(assignments, defaultBranchId);
            if (before == after)
            {
                return false;
            }

            await AccessControl.EndSessionsAsync(db, [user.Id], SessionEndReason.AccessChanged, actor.User.Id, now, cancellationToken);
            AuditTrail.Record(db, now, actor.Session, AuditActions.UserBranchesChanged, nameof(User), user.Id.ToString(),
                $"User '{user.Username}': branches and counters changed.");
            return true;
        }, cancellationToken);
    }

    /// <summary>Sets a temporary password that the user must change at next sign-in. Also clears any lockout.</summary>
    public async Task ResetPasswordAsync(Guid userId, string temporaryPassword, string confirmPassword, CancellationToken cancellationToken = default)
    {
        if (temporaryPassword != confirmPassword)
        {
            throw new AppValidationException("The passwords do not match.");
        }

        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            PasswordPolicy.Validate(temporaryPassword, user.Username);
            user.SetPassword(passwordHasher.Hash(temporaryPassword), now, mustChangePassword: true);
            // A reset is used when an account may be in the wrong hands: the PIN stops working too.
            var hadPin = user.HasPin;
            user.ClearPin();
            await AccessControl.EndSessionsAsync(db, [user.Id], SessionEndReason.AccessChanged, actor.User.Id, now, cancellationToken);
            AuditTrail.Record(db, now, actor.Session, AuditActions.UserPasswordReset, nameof(User), user.Id.ToString(),
                hadPin ? $"User '{user.Username}'; sign-in PIN removed." : $"User '{user.Username}'.");
            logger.LogInformation("User {Actor} reset the password of {Username}", actor.Session.Username, user.Username);
            return true;
        }, cancellationToken);
    }

    /// <summary>The user keeps their password but must choose a new one at the next sign-in (open sessions end).</summary>
    public async Task RequirePasswordChangeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            if (user.MustChangePassword)
            {
                return false;
            }

            user.RequirePasswordChange();
            await AccessControl.EndSessionsAsync(db, [user.Id], SessionEndReason.AccessChanged, actor.User.Id, now, cancellationToken);
            AuditTrail.Record(db, now, actor.Session, AuditActions.UserPasswordChangeRequired, nameof(User), user.Id.ToString(), $"User '{user.Username}'.");
            return true;
        }, cancellationToken);
    }

    /// <summary>Removes the user's quick sign-in PIN; they sign in with their password until they set a new one.</summary>
    public async Task RemovePinAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await ChangeAsync(userId, Permissions.UsersManage, (db, actor, user, now) =>
        {
            if (!user.HasPin)
            {
                return Task.FromResult(false);
            }

            user.ClearPin();
            AuditTrail.Record(db, now, actor.Session, AuditActions.UserPinRemoved, nameof(User), user.Id.ToString(), $"User '{user.Username}'.");
            return Task.FromResult(true);
        }, cancellationToken);
    }

    /// <summary>Lifts a lockout after too many wrong passwords (the password itself is unchanged).</summary>
    public async Task UnlockAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await ChangeAsync(userId, Permissions.UsersManage, (db, actor, user, now) =>
        {
            if (!user.IsLockedOut(now) && user.FailedLoginCount == 0)
            {
                return Task.FromResult(false);
            }

            user.Unlock();
            AuditTrail.Record(db, now, actor.Session, AuditActions.UserUnlocked, nameof(User), user.Id.ToString(), $"User '{user.Username}'.");
            return Task.FromResult(true);
        }, cancellationToken);
    }

    /// <summary>Links the account to an existing employee record, or removes the link (null).</summary>
    public async Task LinkEmployeeAsync(Guid userId, Guid? employeeId, CancellationToken cancellationToken = default)
    {
        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            var current = await db.Employees.SingleOrDefaultAsync(e => e.UserId == user.Id, cancellationToken);
            if (current?.Id == employeeId)
            {
                return false;
            }

            string details;
            if (current is not null)
            {
                // Two updates to the unique UserId index: clear the old link first.
                current.LinkUser(null);
                await db.SaveChangesAsync(cancellationToken);
            }

            if (employeeId is { } id)
            {
                var employee = await LoadEmployeeAsync(db, id, cancellationToken);
                if (employee.UserId is not null)
                {
                    throw new AppValidationException($"The employee record of {employee.FullName} already belongs to another account.");
                }

                employee.LinkUser(user.Id);
                details = $"User '{user.Username}' linked to employee {employee.Code} ({employee.FullName}).";
            }
            else
            {
                details = $"User '{user.Username}' is no longer linked to employee {current!.Code} ({current.FullName}).";
            }

            AuditTrail.Record(db, now, actor.Session, AuditActions.UserEmployeeLinked, nameof(User), user.Id.ToString(), details);
            return true;
        }, cancellationToken, duplicateMessage: "That employee record already belongs to another account.");
    }

    /// <summary>
    /// Creates an employee record for the account's holder (name from the account, in the user's default branch) and
    /// links it. Salary is not entered here; it belongs to the employee records.
    /// </summary>
    public async Task<Guid> CreateEmployeeForUserAsync(Guid userId, NewEmployeeRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        var employeeId = Guid.Empty;
        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            if (await db.Employees.AnyAsync(e => e.UserId == user.Id, cancellationToken))
            {
                throw new AppValidationException("This account already has an employee record.");
            }

            var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
            var branchId = user.Branches.FirstOrDefault(b => b.IsDefault)?.BranchId ?? context.Branch.Id;
            var employee = Guard.Domain(() =>
            {
                var e = new Employee(context.Organization.Id, branchId, record.Code, user.DisplayName, record.JoinedOn);
                e.SetDetails(user.DisplayName, record.Designation, record.Phone, cnic: null);
                e.LinkUser(user.Id);
                return e;
            });
            if (await db.Employees.IgnoreQueryFilters().AnyAsync(e => e.OrganizationId == employee.OrganizationId && e.NormalizedCode == employee.NormalizedCode,
                    cancellationToken))
            {
                throw new AppValidationException($"The employee code '{employee.Code}' is already used.");
            }

            db.Employees.Add(employee);
            employeeId = employee.Id;
            AuditTrail.Record(db, now, actor.Session, AuditActions.EmployeeCreated, nameof(Employee), employee.Id.ToString(),
                $"Employee {employee.Code} ({employee.FullName}) created for user '{user.Username}'.");
            return true;
        }, cancellationToken, duplicateMessage: "That employee code is already used.");
        return employeeId;
    }

    /// <summary>Sign-in attempts for the account, most recent first.</summary>
    public async Task<IReadOnlyList<LoginHistoryRow>> GetLoginHistoryAsync(Guid userId, int take = 200, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.UsersView);
        take = Math.Clamp(take, 1, MaxHistoryRows);
        await using var db = dbFactory.CreateDbContext();
        return await db.LoginHistories.AsNoTracking().Where(l => l.UserId == userId)
            .OrderByDescending(l => l.OccurredAtUtc).Take(take)
            .Select(l => new LoginHistoryRow(l.OccurredAtUtc, l.UsernameAttempted, l.Method, l.Succeeded, l.Result, l.MachineName))
            .ToListAsync(cancellationToken);
    }

    /// <summary>What the user did (their audit entries), most recent first. Needs the audit log permission too.</summary>
    public async Task<IReadOnlyList<AuditLogItem>> GetActivityAsync(Guid userId, int take = 200, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.UsersView);
        userContext.Demand(Permissions.AuditLogView);
        take = Math.Clamp(take, 1, MaxHistoryRows);
        await using var db = dbFactory.CreateDbContext();
        return await db.AuditLogs.AsNoTracking().Where(a => a.UserId == userId)
            .OrderByDescending(a => a.OccurredAtUtc).Take(take)
            .Select(a => new AuditLogItem(a.OccurredAtUtc, a.Username, a.Action, a.EntityType, a.Details, a.MachineName))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Open sessions, of one user or of everyone (null), most recent first.</summary>
    public async Task<IReadOnlyList<SessionSummary>> GetOpenSessionsAsync(Guid? userId = null, CancellationToken cancellationToken = default)
    {
        var viewer = userContext.Demand(Permissions.UsersView);
        await using var db = dbFactory.CreateDbContext();
        var query = db.UserSessions.AsNoTracking().Where(s => s.EndedAtUtc == null);
        if (userId is { } id)
        {
            query = query.Where(s => s.UserId == id);
        }

        var sessions = await query
            .Join(db.Users, s => s.UserId, u => u.Id, (s, u) => new { Session = s, u.Username, u.DisplayName })
            .OrderByDescending(x => x.Session.LastActivityAtUtc)
            .ToListAsync(cancellationToken);
        var branchNames = await db.Branches.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        return sessions.Select(x => new SessionSummary(x.Session.Id, x.Session.UserId, x.Username, x.DisplayName, x.Session.MachineName,
                x.Session.Client, x.Session.BranchId is { } b ? branchNames.GetValueOrDefault(b) : null, x.Session.StartedAtUtc,
                x.Session.LastActivityAtUtc, x.Session.ExpiresAtUtc, x.Session.Id == viewer.SessionId))
            .ToList();
    }

    /// <summary>Ends one session: the person is signed out there within a few seconds.</summary>
    public async Task TerminateSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.UsersManage);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.UsersManage, cancellationToken);
        var session = await db.UserSessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
            ?? throw new NotFoundException("The session no longer exists.");
        if (session.Id == actor.Session.SessionId)
        {
            throw new AppValidationException("This is your own session. Use 'Sign out' instead.");
        }

        if (!session.IsOpen)
        {
            return;
        }

        var user = await LoadUserAsync(db, session.UserId, cancellationToken);
        if (user.Id != actor.User.Id)
        {
            AccessControl.EnsureCanManage(actor, user);
        }

        session.End(now, SessionEndReason.Terminated, actor.User.Id);
        AuditTrail.Record(db, now, actor.Session, AuditActions.SessionTerminated, nameof(UserSession), session.Id.ToString(),
            $"Ended the session of '{user.Username}' on {session.MachineName}.");
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("User {Actor} ended a session of {Username}", actor.Session.Username, user.Username);
    }

    /// <summary>Ends every open session of the user. Returns how many were ended.</summary>
    public async Task<int> TerminateAllSessionsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var ended = 0;
        await ChangeAsync(userId, Permissions.UsersManage, async (db, actor, user, now) =>
        {
            ended = await AccessControl.EndSessionsAsync(db, [user.Id], SessionEndReason.Terminated, actor.User.Id, now, cancellationToken);
            if (ended == 0)
            {
                return false;
            }

            AuditTrail.Record(db, now, actor.Session, AuditActions.SessionTerminated, nameof(User), user.Id.ToString(),
                $"Ended {ended} session(s) of '{user.Username}'.");
            return true;
        }, cancellationToken);
        return ended;
    }

    /// <summary>
    /// Runs a change to another user's account in one transaction: checks the permission against the database, the
    /// escalation rules, then saves the change and its audit entry together. <paramref name="change"/> returns false
    /// when nothing changed.
    /// </summary>
    private async Task ChangeAsync(Guid userId, string permission, Func<IAppDbContext, Actor, User, DateTime, Task<bool>> change,
        CancellationToken cancellationToken, string? duplicateMessage = null)
    {
        userContext.Demand(permission);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, permission, cancellationToken);
        var user = await LoadUserAsync(db, userId, cancellationToken);
        AccessControl.EnsureCanManage(actor, user);
        if (!await change(db, actor, user, now))
        {
            return;
        }

        await SaveAsync(db, duplicateMessage, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task SaveAsync(IAppDbContext db, string? duplicateMessage, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (duplicateMessage is not null && ex is not DbUpdateConcurrencyException)
        {
            throw new AppValidationException(duplicateMessage, ex);
        }
    }

    private static void EnsureCanAssign(Actor actor, IEnumerable<Role> roles)
    {
        foreach (var role in roles)
        {
            if (AccessControl.CannotAssign(actor, role) is { } reason)
            {
                throw new PermissionDeniedException(reason);
            }
        }
    }

    private static async Task EnsureBranchAndCounterAsync(IAppDbContext db, BranchAssignment assignment, CancellationToken cancellationToken)
    {
        if (!await db.Branches.AnyAsync(b => b.Id == assignment.BranchId && b.IsActive, cancellationToken))
        {
            throw new AppValidationException("Choose an active branch.");
        }

        if (assignment.CounterId is { } counterId &&
            !await db.Counters.AnyAsync(c => c.Id == counterId && c.BranchId == assignment.BranchId && c.IsActive, cancellationToken))
        {
            throw new AppValidationException("The chosen counter does not belong to the chosen branch.");
        }
    }

    private static async Task<Employee> LoadEmployeeAsync(IAppDbContext db, Guid employeeId, CancellationToken cancellationToken) =>
        await db.Employees.SingleOrDefaultAsync(e => e.Id == employeeId && e.IsActive, cancellationToken)
        ?? throw new AppValidationException("The employee record no longer exists or the employee has left.");

    private static async Task<User> LoadUserAsync(IAppDbContext db, Guid userId, CancellationToken cancellationToken, bool tracking = true)
    {
        var users = tracking ? db.Users : db.Users.AsNoTracking();
        return await users.Include(u => u.Roles).ThenInclude(r => r.Role!).ThenInclude(r => r.Permissions).Include(u => u.Branches)
                   .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
               ?? throw new NotFoundException("The user no longer exists.");
    }

    private static string RoleNames(User user) =>
        string.Join(", ", user.Roles.Select(r => r.Role?.Name).OfType<string>().Order(StringComparer.Ordinal));

    private static string Describe(IEnumerable<BranchAssignment> assignments, Guid? defaultBranchId) =>
        string.Join(";", assignments.OrderBy(a => a.BranchId).Select(a => $"{a.BranchId}:{a.CounterId}:{a.BranchId == defaultBranchId}"));

    private static int SystemRoleOrder(string name)
    {
        var index = SystemRoles.All.ToList().FindIndex(r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? int.MaxValue : index;
    }
}

using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Identity;

/// <summary>
/// A permission code (reference data). The codes and descriptions are defined in <see cref="Permissions"/> and copied
/// into this table on every start, so role assignments can reference them with a foreign key.
/// </summary>
public sealed class Permission
{
    public const int CodeMaxLength = 64;
    public const int DescriptionMaxLength = 200;
    public const int GroupMaxLength = 50;

    private Permission()
    {
        Code = string.Empty;
        Description = string.Empty;
        Group = string.Empty;
    }

    public Permission(string code, string group, string description)
    {
        Code = Check.Required(code, CodeMaxLength, "Permission code");
        Group = string.Empty;
        Description = string.Empty;
        Describe(group, description);
    }

    public string Code { get; private set; }

    /// <summary>The group the permission is shown under (see <see cref="PermissionCategories"/>).</summary>
    public string Group { get; private set; }

    /// <summary>The short name of the permission.</summary>
    public string Description { get; private set; }

    public void Describe(string group, string description)
    {
        Group = Check.Required(group, GroupMaxLength, "Permission group");
        Description = Check.Required(description, DescriptionMaxLength, "Permission description");
    }
}

/// <summary>A branch a user may work in, with the counter they normally use there (optional).</summary>
public sealed record BranchAssignment(Guid BranchId, Guid? CounterId);

/// <summary>A role held by a user. A user's permissions are the union of the permissions of all their roles.</summary>
public sealed class UserRole
{
    private UserRole()
    {
    }

    public UserRole(Guid userId, Guid roleId)
    {
        UserId = userId;
        RoleId = Check.Id(roleId, "role");
    }

    public Guid UserId { get; private set; }
    public Guid RoleId { get; private set; }
    public Role? Role { get; private set; }
}

/// <summary>A branch a user may work in; one of them is the user's default branch.</summary>
public sealed class UserBranch
{
    private UserBranch()
    {
    }

    public UserBranch(Guid userId, Guid branchId, bool isDefault, Guid? counterId = null)
    {
        UserId = userId;
        BranchId = Check.Id(branchId, "branch");
        IsDefault = isDefault;
        CounterId = Check.OptionalId(counterId);
    }

    public Guid UserId { get; private set; }
    public Guid BranchId { get; private set; }
    public bool IsDefault { get; private set; }

    /// <summary>The counter the user normally works at in this branch (must belong to the branch).</summary>
    public Guid? CounterId { get; private set; }

    public void SetDefault(bool isDefault) => IsDefault = isDefault;

    public void AssignCounter(Guid? counterId) => CounterId = Check.OptionalId(counterId);
}

public enum SignInMethod
{
    Password = 0,
    Pin = 1,
    RecoveryKey = 2,
}

/// <summary>
/// One sign-in attempt, successful or not (append-only). Kept separately from the audit log so that lockout reviews
/// and "who used this computer" questions are fast to answer. Never contains the password, PIN or key.
/// </summary>
public sealed class LoginHistory : Entity, IAppendOnly
{
    public const int UsernameMaxLength = 64;
    public const int UsernameAttemptedMaxLength = UsernameMaxLength;
    public const int ResultMaxLength = 30;
    public const int MachineNameMaxLength = 64;

    private LoginHistory()
    {
        UsernameAttempted = string.Empty;
        Result = string.Empty;
        MachineName = string.Empty;
    }

    public LoginHistory(DateTime occurredAtUtc, string usernameAttempted, Guid? userId, SignInMethod method, bool succeeded,
        string result, string machineName, Guid? sessionId = null)
        : this()
    {
        OccurredAtUtc = occurredAtUtc;
        UsernameAttempted = Truncate(usernameAttempted?.Trim() ?? string.Empty, UsernameMaxLength);
        UserId = userId;
        Method = Check.Defined(method, "sign-in method");
        Succeeded = succeeded;
        Result = Check.Required(result, ResultMaxLength, "Result");
        MachineName = Truncate(machineName ?? string.Empty, MachineNameMaxLength);
        UserSessionId = sessionId;
    }

    public DateTime OccurredAtUtc { get; private set; }

    /// <summary>The username as typed (also for unknown users), so repeated guessing is visible.</summary>
    public string UsernameAttempted { get; private set; }
    public Guid? UserId { get; private set; }
    public SignInMethod Method { get; private set; }
    public bool Succeeded { get; private set; }

    /// <summary>
    /// Short outcome code: Success, InvalidCredentials, LockedOut, Inactive, PinNotAvailable, RateLimited… Attempts that
    /// are not sign-ins start with their purpose: "Unlock:" (screen unlock) or "Approval:" (manager approval).
    /// </summary>
    public string Result { get; private set; }
    public string MachineName { get; private set; }
    public Guid? UserSessionId { get; private set; }

    private static string Truncate(string value, int max) => value.Length > max ? value[..max] : value;
}

public enum SessionEndReason
{
    SignedOut = 0,
    ApplicationClosed = 1,
    Expired = 2,

    /// <summary>Ended by an administrator.</summary>
    Terminated = 3,

    /// <summary>The user's roles, permissions, branches, password or status changed: they must sign in again.</summary>
    AccessChanged = 4,

    /// <summary>Too many wrong passwords while unlocking the screen.</summary>
    LockedOut = 5,
}

/// <summary>Where a session was opened.</summary>
public enum SessionClient
{
    Desktop = 0,
    Api = 1,
}

/// <summary>
/// A period during which a user was signed in on a computer or through the API. Ended when the user signs out, the app
/// closes, it expires, or an administrator ends it (also automatically when the user's access changes).
/// </summary>
public sealed class UserSession : Entity
{
    public const int MachineNameMaxLength = 64;
    public const int TokenHashMaxLength = 64;

    private UserSession()
    {
        MachineName = string.Empty;
    }

    public UserSession(Guid userId, string machineName, DateTime startedAtUtc, Guid? branchId = null, Guid? terminalId = null,
        DateTime? expiresAtUtc = null, SessionClient client = SessionClient.Desktop, string? tokenHash = null)
        : this()
    {
        UserId = Check.Id(userId, "user");
        MachineName = Check.Required(machineName, MachineNameMaxLength, "Computer name");
        StartedAtUtc = startedAtUtc;
        LastActivityAtUtc = startedAtUtc;
        BranchId = Check.OptionalId(branchId);
        TerminalId = Check.OptionalId(terminalId);
        if (expiresAtUtc is { } expires && expires <= startedAtUtc)
        {
            throw new DomainException("A session must end after it starts.");
        }

        ExpiresAtUtc = expiresAtUtc;
        Client = Check.Defined(client, "session client");
        TokenHash = tokenHash is null ? null : Check.Required(tokenHash, TokenHashMaxLength, "Session token");
        if (Client == SessionClient.Api && TokenHash is null)
        {
            throw new DomainException("An API session needs a token.");
        }
    }

    public Guid UserId { get; private set; }
    public Guid? BranchId { get; private set; }
    public Guid? TerminalId { get; private set; }
    public string MachineName { get; private set; }
    public DateTime StartedAtUtc { get; private set; }
    public DateTime LastActivityAtUtc { get; private set; }
    public DateTime? EndedAtUtc { get; private set; }
    public SessionEndReason? EndReason { get; private set; }

    /// <summary>The administrator who ended the session (for <see cref="SessionEndReason.Terminated"/> and access changes).</summary>
    public Guid? EndedByUserId { get; private set; }

    /// <summary>The latest moment the session may be used; null for sessions recorded before session expiry existed.</summary>
    public DateTime? ExpiresAtUtc { get; private set; }
    public SessionClient Client { get; private set; }

    /// <summary>SHA-256 of an API session's bearer token (hex); never the token itself. Null for desktop sessions.</summary>
    public string? TokenHash { get; private set; }

    public bool IsOpen => EndedAtUtc is null;

    public bool HasExpired(DateTime nowUtc) => ExpiresAtUtc is { } expires && nowUtc >= expires;

    public void Touch(DateTime nowUtc) => LastActivityAtUtc = nowUtc > LastActivityAtUtc ? nowUtc : LastActivityAtUtc;

    public void End(DateTime nowUtc, SessionEndReason reason, Guid? endedByUserId = null)
    {
        if (EndedAtUtc is not null)
        {
            return;
        }

        EndedAtUtc = nowUtc < StartedAtUtc ? StartedAtUtc : nowUtc;
        EndReason = Check.Defined(reason, "end reason");
        EndedByUserId = Check.OptionalId(endedByUserId);
    }
}

/// <summary>
/// A restricted action approved by a manager who signed in again on the spot (append-only). Records who asked, who
/// approved, what was approved and why. Never contains the manager's password.
/// </summary>
public sealed class ManagerApproval : Entity, IAppendOnly
{
    public const int PermissionMaxLength = Identity.Permission.CodeMaxLength;
    public const int ActionMaxLength = 100;
    public const int NameMaxLength = 100;
    public const int ReasonMaxLength = 300;
    public const int EntityTypeMaxLength = 50;
    public const int EntityIdMaxLength = 64;
    public const int MachineNameMaxLength = 64;

    private ManagerApproval()
    {
        Permission = string.Empty;
        Action = string.Empty;
        RequestedByName = string.Empty;
        ApprovedByName = string.Empty;
        MachineName = string.Empty;
    }

    public ManagerApproval(DateTime approvedAtUtc, string permission, string action, Guid? requestedByUserId, string requestedByName,
        Guid? requestedByEmployeeId, Guid approvedByUserId, string approvedByName, Guid? approvedByEmployeeId, string? reason,
        string? entityType, string? entityId, string machineName)
        : this()
    {
        ApprovedAtUtc = approvedAtUtc;
        Permission = Check.Required(permission, PermissionMaxLength, "Permission");
        Action = Check.Required(action, ActionMaxLength, "Approved action");
        RequestedByUserId = Check.OptionalId(requestedByUserId);
        RequestedByName = Check.Required(requestedByName, NameMaxLength, "Requested by");
        RequestedByEmployeeId = Check.OptionalId(requestedByEmployeeId);
        ApprovedByUserId = Check.Id(approvedByUserId, "approving manager");
        ApprovedByName = Check.Required(approvedByName, NameMaxLength, "Approved by");
        ApprovedByEmployeeId = Check.OptionalId(approvedByEmployeeId);
        Reason = Check.Optional(reason, ReasonMaxLength, "Reason");
        EntityType = Check.Optional(entityType, EntityTypeMaxLength, "Record type");
        EntityId = Check.Optional(entityId, EntityIdMaxLength, "Record");
        MachineName = Check.Required(machineName, MachineNameMaxLength, "Computer name");
        if (requestedByUserId == approvedByUserId)
        {
            throw new DomainException("A manager cannot approve their own request. Ask another manager.");
        }
    }

    public DateTime ApprovedAtUtc { get; private set; }

    /// <summary>The permission the approving manager holds and lent for this one action.</summary>
    public string Permission { get; private set; }

    /// <summary>What was approved, in plain words ("Unlock account").</summary>
    public string Action { get; private set; }
    public Guid? RequestedByUserId { get; private set; }

    /// <summary>The requesting employee's name and username at the time (kept even if the account changes later).</summary>
    public string RequestedByName { get; private set; }
    public Guid? RequestedByEmployeeId { get; private set; }
    public Guid ApprovedByUserId { get; private set; }
    public string ApprovedByName { get; private set; }
    public Guid? ApprovedByEmployeeId { get; private set; }
    public string? Reason { get; private set; }
    public string? EntityType { get; private set; }
    public string? EntityId { get; private set; }
    public string MachineName { get; private set; }
}

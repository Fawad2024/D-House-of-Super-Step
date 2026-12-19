using System.Text.RegularExpressions;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Identity;

public sealed partial class User : AuditableEntity
{
    public const int MaxFailedLoginAttempts = 5;
    public const int UsernameMinLength = 3;
    public const int UsernameMaxLength = 32;
    public const int DisplayNameMaxLength = 100;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private readonly List<UserRole> _roles = [];
    private readonly List<UserBranch> _branches = [];

    private User()
    {
        Username = string.Empty;
        NormalizedUsername = string.Empty;
        DisplayName = string.Empty;
        PasswordHash = string.Empty;
    }

    public User(string username, string displayName, string passwordHash, Guid roleId, DateTime nowUtc, bool mustChangePassword)
        : this(username, displayName, passwordHash, [roleId], nowUtc, mustChangePassword)
    {
    }

    public User(string username, string displayName, string passwordHash, IEnumerable<Guid> roleIds, DateTime nowUtc, bool mustChangePassword)
    {
        Username = ValidateUsername(username);
        NormalizedUsername = NormalizeUsername(Username);
        DisplayName = ValidateDisplayName(displayName);
        PasswordHash = string.IsNullOrEmpty(passwordHash) ? throw new DomainException("Password hash is required.") : passwordHash;
        SetRoles(roleIds);
        IsActive = true;
        MustChangePassword = mustChangePassword;
        PasswordChangedAtUtc = nowUtc;
    }

    public string Username { get; private set; }
    public string NormalizedUsername { get; private set; }
    public string DisplayName { get; private set; }
    public string PasswordHash { get; private set; }
    /// <summary>The user's roles; the permissions are the union of all of them.</summary>
    public IReadOnlyCollection<UserRole> Roles => _roles;

    /// <summary>The branches the user may work in.</summary>
    public IReadOnlyCollection<UserBranch> Branches => _branches;
    public bool IsActive { get; private set; }
    public bool MustChangePassword { get; private set; }
    public int FailedLoginCount { get; private set; }
    public DateTime? LockoutEndUtc { get; private set; }
    public DateTime? LastLoginUtc { get; private set; }
    public DateTime PasswordChangedAtUtc { get; private set; }

    /// <summary>Preferred colour theme (a personal display preference, not a security setting).</summary>
    public UiTheme Theme { get; private set; } = UiTheme.Light;

    /// <summary>Preferred menu. The advanced menu is only shown when the role also allows it.</summary>
    public NavigationMode NavigationMode { get; private set; } = NavigationMode.Simple;

    /// <summary>Hash of the optional sign-in PIN (never the PIN itself). Null when no PIN is set.</summary>
    public string? PinHash { get; private set; }
    public DateTime? PinSetAtUtc { get; private set; }

    /// <summary>
    /// Hash of the owner recovery key (never the key itself). Only administrators have one; it lets the owner set a
    /// new password when no other administrator can. Each key works once.
    /// </summary>
    public string? RecoveryKeyHash { get; private set; }
    public DateTime? RecoveryKeyCreatedAtUtc { get; private set; }

    public bool HasPin => PinHash is not null;
    public bool HasRecoveryKey => RecoveryKeyHash is not null;

    public static string NormalizeUsername(string username) => username.Trim().ToUpperInvariant();

    public bool IsLockedOut(DateTime nowUtc) => LockoutEndUtc is { } end && end > nowUtc;

    public void RegisterFailedLogin(DateTime nowUtc)
    {
        FailedLoginCount++;
        if (FailedLoginCount >= MaxFailedLoginAttempts)
        {
            LockoutEndUtc = nowUtc + LockoutDuration;
            FailedLoginCount = 0;
        }
    }

    public void RegisterSuccessfulLogin(DateTime nowUtc)
    {
        FailedLoginCount = 0;
        LockoutEndUtc = null;
        LastLoginUtc = nowUtc;
    }

    /// <summary>A correct password typed for something other than a sign-in (unlock, approval): the failure count restarts.</summary>
    public void RegisterCorrectPassword() => FailedLoginCount = 0;

    public void SetPassword(string passwordHash, DateTime nowUtc, bool mustChangePassword)
    {
        if (string.IsNullOrEmpty(passwordHash))
        {
            throw new DomainException("Password hash is required.");
        }

        PasswordHash = passwordHash;
        PasswordChangedAtUtc = nowUtc;
        MustChangePassword = mustChangePassword;
        FailedLoginCount = 0;
        LockoutEndUtc = null;
    }

    /// <summary>Replaces the stored hash with a stronger one for the same password (no other state changes).</summary>
    public void UpgradePasswordHash(string passwordHash) => PasswordHash = passwordHash;

    public void SetPin(string pinHash, DateTime nowUtc)
    {
        PinHash = string.IsNullOrEmpty(pinHash) ? throw new DomainException("PIN hash is required.") : pinHash;
        PinSetAtUtc = nowUtc;
    }

    public void ClearPin()
    {
        PinHash = null;
        PinSetAtUtc = null;
    }

    public void SetRecoveryKey(string recoveryKeyHash, DateTime nowUtc)
    {
        RecoveryKeyHash = string.IsNullOrEmpty(recoveryKeyHash) ? throw new DomainException("Recovery key hash is required.") : recoveryKeyHash;
        RecoveryKeyCreatedAtUtc = nowUtc;
    }

    public void ClearRecoveryKey()
    {
        RecoveryKeyHash = null;
        RecoveryKeyCreatedAtUtc = null;
    }

    public void Activate() => IsActive = true;

    public void Deactivate() => IsActive = false;

    public void Unlock()
    {
        FailedLoginCount = 0;
        LockoutEndUtc = null;
    }

    public void ChangeDisplayName(string displayName) => DisplayName = ValidateDisplayName(displayName);

    public void ChangeUsername(string username)
    {
        Username = ValidateUsername(username);
        NormalizedUsername = NormalizeUsername(Username);
    }

    /// <summary>The user must choose a new password at the next sign-in (the current password keeps working until then).</summary>
    public void RequirePasswordChange() => MustChangePassword = true;

    /// <summary>The first role (by name), for places that show a single role.</summary>
    public Role? PrimaryRole => _roles.Select(r => r.Role).OfType<Role>().OrderBy(r => r.Name, StringComparer.Ordinal).FirstOrDefault();

    public bool HasRole(Guid roleId) => _roles.Any(r => r.RoleId == roleId);

    /// <summary>True when any of the user's roles grants the permission (roles must be loaded).</summary>
    public bool HasPermission(string permission) => _roles.Any(r => r.Role?.HasPermission(permission) == true);

    /// <summary>Replaces all the user's roles with one role.</summary>
    public void ChangeRole(Guid roleId) => SetRoles([roleId]);

    /// <summary>Makes the user's roles exactly <paramref name="roleIds"/> (at least one).</summary>
    public void SetRoles(IEnumerable<Guid> roleIds)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        var wanted = roleIds.Where(id => id != Guid.Empty).ToHashSet();
        if (wanted.Count == 0)
        {
            throw new DomainException("Choose at least one role.");
        }

        _roles.RemoveAll(r => !wanted.Contains(r.RoleId));
        foreach (var roleId in wanted.Where(id => !HasRole(id)))
        {
            _roles.Add(new UserRole(Id, roleId));
        }
    }

    /// <summary>
    /// Makes the user's branches exactly <paramref name="assignments"/> (at least one), each with an optional counter;
    /// <paramref name="defaultBranchId"/> is where the user normally works.
    /// </summary>
    public void SetBranches(IEnumerable<BranchAssignment> assignments, Guid defaultBranchId)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        var wanted = assignments.ToList();
        if (wanted.Count == 0)
        {
            throw new DomainException("Choose at least one branch.");
        }

        if (wanted.Select(a => a.BranchId).Distinct().Count() != wanted.Count)
        {
            throw new DomainException("Each branch can be chosen only once.");
        }

        if (wanted.All(a => a.BranchId != defaultBranchId))
        {
            throw new DomainException("The default branch must be one of the user's branches.");
        }

        _branches.RemoveAll(b => wanted.All(a => a.BranchId != b.BranchId));
        foreach (var assignment in wanted)
        {
            var isDefault = assignment.BranchId == defaultBranchId;
            if (_branches.FirstOrDefault(b => b.BranchId == assignment.BranchId) is { } existing)
            {
                existing.SetDefault(isDefault);
                existing.AssignCounter(assignment.CounterId);
            }
            else
            {
                _branches.Add(new UserBranch(Id, assignment.BranchId, isDefault, assignment.CounterId));
            }
        }
    }

    /// <summary>Lets the user work in a branch; the first branch given becomes the default.</summary>
    public void AllowBranch(Guid branchId, bool isDefault = false)
    {
        var isFirst = _branches.Count == 0;
        if (isDefault || isFirst)
        {
            foreach (var other in _branches)
            {
                other.SetDefault(false);
            }
        }

        var existing = _branches.FirstOrDefault(b => b.BranchId == branchId);
        if (existing is null)
        {
            _branches.Add(new UserBranch(Id, branchId, isDefault || isFirst));
        }
        else if (isDefault)
        {
            existing.SetDefault(true);
        }
    }

    public void SetPreferences(UiTheme theme, NavigationMode navigationMode)
    {
        if (!Enum.IsDefined(theme))
        {
            throw new DomainException("Unknown colour theme.");
        }

        if (!Enum.IsDefined(navigationMode))
        {
            throw new DomainException("Unknown menu mode.");
        }

        Theme = theme;
        NavigationMode = navigationMode;
    }

    /// <summary>Null when <paramref name="username"/> is acceptable, otherwise a message for the user.</summary>
    public static string? CheckUsername(string? username)
    {
        var value = username?.Trim() ?? string.Empty;
        return value.Length is < UsernameMinLength or > UsernameMaxLength || !UsernamePattern().IsMatch(value)
            ? $"Username must be {UsernameMinLength}-{UsernameMaxLength} characters and use only letters, digits, '.', '_' or '-'."
            : null;
    }

    private static string ValidateUsername(string username) =>
        CheckUsername(username) is { } error ? throw new DomainException(error) : username.Trim();

    private static string ValidateDisplayName(string displayName)
    {
        var value = displayName?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.Length > DisplayNameMaxLength)
        {
            throw new DomainException($"Display name is required and must be at most {DisplayNameMaxLength} characters.");
        }

        return value;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex UsernamePattern();
}

using System.Security.Cryptography;
using System.Text;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Services;

public enum LoginStatus
{
    Success,
    InvalidCredentials,
    LockedOut,
    Inactive,
    PinNotAvailable,

    /// <summary>Too many failed attempts on this computer: sign-in is paused for a few minutes.</summary>
    RateLimited,

    /// <summary>The session ended (expired, ended by an administrator, or the account was locked): sign in again.</summary>
    SessionEnded,
}

public sealed record LoginResult(LoginStatus Status, string Message, AuthenticatedUser? User = null)
{
    public bool Succeeded => Status == LoginStatus.Success;

    /// <summary>For an API sign-in: the bearer token, shown once (only its hash is stored).</summary>
    public string? SessionToken { get; init; }
    public DateTime? ExpiresAtUtc { get; init; }
}

public enum SessionState
{
    Active,
    Ended,
}

/// <summary>Whether the signed-in user's session may continue, and if not, why (in plain words).</summary>
public sealed record SessionCheck(SessionState State, string? Message = null)
{
    public bool IsActive => State == SessionState.Active;
}

/// <summary>The operations of <see cref="AuthenticationService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IAuthenticationService
{
    Task<LoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken = default);
    Task<LoginResult> LoginForApiAsync(string username, string password, string clientAddress, CancellationToken cancellationToken = default);
    Task<LoginResult> LoginWithPinAsync(string username, string pin, CancellationToken cancellationToken = default);
    Task<bool> IsPinSignInEnabledAsync(CancellationToken cancellationToken = default);
    Task LogoutAsync(CancellationToken cancellationToken = default);
    Task LogoutAsync(SessionEndReason reason, CancellationToken cancellationToken = default);
    Task<AuthenticatedUser> ChangePasswordAsync(string currentPassword, string newPassword, string confirmPassword,
            CancellationToken cancellationToken = default);
    Task<AuthenticatedUser> SetPinAsync(string currentPassword, string pin, string confirmPin, CancellationToken cancellationToken = default);
    Task<AuthenticatedUser> RemovePinAsync(CancellationToken cancellationToken = default);
    Task<string> CreateRecoveryKeyAsync(string currentPassword, CancellationToken cancellationToken = default);
    Task<string> RecoverAccountAsync(string username, string recoveryKey, string newPassword, string confirmPassword,
            CancellationToken cancellationToken = default);
    Task<SessionCheck> CheckSessionAsync(CancellationToken cancellationToken = default);
    Task RecordScreenLockedAsync(bool automatic, CancellationToken cancellationToken = default);
    Task<LoginResult> UnlockScreenAsync(string secret, bool usePin, CancellationToken cancellationToken = default);
    Task UnlockAccountWithApprovalAsync(string lockedUsername, string managerUsername, string managerPassword, string? reason,
            CancellationToken cancellationToken = default);
    Task<AuthenticatedUser?> ResolveApiSessionAsync(string? token, CancellationToken cancellationToken = default);
}

public sealed class AuthenticationService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    IUserContext userContext,
    ILogger<AuthenticationService> logger) : IAuthenticationService
{
    private const string InvalidCredentialsMessage = "The username or password is incorrect.";
    private const string InvalidPinMessage = "The username or PIN is incorrect, or this account has no PIN. Use your password instead.";
    private const string InvalidRecoveryMessage = "The username or recovery key is incorrect.";
    private const string ApiClientPrefix = "API ";
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Verifies the credentials. On success the caller signs the returned user into its session.
    /// Failed attempts are counted; after <see cref="User.MaxFailedLoginAttempts"/> the account is locked for
    /// <see cref="User.LockoutDuration"/>.
    /// </summary>
    public Task<LoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)
            ? Task.FromResult(new LoginResult(LoginStatus.InvalidCredentials, "Enter your username and password."))
            : SignInAsync(username, password, usePin: false, apiClient: null, cancellationToken);

    /// <summary>
    /// Signs in through the network API with username and password (never a PIN). On success the result carries a
    /// bearer token for the following requests; the session ends after <see cref="SecurityPolicy.ApiIdleTimeout"/>
    /// without use, at the configured session length, at sign-out, or when the user's access changes.
    /// </summary>
    public Task<LoginResult> LoginForApiAsync(string username, string password, string clientAddress, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)
            ? Task.FromResult(new LoginResult(LoginStatus.InvalidCredentials, "Enter your username and password."))
            : SignInAsync(username, password, usePin: false, apiClient: ApiClientPrefix + (string.IsNullOrWhiteSpace(clientAddress) ? "unknown" : clientAddress.Trim()),
                cancellationToken);

    /// <summary>
    /// Signs in with the username and the 6-digit PIN. Only possible when PIN sign-in is turned on, the user has set a
    /// PIN and the role is not administrator-level. Wrong PINs count towards the same lockout as wrong passwords.
    /// </summary>
    public Task<LoginResult> LoginWithPinAsync(string username, string pin, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(pin)
            ? Task.FromResult(new LoginResult(LoginStatus.InvalidCredentials, "Enter your username and PIN."))
            : SignInAsync(username, pin, usePin: true, apiClient: null, cancellationToken);

    /// <summary>Whether the sign-in screen offers PIN sign-in (a setting, readable without a session).</summary>
    public async Task<bool> IsPinSignInEnabledAsync(CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await IsPinSignInEnabledAsync(db, cancellationToken);
    }

    /// <summary>Records the sign-out of the current user and ends the session. The caller then clears its session.</summary>
    public Task LogoutAsync(CancellationToken cancellationToken = default) => LogoutAsync(SessionEndReason.SignedOut, cancellationToken);

    /// <summary>Ends the current session for the given reason (signed out, or the application was closed).</summary>
    public async Task LogoutAsync(SessionEndReason reason, CancellationToken cancellationToken = default)
    {
        if (userContext.CurrentUser is not { } user)
        {
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        if (user.SessionId is { } sessionId && await db.UserSessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken) is { } session)
        {
            session.End(now, reason);
        }

        AuditTrail.Record(db, now, user, AuditActions.Logout, nameof(User), user.UserId.ToString(),
            reason == SessionEndReason.SignedOut ? null : "The application was closed.");
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("User {Username} signed out ({Reason})", user.Username, reason);
    }

    /// <summary>Changes the current user's own password and returns the refreshed session identity.</summary>
    public async Task<AuthenticatedUser> ChangePasswordAsync(string currentPassword, string newPassword, string confirmPassword,
        CancellationToken cancellationToken = default)
    {
        var current = userContext.DemandAuthenticated();
        if (newPassword != confirmPassword)
        {
            throw new AppValidationException("The new passwords do not match.");
        }

        if (newPassword == currentPassword)
        {
            throw new AppValidationException("The new password must be different from the current password.");
        }

        PasswordPolicy.Validate(newPassword, current.Username);

        await using var db = dbFactory.CreateDbContext();
        var user = await LoadCurrentUserAsync(db, current, currentPassword, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        user.SetPassword(passwordHasher.Hash(newPassword), now, mustChangePassword: false);
        AuditTrail.Record(db, now, current, AuditActions.PasswordChanged, nameof(User), user.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("User {Username} changed their password", user.Username);
        return Refresh(user, current);
    }

    /// <summary>Sets (or replaces) the current user's sign-in PIN. Needs the current password.</summary>
    public async Task<AuthenticatedUser> SetPinAsync(string currentPassword, string pin, string confirmPin, CancellationToken cancellationToken = default)
    {
        var current = userContext.DemandAuthenticated();
        if (!current.CanUsePin)
        {
            throw new PermissionDeniedException("Administrators and managers of settings must always sign in with their password.");
        }

        if (current.MustChangePassword)
        {
            throw new AppValidationException("Choose your own password first.");
        }

        if (PinPolicy.Check(pin) is { } error)
        {
            throw new AppValidationException(error);
        }

        if (pin != confirmPin)
        {
            throw new AppValidationException("The two PINs are not the same.");
        }

        await using var db = dbFactory.CreateDbContext();
        if (!await IsPinSignInEnabledAsync(db, cancellationToken))
        {
            throw new AppValidationException("Sign-in with a PIN is turned off. An administrator can turn it on in Settings.");
        }

        var user = await LoadCurrentUserAsync(db, current, currentPassword, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        user.SetPin(passwordHasher.Hash(pin), now);
        AuditTrail.Record(db, now, current, AuditActions.PinSet, nameof(User), user.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        return Refresh(user, current);
    }

    public async Task<AuthenticatedUser> RemovePinAsync(CancellationToken cancellationToken = default)
    {
        var current = userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var user = await LoadUserAsync(db, current.UserId, cancellationToken);
        if (user.HasPin)
        {
            user.ClearPin();
            AuditTrail.Record(db, timeProvider.GetUtcNow().UtcDateTime, current, AuditActions.PinRemoved, nameof(User), user.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
        }

        return Refresh(user, current);
    }

    /// <summary>
    /// Creates a new owner recovery key for the signed-in administrator (the old one stops working). Needs the current
    /// password. The key is returned once and only its hash is stored.
    /// </summary>
    public async Task<string> CreateRecoveryKeyAsync(string currentPassword, CancellationToken cancellationToken = default)
    {
        var current = userContext.Demand(Permissions.UsersManage);
        await using var db = dbFactory.CreateDbContext();
        var user = await LoadCurrentUserAsync(db, current, currentPassword, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var key = RecoveryKey.Generate();
        user.SetRecoveryKey(passwordHasher.Hash(RecoveryKey.Normalize(key)!), now);
        AuditTrail.Record(db, now, current, AuditActions.RecoveryKeyCreated, nameof(User), user.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("User {Username} created a new recovery key", user.Username);
        return key;
    }

    /// <summary>
    /// Owner recovery: an administrator who forgot the password sets a new one with the recovery key written down at
    /// setup. The key works once; a new key is returned and must be written down again. Wrong keys count towards the
    /// lockout. There is no other way in: no master password and no developer access.
    /// </summary>
    public async Task<string> RecoverAccountAsync(string username, string recoveryKey, string newPassword, string confirmPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(recoveryKey))
        {
            throw new AppValidationException("Enter the administrator username and the recovery key.");
        }

        if (newPassword != confirmPassword)
        {
            throw new AppValidationException("The new passwords do not match.");
        }

        PasswordPolicy.Validate(newPassword, username);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var normalizedKey = RecoveryKey.Normalize(recoveryKey);
        await using var db = dbFactory.CreateDbContext();
        if (await SignInGuard.IsComputerPausedAsync(db, now, cancellationToken) is { } pause)
        {
            RecordAttempt(db, now, username, null, SignInMethod.RecoveryKey, succeeded: false, "RateLimited");
            await db.SaveChangesAsync(cancellationToken);
            throw new AppValidationException(pause);
        }

        var user = await FindUserAsync(db, username, cancellationToken);
        var eligible = user is { IsActive: true, HasRecoveryKey: true } && user.HasPermission(Permissions.UsersManage);

        if (!eligible)
        {
            passwordHasher.Verify(SignInGuard.DummyHash(passwordHasher), normalizedKey ?? recoveryKey);
            RecordAttempt(db, now, username, user?.Id, SignInMethod.RecoveryKey, succeeded: false, user is null ? "UnknownUser" : "NotEligible");
            AuditTrail.Record(db, now, user?.Id, user?.Username ?? username.Trim(), AuditActions.AccountRecoveryFailed,
                details: user is null ? "Unknown username." : "Account cannot be recovered with a key (not an active administrator with a key).");
            await db.SaveChangesAsync(cancellationToken);
            throw new AppValidationException(InvalidRecoveryMessage);
        }

        if (user!.IsLockedOut(now))
        {
            RecordAttempt(db, now, username, user.Id, SignInMethod.RecoveryKey, succeeded: false, "LockedOut");
            await db.SaveChangesAsync(cancellationToken);
            throw new AppValidationException(LockedMessage(user, now));
        }

        if (normalizedKey is null || passwordHasher.Verify(user.RecoveryKeyHash!, normalizedKey) == PasswordVerificationResult.Failed)
        {
            user.RegisterFailedLogin(now);
            var locked = user.IsLockedOut(now);
            RecordAttempt(db, now, username, user.Id, SignInMethod.RecoveryKey, succeeded: false, locked ? "LockedOut" : "InvalidCredentials");
            AuditTrail.Record(db, now, user.Id, user.Username, AuditActions.AccountRecoveryFailed, nameof(User), user.Id.ToString(),
                locked ? "Wrong recovery key; account locked." : "Wrong recovery key.");
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Account recovery failed for {Username}", user.Username);
            throw new AppValidationException(locked ? LockedMessage(user, now) : InvalidRecoveryMessage);
        }

        var newKey = RecoveryKey.Generate();
        user.SetPassword(passwordHasher.Hash(newPassword), now, mustChangePassword: false);
        user.SetRecoveryKey(passwordHasher.Hash(RecoveryKey.Normalize(newKey)!), now);
        RecordAttempt(db, now, username, user.Id, SignInMethod.RecoveryKey, succeeded: true, "AccountRecovered");
        AuditTrail.Record(db, now, user.Id, user.Username, AuditActions.AccountRecovered, nameof(User), user.Id.ToString(),
            "Password set with the owner recovery key; a new recovery key was issued.");
        await db.SaveChangesAsync(cancellationToken);
        logger.LogWarning("Account {Username} was recovered with the owner recovery key", user.Username);
        return newKey;
    }

    internal static AuthenticatedUser ToAuthenticatedUser(User user)
    {
        var roles = user.Roles.Select(r => r.Role ?? throw new InvalidOperationException("User roles were not loaded.")).ToList();
        return new AuthenticatedUser(
            user.Id,
            user.Username,
            user.DisplayName,
            string.Join(", ", roles.Select(r => r.Name).Order(StringComparer.Ordinal)),
            PermissionsOf(user),
            user.MustChangePassword)
        {
            Theme = user.Theme,
            NavigationMode = user.NavigationMode,
            HasPin = user.HasPin,
            HasRecoveryKey = user.HasRecoveryKey,
            IsOwner = AccessControl.IsOwner(user),
        };
    }

    private async Task<LoginResult> SignInAsync(string username, string secret, bool usePin, string? apiClient, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var invalid = usePin ? InvalidPinMessage : InvalidCredentialsMessage;
        var method = usePin ? "PIN" : "password";
        var signInMethod = usePin ? SignInMethod.Pin : SignInMethod.Password;
        var machine = apiClient is null ? BranchContext.MachineName : Truncate(apiClient, LoginHistory.MachineNameMaxLength);

        await using var db = dbFactory.CreateDbContext();
        if (usePin && !await IsPinSignInEnabledAsync(db, cancellationToken))
        {
            return new LoginResult(LoginStatus.PinNotAvailable, "Sign-in with a PIN is turned off. Use your password.");
        }

        if (await SignInGuard.IsComputerPausedAsync(db, now, cancellationToken, machine) is { } pause)
        {
            SignInGuard.Record(db, now, username, null, "RateLimited", method: signInMethod, machineName: machine);
            AuditTrail.Record(db, now, (Guid?)null, username.Trim(), AuditActions.SignInRateLimited, details: $"Attempt refused on {machine}.");
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Sign-in paused on {Machine} after repeated failures", machine);
            return new LoginResult(LoginStatus.RateLimited, pause);
        }

        void RecordAttempt(IAppDbContext context, DateTime at, string attempted, Guid? userId, SignInMethod how, bool succeeded, string result,
            Guid? sessionId = null) =>
            SignInGuard.Record(context, at, attempted, userId, result, succeeded, how, sessionId, machine);

        var user = await FindUserAsync(db, username, cancellationToken);
        if (user is null)
        {
            // Spend the same time as a real verification so response time does not reveal which usernames exist.
            passwordHasher.Verify(SignInGuard.DummyHash(passwordHasher), secret);
            RecordAttempt(db, now, username, null, signInMethod, succeeded: false, "UnknownUser");
            AuditTrail.Record(db, now, (Guid?)null, username.Trim(), AuditActions.LoginFailed, details: $"Unknown username ({method}).");
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Login failed for unknown username {Username}", username.Trim());
            return new LoginResult(LoginStatus.InvalidCredentials, invalid);
        }

        if (user.IsLockedOut(now))
        {
            RecordAttempt(db, now, username, user.Id, signInMethod, succeeded: false, "LockedOut");
            AuditTrail.Record(db, now, user.Id, user.Username, AuditActions.LoginFailed, nameof(User), user.Id.ToString(), "Account is locked.");
            await db.SaveChangesAsync(cancellationToken);
            return new LoginResult(LoginStatus.LockedOut, LockedMessage(user, now));
        }

        if (usePin && (!user.HasPin || !PinPolicy.IsAllowedFor(PermissionsOf(user)) || user.MustChangePassword))
        {
            passwordHasher.Verify(SignInGuard.DummyHash(passwordHasher), secret);
            RecordAttempt(db, now, username, user.Id, signInMethod, succeeded: false, "PinNotAvailable");
            AuditTrail.Record(db, now, user.Id, user.Username, AuditActions.LoginFailed, nameof(User), user.Id.ToString(),
                "PIN sign-in is not available for this account.");
            await db.SaveChangesAsync(cancellationToken);
            return new LoginResult(LoginStatus.InvalidCredentials, invalid);
        }

        var verification = passwordHasher.Verify(usePin ? user.PinHash! : user.PasswordHash, secret);
        if (verification == PasswordVerificationResult.Failed)
        {
            user.RegisterFailedLogin(now);
            var locked = user.IsLockedOut(now);
            RecordAttempt(db, now, username, user.Id, signInMethod, succeeded: false, locked ? "LockedOut" : "InvalidCredentials");
            AuditTrail.Record(db, now, user.Id, user.Username, locked ? AuditActions.LoginLockedOut : AuditActions.LoginFailed,
                nameof(User), user.Id.ToString(), locked ? "Too many failed attempts; account locked." : $"Wrong {method}.");
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Login failed for {Username} ({Method}). Locked: {Locked}", user.Username, method, locked);
            return locked
                ? new LoginResult(LoginStatus.LockedOut, LockedMessage(user, now))
                : new LoginResult(LoginStatus.InvalidCredentials, invalid);
        }

        if (!user.IsActive)
        {
            RecordAttempt(db, now, username, user.Id, signInMethod, succeeded: false, "Inactive");
            AuditTrail.Record(db, now, user.Id, user.Username, AuditActions.LoginFailed, nameof(User), user.Id.ToString(), "Account is deactivated.");
            await db.SaveChangesAsync(cancellationToken);
            return new LoginResult(LoginStatus.Inactive, "This account has been deactivated. Please contact your administrator.");
        }

        var previousLogin = user.LastLoginUtc;
        user.RegisterSuccessfulLogin(now);
        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            if (usePin)
            {
                user.SetPin(passwordHasher.Hash(secret), user.PinSetAtUtc ?? now);
            }
            else
            {
                user.UpgradePasswordHash(passwordHasher.Hash(secret));
            }
        }

        var policy = await SecurityPolicy.ReadAsync(db, cancellationToken);
        var branch = await BranchContext.FindAsync(db, tracking: false, cancellationToken);
        var terminalMachine = Workstation.TerminalMatch;
        var terminalId = apiClient is null
            ? await db.Terminals.Where(t => t.NormalizedMachineName == terminalMachine).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(cancellationToken)
            : null;
        // A desktop in network mode signs in through the API: its desktop session gets a token for the following requests.
        var token = apiClient is null && !Workstation.IsRemote ? null : NewToken();
        var expires = now + policy.SessionLifetime;
        var session = new UserSession(user.Id, Truncate(machine, UserSession.MachineNameMaxLength), now, branch?.Branch.Id, terminalId, expires,
            apiClient is null ? SessionClient.Desktop : SessionClient.Api, token is null ? null : HashToken(token));
        db.UserSessions.Add(session);
        RecordAttempt(db, now, username, user.Id, signInMethod, succeeded: true, "Success", session.Id);
        AuditTrail.Record(db, now, user.Id, user.Username, AuditActions.LoginSucceeded, nameof(User), user.Id.ToString(),
            usePin ? "Signed in with PIN." : apiClient is null ? null : $"Signed in through the network API ({machine}).");
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("User {Username} signed in ({Method}{Client})", user.Username, method, apiClient is null ? string.Empty : ", API");

        return new LoginResult(LoginStatus.Success, "Signed in.",
            ToAuthenticatedUser(user) with { PreviousLoginUtc = previousLogin, SessionId = session.Id })
        {
            SessionToken = token,
            ExpiresAtUtc = expires,
        };
    }

    /// <summary>
    /// Checks that the desktop session may continue and records that it is in use. A session ends when it reaches its
    /// configured length, when an administrator ends it, or when the user's roles, permissions, branches, password or
    /// status change; the desktop then returns to the sign-in screen with the message.
    /// </summary>
    public async Task<SessionCheck> CheckSessionAsync(CancellationToken cancellationToken = default)
    {
        if (userContext.CurrentUser is not { } current)
        {
            return new SessionCheck(SessionState.Ended, "You are not signed in.");
        }

        if (current.SessionId is not { } sessionId)
        {
            return new SessionCheck(SessionState.Active);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var session = await db.UserSessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
        if (session is null)
        {
            return new SessionCheck(SessionState.Ended, "Your session no longer exists. Please sign in again.");
        }

        if (!session.IsOpen)
        {
            return new SessionCheck(SessionState.Ended, EndedMessage(session.EndReason));
        }

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == current.UserId, cancellationToken);
        if (user is not { IsActive: true })
        {
            session.End(now, SessionEndReason.AccessChanged);
            await db.SaveChangesAsync(cancellationToken);
            return new SessionCheck(SessionState.Ended, EndedMessage(SessionEndReason.AccessChanged));
        }

        if (session.HasExpired(now))
        {
            session.End(now, SessionEndReason.Expired);
            AuditTrail.Record(db, now, current, AuditActions.SessionExpired, nameof(UserSession), session.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Session of {Username} expired", current.Username);
            return new SessionCheck(SessionState.Ended, EndedMessage(SessionEndReason.Expired));
        }

        if (now - session.LastActivityAtUtc >= TouchInterval)
        {
            session.Touch(now);
            await db.SaveChangesAsync(cancellationToken);
        }

        return new SessionCheck(SessionState.Active);
    }

    /// <summary>Records that the screen was locked (automatically after inactivity, or by the user).</summary>
    public async Task RecordScreenLockedAsync(bool automatic, CancellationToken cancellationToken = default)
    {
        var current = userContext.DemandAuthenticated();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        AuditTrail.Record(db, now, current, AuditActions.ScreenLocked, nameof(User), current.UserId.ToString(),
            automatic ? "Locked automatically after inactivity." : "Locked by the user.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Unlocks the locked screen with the signed-in user's password (or PIN, where allowed). Wrong entries count towards
    /// the account lockout; when the account locks, the session ends and the result is <see cref="LoginStatus.SessionEnded"/>.
    /// </summary>
    public async Task<LoginResult> UnlockScreenAsync(string secret, bool usePin, CancellationToken cancellationToken = default)
    {
        var current = userContext.DemandAuthenticated();
        if (string.IsNullOrEmpty(secret))
        {
            return new LoginResult(LoginStatus.InvalidCredentials, usePin ? "Enter your PIN." : "Enter your password.");
        }

        var check = await CheckSessionAsync(cancellationToken);
        if (!check.IsActive)
        {
            return new LoginResult(LoginStatus.SessionEnded, check.Message ?? "Please sign in again.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        if (await SignInGuard.IsComputerPausedAsync(db, now, cancellationToken) is { } pause)
        {
            SignInGuard.Record(db, now, current.Username, current.UserId, "Unlock:RateLimited");
            await db.SaveChangesAsync(cancellationToken);
            return new LoginResult(LoginStatus.RateLimited, pause);
        }

        var user = await LoadUserAsync(db, current.UserId, cancellationToken);
        var pinAllowed = usePin && user.HasPin && PinPolicy.IsAllowedFor(PermissionsOf(user)) && await IsPinSignInEnabledAsync(db, cancellationToken);
        if (usePin && !pinAllowed)
        {
            return new LoginResult(LoginStatus.PinNotAvailable, "Use your password to unlock.");
        }

        var method = usePin ? SignInMethod.Pin : SignInMethod.Password;
        if (passwordHasher.Verify(usePin ? user.PinHash! : user.PasswordHash, secret) == PasswordVerificationResult.Failed)
        {
            user.RegisterFailedLogin(now);
            var locked = user.IsLockedOut(now);
            SignInGuard.Record(db, now, user.Username, user.Id, locked ? "Unlock:LockedOut" : "Unlock:InvalidCredentials", method: method);
            AuditTrail.Record(db, now, current, AuditActions.ScreenUnlockFailed, nameof(User), user.Id.ToString(),
                locked ? "Too many wrong entries; account locked and signed out." : null);
            if (locked && current.SessionId is { } sessionId &&
                await db.UserSessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken) is { } session)
            {
                session.End(now, SessionEndReason.LockedOut);
            }

            await db.SaveChangesAsync(cancellationToken);
            return locked
                ? new LoginResult(LoginStatus.SessionEnded, LockedMessage(user, now))
                : new LoginResult(LoginStatus.InvalidCredentials, usePin ? "The PIN is incorrect." : "The password is incorrect.");
        }

        user.RegisterCorrectPassword();
        SignInGuard.Record(db, now, user.Username, user.Id, "Unlock:Success", succeeded: true, method: method, sessionId: current.SessionId);
        AuditTrail.Record(db, now, current, AuditActions.ScreenUnlocked, nameof(User), user.Id.ToString(), usePin ? "With PIN." : null);
        await db.SaveChangesAsync(cancellationToken);
        return new LoginResult(LoginStatus.Success, "Unlocked.", Refresh(user, current));
    }

    /// <summary>
    /// At the sign-in screen: a manager who holds <see cref="Permissions.UsersUnlock"/> signs in on the spot to unlock
    /// a colleague's account that was locked after wrong passwords. The password is unchanged. The approval records
    /// the locked employee and the approving manager. A manager can only unlock accounts with no more access than theirs.
    /// </summary>
    public async Task UnlockAccountWithApprovalAsync(string lockedUsername, string managerUsername, string managerPassword, string? reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(lockedUsername))
        {
            throw new AppValidationException("Enter the username of the locked account.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var target = await FindUserAsync(db, lockedUsername, cancellationToken);
        var requesterName = target is null ? lockedUsername.Trim() : $"{target.DisplayName} ({target.Username})";
        var outcome = await ManagerApprovals.VerifyAsync(db, passwordHasher, now,
            new ManagerApprovalRequest(Permissions.UsersUnlock, "Unlock account", managerUsername, managerPassword, reason)
            {
                EntityType = nameof(User),
                EntityId = target?.Id.ToString(),
            },
            target?.Id, requesterName, cancellationToken);
        if (outcome.Approval is null)
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            throw new AppValidationException(outcome.Error!);
        }

        if (target is null || (!target.IsLockedOut(now) && target.FailedLoginCount == 0))
        {
            throw new AppValidationException(target is null ? "There is no account with that username." : "That account is not locked.");
        }

        if (!AccessControl.PermissionsOf(target).IsSubsetOf(AccessControl.PermissionsOf(outcome.Manager!)) ||
            (AccessControl.IsOwner(target) && !AccessControl.IsOwner(outcome.Manager!)))
        {
            throw new PermissionDeniedException("This account has access that the manager does not have. Ask the owner to unlock it.");
        }

        target.Unlock();
        AuditTrail.Record(db, now, outcome.Manager!.Id, outcome.Manager.Username, AuditActions.UserUnlocked, nameof(User), target.Id.ToString(),
            $"User '{target.Username}' unlocked at the sign-in screen with manager approval.");
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{Manager} unlocked {Username} with manager approval", outcome.Manager.Username, target.Username);
    }

    /// <summary>
    /// The signed-in user of an API request, from its bearer token, with the permissions as stored now. Null when the
    /// token is unknown, the session has ended or expired, or the account is disabled.
    /// </summary>
    public async Task<AuthenticatedUser?> ResolveApiSessionAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var hash = HashToken(token.Trim());
        await using var db = dbFactory.CreateDbContext();
        var session = await db.UserSessions.SingleOrDefaultAsync(s => s.TokenHash == hash, cancellationToken);
        if (session is not { IsOpen: true })
        {
            return null;
        }

        var user = await db.Users.AsNoTracking().Include(u => u.Roles).ThenInclude(r => r.Role!).ThenInclude(r => r.Permissions)
            .SingleOrDefaultAsync(u => u.Id == session.UserId, cancellationToken);
        if (user is not { IsActive: true })
        {
            session.End(now, SessionEndReason.AccessChanged);
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }

        // Desktop sessions of network computers follow the desktop rules (screen lock, session length); API sessions also end when idle.
        if (session.HasExpired(now) || (session.Client == SessionClient.Api && now - session.LastActivityAtUtc >= SecurityPolicy.ApiIdleTimeout))
        {
            session.End(now, SessionEndReason.Expired);
            AuditTrail.Record(db, now, user.Id, user.Username, AuditActions.SessionExpired, nameof(UserSession), session.Id.ToString(),
                session.Client == SessionClient.Api ? "Network API session." : "Network desktop session.");
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }

        if (now - session.LastActivityAtUtc >= TouchInterval)
        {
            session.Touch(now);
            await db.SaveChangesAsync(cancellationToken);
        }

        return ToAuthenticatedUser(user) with { SessionId = session.Id };
    }

    /// <summary>The message shown when a session has ended, by reason.</summary>
    public static string EndedMessage(SessionEndReason? reason) => reason switch
    {
        SessionEndReason.Expired => "Your session has expired. Please sign in again.",
        SessionEndReason.Terminated => "An administrator ended your session. Please sign in again.",
        SessionEndReason.AccessChanged => "Your account was changed by an administrator. Please sign in again to continue with your current access.",
        SessionEndReason.LockedOut => "Your account was locked after too many wrong entries. Please sign in again later or ask a manager.",
        _ => "Your session has ended. Please sign in again.",
    };

    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Truncate(string value, int max) => value.Length > max ? value[..max] : value;

    private static async Task<bool> IsPinSignInEnabledAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        AppSettingsStore.ParseBool(await AppSettingsStore.ReadAsync(db, [AppSettingKeys.PinSignInEnabled], cancellationToken),
            AppSettingKeys.PinSignInEnabled);

    private static Task<User?> FindUserAsync(IAppDbContext db, string username, CancellationToken cancellationToken)
    {
        var normalized = User.NormalizeUsername(username);
        return db.Users.Include(u => u.Roles).ThenInclude(r => r.Role!).ThenInclude(r => r.Permissions)
            .SingleOrDefaultAsync(u => u.NormalizedUsername == normalized, cancellationToken);
    }

    private static async Task<User> LoadUserAsync(IAppDbContext db, Guid userId, CancellationToken cancellationToken) =>
        await db.Users.Include(u => u.Roles).ThenInclude(r => r.Role!).ThenInclude(r => r.Permissions)
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
        ?? throw new NotFoundException("Your user account no longer exists.");

    private async Task<User> LoadCurrentUserAsync(IAppDbContext db, AuthenticatedUser current, string currentPassword, CancellationToken cancellationToken)
    {
        var user = await LoadUserAsync(db, current.UserId, cancellationToken);
        if (string.IsNullOrEmpty(currentPassword) || passwordHasher.Verify(user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
        {
            throw new AppValidationException("The current password is incorrect.");
        }

        return user;
    }

    /// <summary>The union of the permissions of all the user's roles (roles must be loaded).</summary>
    internal static HashSet<string> PermissionsOf(User user) => AccessControl.PermissionsOf(user);

    private static AuthenticatedUser Refresh(User user, AuthenticatedUser current) =>
        ToAuthenticatedUser(user) with { PreviousLoginUtc = current.PreviousLoginUtc, SessionId = current.SessionId };

    /// <summary>Adds a row to the sign-in history of this computer (saved with the rest of the attempt). Never stores the secret.</summary>
    private static void RecordAttempt(IAppDbContext db, DateTime now, string usernameAttempted, Guid? userId, SignInMethod method, bool succeeded,
        string result, Guid? sessionId = null) =>
        SignInGuard.Record(db, now, usernameAttempted, userId, result, succeeded, method, sessionId);

    private static string LockedMessage(User user, DateTime now)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling((user.LockoutEndUtc!.Value - now).TotalMinutes));
        return $"This account is locked after too many failed attempts. Try again in {minutes} minute(s) or ask an administrator to reset the password.";
    }
}

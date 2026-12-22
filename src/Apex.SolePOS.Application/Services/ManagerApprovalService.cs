using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Services;

/// <summary>A manager's credentials given on the spot to approve one restricted action.</summary>
public sealed record ManagerApprovalRequest(string Permission, string Action, string ManagerUsername, string ManagerPassword, string? Reason)
{
    public string? EntityType { get; init; }
    public string? EntityId { get; init; }
}

/// <summary>Proof that a manager approved an action; the caller stores <see cref="ApprovalId"/> with the action.</summary>
public sealed record ManagerApprovalReceipt(Guid ApprovalId, Guid ManagerUserId, string ManagerName, DateTime ApprovedAtUtc);

public sealed record ManagerApprovalItem(DateTime ApprovedAtUtc, string Action, string Permission, string RequestedByName, string ApprovedByName,
    string? Reason, string MachineName);

/// <summary>The operations of <see cref="ManagerApprovalService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IManagerApprovalService
{
    Task<ManagerApprovalReceipt> ApproveAsync(ManagerApprovalRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ManagerApprovalItem>> GetRecentAsync(int take = 200, CancellationToken cancellationToken = default);
}

/// <summary>
/// Manager re-authentication for restricted actions: a manager who holds the permission types their username and
/// password on the requesting employee's screen. Each approval is stored (append-only) with the requesting employee,
/// the approving manager, the action and the reason. Wrong passwords count towards the manager's lockout and the
/// computer's sign-in limit. A PIN is never accepted for an approval.
/// </summary>
public sealed class ManagerApprovalService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    IUserContext userContext,
    ILogger<ManagerApprovalService> logger) : IManagerApprovalService
{
    /// <summary>Approves <paramref name="request"/> for the signed-in user, who does not hold the permission themselves.</summary>
    public async Task<ManagerApprovalReceipt> ApproveAsync(ManagerApprovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var requester = userContext.DemandAuthenticated();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var outcome = await ManagerApprovals.VerifyAsync(db, passwordHasher, now, request, requester.UserId, $"{requester.DisplayName} ({requester.Username})",
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (outcome.Approval is not { } approval)
        {
            logger.LogWarning("Manager approval for {Action} refused for {Username}", request.Action, requester.Username);
            throw new AppValidationException(outcome.Error!);
        }

        logger.LogInformation("{Manager} approved {Action} for {Username}", approval.ApprovedByName, request.Action, requester.Username);
        return new ManagerApprovalReceipt(approval.Id, approval.ApprovedByUserId, approval.ApprovedByName, approval.ApprovedAtUtc);
    }

    /// <summary>Recent approvals, most recent first (for reviewing who approved what).</summary>
    public async Task<IReadOnlyList<ManagerApprovalItem>> GetRecentAsync(int take = 200, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.AuditLogView);
        take = Math.Clamp(take, 1, 1000);
        await using var db = dbFactory.CreateDbContext();
        return await db.ManagerApprovals.AsNoTracking().OrderByDescending(a => a.ApprovedAtUtc).Take(take)
            .Select(a => new ManagerApprovalItem(a.ApprovedAtUtc, a.Action, a.Permission, a.RequestedByName, a.ApprovedByName, a.Reason, a.MachineName))
            .ToListAsync(cancellationToken);
    }
}

internal sealed record ApprovalOutcome(ManagerApproval? Approval, User? Manager, string? Error);

internal static class ManagerApprovals
{
    public const string RefusedMessage = "The manager's username or password is incorrect, or the manager may not approve this.";

    /// <summary>
    /// Checks the manager's credentials and permission and adds either the approval or the refusal records to
    /// <paramref name="db"/> (the caller saves them, also when refused).
    /// </summary>
    public static async Task<ApprovalOutcome> VerifyAsync(IAppDbContext db, IPasswordHasher passwordHasher, DateTime now,
        ManagerApprovalRequest request, Guid? requesterId, string requesterName, CancellationToken cancellationToken)
    {
        if (!Permissions.All.ContainsKey(request.Permission))
        {
            throw new ArgumentException($"Unknown permission '{request.Permission}'.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ManagerUsername) || string.IsNullOrEmpty(request.ManagerPassword))
        {
            return new ApprovalOutcome(null, null, "The manager must enter their username and password.");
        }

        if (await SignInGuard.IsComputerPausedAsync(db, now, cancellationToken) is { } pause)
        {
            SignInGuard.Record(db, now, request.ManagerUsername, null, "Approval:RateLimited");
            return new ApprovalOutcome(null, null, pause);
        }

        var normalized = User.NormalizeUsername(request.ManagerUsername);
        var manager = await db.Users.Include(u => u.Roles).ThenInclude(r => r.Role!).ThenInclude(r => r.Permissions)
            .SingleOrDefaultAsync(u => u.NormalizedUsername == normalized, cancellationToken);
        string? failure = null;
        if (manager is null)
        {
            passwordHasher.Verify(SignInGuard.DummyHash(passwordHasher), request.ManagerPassword);
            failure = "UnknownUser";
        }
        else if (manager.IsLockedOut(now))
        {
            failure = "LockedOut";
        }
        else if (passwordHasher.Verify(manager.PasswordHash, request.ManagerPassword) == PasswordVerificationResult.Failed)
        {
            manager.RegisterFailedLogin(now);
            failure = manager.IsLockedOut(now) ? "LockedOut" : "InvalidCredentials";
        }
        else if (!manager.IsActive || manager.MustChangePassword)
        {
            failure = "Inactive";
        }
        else if (manager.Id == requesterId)
        {
            failure = "SelfApproval";
        }
        else if (!AccessControl.PermissionsOf(manager).Contains(request.Permission))
        {
            failure = "NotPermitted";
        }

        if (failure is not null)
        {
            SignInGuard.Record(db, now, request.ManagerUsername, manager?.Id, $"Approval:{failure}");
            AuditTrail.Record(db, now, requesterId, requesterName, AuditActions.ManagerApprovalRefused, request.EntityType, request.EntityId,
                $"{request.Action}: approval by '{request.ManagerUsername.Trim()}' refused ({failure}).").With(reason: request.Reason);
            var message = failure switch
            {
                "SelfApproval" => "You cannot approve your own request. Ask another manager.",
                "LockedOut" => "The manager's account is locked after too many wrong passwords. Ask another manager.",
                _ => RefusedMessage,
            };
            return new ApprovalOutcome(null, manager, message);
        }

        manager!.RegisterCorrectPassword();
        var managerEmployee = await db.Employees.AsNoTracking().Where(e => e.UserId == manager.Id).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(cancellationToken);
        var requesterEmployee = requesterId is { } rid
            ? await db.Employees.AsNoTracking().Where(e => e.UserId == rid).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(cancellationToken)
            : null;
        var approval = Guard.Domain(() => new ManagerApproval(now, request.Permission, request.Action, requesterId, requesterName, requesterEmployee,
            manager.Id, $"{manager.DisplayName} ({manager.Username})", managerEmployee, request.Reason, request.EntityType, request.EntityId,
            BranchContext.MachineName));
        db.ManagerApprovals.Add(approval);
        SignInGuard.Record(db, now, request.ManagerUsername, manager.Id, "Approval:Success", succeeded: true);
        // The person who asked is the user of the entry; the manager is recorded as the approver.
        var requesterUsername = requesterId is { } who
            ? await db.Users.AsNoTracking().Where(u => u.Id == who).Select(u => u.Username).FirstOrDefaultAsync(cancellationToken)
            : null;
        AuditTrail.Record(db, now, requesterId, requesterUsername ?? requesterName, AuditActions.ManagerApprovalGranted, nameof(ManagerApproval), approval.Id.ToString(),
                $"{request.Action} for {requesterName}, approved by {approval.ApprovedByName}.")
            .With(newValues: AuditValues.Of(("Permission", request.Permission), ("For", request.EntityType is null ? null : $"{request.EntityType} {request.EntityId}")),
                reason: request.Reason, approvedByUserId: manager.Id, approvedBy: approval.ApprovedByName);
        return new ApprovalOutcome(approval, manager, null);
    }
}

/// <summary>Protection shared by sign-in, screen unlock and approvals: the per-computer pause and the sign-in history.</summary>
internal static class SignInGuard
{
    private static readonly Lock s_dummyHashGate = new();
    private static string? s_dummyHash;

    /// <summary>
    /// Null when sign-in may be attempted on this computer; otherwise the message to show. After
    /// <see cref="SecurityPolicy.MachineFailureLimit"/> failed attempts (any usernames) within
    /// <see cref="SecurityPolicy.MachineFailureWindow"/>, attempts are refused without checking the password until the
    /// oldest of those failures is older than the window. This slows down guessing across many usernames, which the
    /// per-account lockout alone does not.
    /// </summary>
    public static async Task<string?> IsComputerPausedAsync(IAppDbContext db, DateTime now, CancellationToken cancellationToken,
        string? machineName = null)
    {
        var machine = machineName ?? BranchContext.MachineName;
        var since = now - SecurityPolicy.MachineFailureWindow;
        var failures = await db.LoginHistories.AsNoTracking()
            .Where(l => l.MachineName == machine && !l.Succeeded && l.OccurredAtUtc > since && !l.Result.EndsWith("RateLimited"))
            .OrderByDescending(l => l.OccurredAtUtc)
            .Select(l => l.OccurredAtUtc)
            .Take(SecurityPolicy.MachineFailureLimit)
            .ToListAsync(cancellationToken);
        if (failures.Count < SecurityPolicy.MachineFailureLimit)
        {
            return null;
        }

        var resumesAt = failures[^1] + SecurityPolicy.MachineFailureWindow;
        var minutes = Math.Max(1, (int)Math.Ceiling((resumesAt - now).TotalMinutes));
        return $"Too many wrong sign-in attempts on this computer. For safety, sign-in is paused for {minutes} minute(s).";
    }

    /// <summary>Adds a row to the sign-in history (saved with the rest of the attempt). Never stores the secret.</summary>
    public static void Record(IAppDbContext db, DateTime now, string usernameAttempted, Guid? userId, string result, bool succeeded = false,
        SignInMethod method = SignInMethod.Password, Guid? sessionId = null, string? machineName = null) =>
        db.LoginHistories.Add(new LoginHistory(now, usernameAttempted, userId, method, succeeded, result, machineName ?? BranchContext.MachineName, sessionId));

    /// <summary>A hash of a random secret, verified against when the user is unknown so timing does not reveal usernames.</summary>
    public static string DummyHash(IPasswordHasher passwordHasher)
    {
        lock (s_dummyHashGate)
        {
            return s_dummyHash ??= passwordHasher.Hash(Guid.NewGuid().ToString("N"));
        }
    }
}

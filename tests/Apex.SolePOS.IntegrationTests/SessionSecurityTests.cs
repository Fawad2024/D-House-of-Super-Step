using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>Rate limiting, session expiry, the screen lock and manager approval (re-authentication).</summary>
public sealed class SessionSecurityTests
{
    private const string StaffPassword = "Staff12345";

    private static async Task<Guid> RoleIdAsync(TestHost host, string name) =>
        (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == name).Id;

    [Fact]
    public async Task Sign_in_pauses_on_a_computer_after_repeated_failures_across_usernames()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var auth = host.Get<AuthenticationService>();

        // Ten wrong attempts with different usernames: no single account reaches its lockout.
        for (var i = 0; i < SecurityPolicy.MachineFailureLimit; i++)
        {
            Assert.Equal(LoginStatus.InvalidCredentials, (await auth.LoginAsync($"guess{i}", "Wrong12345")).Status);
        }

        // Now even the right password is not checked until the pause is over.
        var paused = await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        Assert.Equal(LoginStatus.RateLimited, paused.Status);
        Assert.Contains("10 minute", paused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            auth.RecoverAccountAsync(TestHost.AdminUsername, host.RecoveryKey!, "Recovered123", "Recovered123"));

        host.Clock.Advance(SecurityPolicy.MachineFailureWindow + TimeSpan.FromSeconds(1));
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword)).Status);

        await using var db = host.CreateDbContext();
        Assert.True(await db.LoginHistories.AnyAsync(l => l.Result == "RateLimited"));
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.SignInRateLimited));
        Assert.Equal(0, (await db.Users.SingleAsync()).FailedLoginCount); // refused attempts never touch the account
    }

    [Fact]
    public async Task Sessions_end_after_the_configured_number_of_hours()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var settings = host.Get<SystemSettingsService>();
        Assert.Equal(SecurityPolicy.Default, await settings.GetSecurityPolicyAsync());
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveSecurityPolicyAsync(new SecurityPolicy(0, 12)));
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveSecurityPolicyAsync(new SecurityPolicy(5, 25)));
        await settings.SaveSecurityPolicyAsync(new SecurityPolicy(3, 1));

        host.Session.SignOut();
        var user = await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        var auth = host.Get<AuthenticationService>();
        host.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.True((await auth.CheckSessionAsync()).IsActive);
        host.Clock.Advance(TimeSpan.FromMinutes(2));
        var check = await auth.CheckSessionAsync();

        Assert.False(check.IsActive);
        Assert.Contains("expired", check.Message, StringComparison.Ordinal);
        await using var db = host.CreateDbContext();
        var session = await db.UserSessions.SingleAsync(s => s.Id == user.SessionId);
        Assert.Equal(SessionEndReason.Expired, session.EndReason);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.SessionExpired));
        Assert.Equal(3, (await settings.GetSecurityPolicyAsync()).AutoLockMinutes);
    }

    [Fact]
    public async Task Only_settings_managers_can_change_the_security_settings()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.CreateAndSignInAsync("manager1", await RoleIdAsync(host, SystemRoles.Manager), StaffPassword);
        var settings = host.Get<SystemSettingsService>();

        Assert.Equal(SecurityPolicy.Default, await settings.GetSecurityPolicyAsync()); // everyone reads them (the desktop applies them)
        await Assert.ThrowsAsync<PermissionDeniedException>(() => settings.SaveSecurityPolicyAsync(new SecurityPolicy(30, 24)));
    }

    [Fact]
    public async Task The_locked_screen_opens_only_with_the_users_password_and_wrong_entries_lock_the_account()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashier = await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        var auth = host.Get<AuthenticationService>();

        await auth.RecordScreenLockedAsync(automatic: true);
        Assert.Equal(LoginStatus.InvalidCredentials, (await auth.UnlockScreenAsync("Wrong12345", usePin: false)).Status);
        Assert.Equal(LoginStatus.PinNotAvailable, (await auth.UnlockScreenAsync("482916", usePin: true)).Status);
        var unlocked = await auth.UnlockScreenAsync(StaffPassword, usePin: false);
        Assert.Equal(LoginStatus.Success, unlocked.Status);
        Assert.Equal(cashier.SessionId, unlocked.User!.SessionId);

        // A correct entry restarted the count; five wrong ones in a row lock the account and end the session.
        LoginResult result = unlocked;
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            result = await auth.UnlockScreenAsync("Wrong12345", usePin: false);
        }

        Assert.Equal(LoginStatus.SessionEnded, result.Status);
        Assert.False((await auth.CheckSessionAsync()).IsActive);
        await using var db = host.CreateDbContext();
        Assert.Equal(SessionEndReason.LockedOut, (await db.UserSessions.SingleAsync(s => s.Id == cashier.SessionId)).EndReason);
        Assert.True((await db.Users.SingleAsync(u => u.Id == cashier.UserId)).IsLockedOut(host.Clock.Now.UtcDateTime));
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.ScreenLocked));
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.ScreenUnlocked));
        Assert.True(await db.LoginHistories.AnyAsync(l => l.Result == "Unlock:LockedOut"));
    }

    [Fact]
    public async Task A_manager_unlocks_a_locked_cashier_and_the_approval_records_both_people()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashier = await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        host.Session.SignOut();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        var manager = await host.CreateAndSignInAsync("manager1", await RoleIdAsync(host, SystemRoles.Manager), StaffPassword);
        host.Session.SignOut();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        await host.CreateAndSignInAsync("cashier2", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        host.Session.SignOut();
        var auth = host.Get<AuthenticationService>();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            await auth.LoginAsync("cashier1", "Wrong12345");
        }

        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginAsync("cashier1", StaffPassword)).Status);

        // Wrong manager password, and a colleague without "Unlock accounts", are refused.
        await Assert.ThrowsAsync<AppValidationException>(() => auth.UnlockAccountWithApprovalAsync("cashier1", "manager1", "Wrong12345", null));
        await Assert.ThrowsAsync<AppValidationException>(() => auth.UnlockAccountWithApprovalAsync("cashier1", "cashier2", StaffPassword, null));
        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginAsync("cashier1", StaffPassword)).Status);

        await auth.UnlockAccountWithApprovalAsync("CASHIER1", "manager1", StaffPassword, "Forgot caps lock");
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync("cashier1", StaffPassword)).Status);

        // A manager cannot unlock an account with more access than theirs. (Wait out the computer's sign-in pause
        // first: the attempts above count towards it.)
        host.Clock.Advance(SecurityPolicy.MachineFailureWindow + TimeSpan.FromSeconds(1));
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            await auth.LoginAsync(TestHost.AdminUsername, "Wrong12345");
        }

        await Assert.ThrowsAsync<PermissionDeniedException>(() => auth.UnlockAccountWithApprovalAsync(TestHost.AdminUsername, "manager1", StaffPassword, null));

        await using var db = host.CreateDbContext();
        var approval = await db.ManagerApprovals.SingleAsync();
        Assert.Equal((Permissions.UsersUnlock, "Unlock account", cashier.UserId, manager.UserId, "Forgot caps lock"),
            (approval.Permission, approval.Action, approval.RequestedByUserId, approval.ApprovedByUserId, approval.Reason));
        Assert.Contains("cashier1", approval.RequestedByName, StringComparison.Ordinal);
        Assert.Contains("manager1", approval.ApprovedByName, StringComparison.Ordinal);
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.ManagerApprovalRefused));
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.UserUnlocked && a.Username == "manager1"));
        Assert.Equal(0, (await db.Users.SingleAsync(u => u.Username == "manager1")).FailedLoginCount); // reset by the correct password

        // Approvals are evidence: the database refuses to change or delete them.
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"ManagerApprovals\" SET \"Reason\" = 'changed'"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"ManagerApprovals\""));
    }

    [Fact]
    public async Task A_restricted_action_needs_a_different_manager_who_holds_the_permission()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var manager = await host.CreateAndSignInAsync("manager1", await RoleIdAsync(host, SystemRoles.Manager), StaffPassword);
        host.Session.SignOut();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        await host.CreateAndSignInAsync("cashier2", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        host.Session.SignOut();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        var cashier = await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        var approvals = host.Get<ManagerApprovalService>();
        var request = new ManagerApprovalRequest(Permissions.SalesApproveRefund, "Approve refund", "manager1", StaffPassword, "Damaged shoe")
        {
            EntityType = "Sale",
            EntityId = "DH-000123",
        };

        Assert.False(cashier.HasPermission(Permissions.SalesApproveRefund));
        await Assert.ThrowsAsync<AppValidationException>(() => approvals.ApproveAsync(request with { ManagerUsername = "cashier2" }));
        await Assert.ThrowsAsync<AppValidationException>(() => approvals.ApproveAsync(request with { ManagerPassword = "Wrong12345" }));
        var receipt = await approvals.ApproveAsync(request);
        Assert.Equal(manager.UserId, receipt.ManagerUserId);

        // The manager cannot approve their own request.
        host.Session.SignOut();
        await host.SignInAsync("manager1", StaffPassword);
        var self = await Assert.ThrowsAsync<AppValidationException>(() => approvals.ApproveAsync(request));
        Assert.Contains("own request", self.Message, StringComparison.Ordinal);

        host.Session.SignOut();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        var recorded = Assert.Single(await approvals.GetRecentAsync());
        Assert.Equal(("Approve refund", "Damaged shoe"), (recorded.Action, recorded.Reason));
        Assert.Contains("cashier1", recorded.RequestedByName, StringComparison.Ordinal);
        Assert.Contains("manager1", recorded.ApprovedByName, StringComparison.Ordinal);
        await using var db = host.CreateDbContext();
        Assert.Equal("DH-000123", (await db.ManagerApprovals.SingleAsync()).EntityId);
    }
}

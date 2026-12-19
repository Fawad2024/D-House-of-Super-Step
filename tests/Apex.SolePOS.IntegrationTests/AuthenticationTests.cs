using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

public sealed class AuthenticationTests
{
    [Fact]
    public async Task Owner_can_sign_in_with_any_username_casing_and_gets_all_permissions()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var result = await host.Get<AuthenticationService>().LoginAsync("ADMIN", TestHost.AdminPassword);

        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.Equal(SystemRoles.Owner, result.User!.RoleName);
        Assert.True(result.User.IsOwner);
        Assert.True(Permissions.All.Keys.All(result.User.HasPermission));

        await using var db = host.CreateDbContext();
        Assert.Equal(host.Clock.Now.UtcDateTime, (await db.Users.SingleAsync()).LastLoginUtc);
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.LoginSucceeded).ToListAsync());
    }

    [Fact]
    public async Task Wrong_password_and_unknown_user_give_the_same_message_and_are_audited()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var auth = host.Get<AuthenticationService>();

        var wrongPassword = await auth.LoginAsync(TestHost.AdminUsername, "Wrong12345");
        var unknownUser = await auth.LoginAsync("nobody", "Wrong12345");

        Assert.Equal(LoginStatus.InvalidCredentials, wrongPassword.Status);
        Assert.Equal(LoginStatus.InvalidCredentials, unknownUser.Status);
        Assert.Equal(wrongPassword.Message, unknownUser.Message);
        Assert.Null(wrongPassword.User);

        await using var db = host.CreateDbContext();
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.LoginFailed));
    }

    [Fact]
    public async Task Account_locks_after_five_failures_and_unlocks_after_fifteen_minutes()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var auth = host.Get<AuthenticationService>();

        for (var i = 0; i < User.MaxFailedLoginAttempts - 1; i++)
        {
            Assert.Equal(LoginStatus.InvalidCredentials, (await auth.LoginAsync(TestHost.AdminUsername, "Wrong12345")).Status);
        }

        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginAsync(TestHost.AdminUsername, "Wrong12345")).Status);
        // Even the correct password is refused while locked.
        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword)).Status);

        host.Clock.Advance(User.LockoutDuration);
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword)).Status);
    }

    [Fact]
    public async Task Deactivated_user_cannot_sign_in()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();
        var cashierRole = (await users.GetRolesAsync()).Single(r => r.Name == SystemRoles.Cashier);
        var id = await users.CreateUserAsync(new CreateUserRequest("cashier1", "Cashier One", cashierRole.Id, "Temp12345", "Temp12345"));
        await users.SetActiveAsync(id, active: false);

        var result = await host.Get<AuthenticationService>().LoginAsync("cashier1", "Temp12345");
        Assert.Equal(LoginStatus.Inactive, result.Status);
    }

    [Fact]
    public async Task Change_password_requires_the_current_password_and_clears_must_change()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();
        var cashierRole = (await users.GetRolesAsync()).Single(r => r.Name == SystemRoles.Cashier);
        await users.CreateUserAsync(new CreateUserRequest("cashier1", "Cashier One", cashierRole.Id, "Temp12345", "Temp12345"));
        host.Session.SignOut();

        var signedIn = await host.SignInAsync("cashier1", "Temp12345");
        Assert.True(signedIn.MustChangePassword);

        var auth = host.Get<AuthenticationService>();
        await Assert.ThrowsAsync<AppValidationException>(() => auth.ChangePasswordAsync("Wrong12345", "Mine12345", "Mine12345"));
        await Assert.ThrowsAsync<AppValidationException>(() => auth.ChangePasswordAsync("Temp12345", "Temp12345", "Temp12345"));

        var updated = await auth.ChangePasswordAsync("Temp12345", "Mine12345", "Mine12345");
        Assert.False(updated.MustChangePassword);
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync("cashier1", "Mine12345")).Status);
        Assert.Equal(LoginStatus.InvalidCredentials, (await auth.LoginAsync("cashier1", "Temp12345")).Status);
    }

    [Fact]
    public async Task Hash_with_an_old_work_factor_is_upgraded_at_sign_in()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using (var db = host.CreateDbContext())
        {
            var admin = await db.Users.SingleAsync();
            admin.UpgradePasswordHash(new Pbkdf2PasswordHasher(iterations: 2_000).Hash(TestHost.AdminPassword));
            await db.SaveChangesAsync();
        }

        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);

        await using (var db = host.CreateDbContext())
        {
            var hash = (await db.Users.SingleAsync()).PasswordHash;
            Assert.StartsWith("PBKDF2-SHA256$10000$", hash, StringComparison.Ordinal);
            Assert.Equal(PasswordVerificationResult.Success, host.Get<IPasswordHasher>().Verify(hash, TestHost.AdminPassword));
        }
    }

    [Fact]
    public async Task Sign_in_reports_the_previous_sign_in_time()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var auth = host.Get<AuthenticationService>();

        var first = await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        Assert.Null(first.User!.PreviousLoginUtc);

        var firstTime = host.Clock.Now.UtcDateTime;
        host.Clock.Advance(TimeSpan.FromHours(3));
        var second = await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        Assert.Equal(firstTime, second.User!.PreviousLoginUtc);
    }
}

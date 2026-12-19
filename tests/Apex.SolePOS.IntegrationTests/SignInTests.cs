using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>PIN sign-in and owner recovery.</summary>
public sealed class SignInTests
{
    private const string CashierPassword = "Staff12345";
    private const string Pin = "482915";

    /// <summary>Setup, PIN sign-in turned on by the administrator, and a cashier signed in with a password.</summary>
    private static async Task<TestHost> CashierWithPinSignInAsync(bool enablePin = true)
    {
        var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        if (enablePin)
        {
            await host.Get<SystemSettingsService>().SetPinSignInEnabledAsync(true);
        }

        var cashierRole = (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == SystemRoles.Cashier);
        await host.CreateAndSignInAsync("cashier1", cashierRole.Id, CashierPassword);
        return host;
    }

    [Fact]
    public async Task Pin_sign_in_is_off_until_an_administrator_turns_it_on()
    {
        await using var host = await CashierWithPinSignInAsync(enablePin: false);
        var auth = host.Get<AuthenticationService>();
        Assert.False(await auth.IsPinSignInEnabledAsync());
        await Assert.ThrowsAsync<AppValidationException>(() => auth.SetPinAsync(CashierPassword, Pin, Pin));
        Assert.Equal(LoginStatus.PinNotAvailable, (await auth.LoginWithPinAsync("cashier1", Pin)).Status);

        // Only users with settings.manage may turn it on.
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<SystemSettingsService>().SetPinSignInEnabledAsync(true));
    }

    [Fact]
    public async Task Cashier_sets_a_pin_with_the_current_password_and_signs_in_with_it()
    {
        await using var host = await CashierWithPinSignInAsync();
        var auth = host.Get<AuthenticationService>();

        await Assert.ThrowsAsync<AppValidationException>(() => auth.SetPinAsync("Wrong12345", Pin, Pin));
        await Assert.ThrowsAsync<AppValidationException>(() => auth.SetPinAsync(CashierPassword, "123456", "123456"));
        await Assert.ThrowsAsync<AppValidationException>(() => auth.SetPinAsync(CashierPassword, Pin, "482916"));

        var updated = await auth.SetPinAsync(CashierPassword, Pin, Pin);
        Assert.True(updated.HasPin);

        await using (var db = host.CreateDbContext())
        {
            var user = await db.Users.SingleAsync(u => u.NormalizedUsername == "CASHIER1");
            Assert.DoesNotContain(Pin, user.PinHash!, StringComparison.Ordinal);
            Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.PinSet).ToListAsync());
        }

        host.Session.SignOut();
        var result = await auth.LoginWithPinAsync("Cashier1", Pin);
        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.Equal(SystemRoles.Cashier, result.User!.RoleName);

        // The password keeps working too.
        Assert.True((await auth.LoginAsync("cashier1", CashierPassword)).Succeeded);
    }

    [Fact]
    public async Task Administrators_cannot_use_a_pin()
    {
        await using var host = await CashierWithPinSignInAsync();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        var auth = host.Get<AuthenticationService>();
        Assert.False(host.Session.CurrentUser!.CanUsePin);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => auth.SetPinAsync(TestHost.AdminPassword, Pin, Pin));

        // Even a PIN written directly into the database would not let an administrator in.
        var result = await auth.LoginWithPinAsync(TestHost.AdminUsername, Pin);
        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
    }

    [Fact]
    public async Task Wrong_pins_count_towards_the_lockout_and_give_one_generic_message()
    {
        await using var host = await CashierWithPinSignInAsync();
        var auth = host.Get<AuthenticationService>();
        await auth.SetPinAsync(CashierPassword, Pin, Pin);
        host.Session.SignOut();

        var wrong = await auth.LoginWithPinAsync("cashier1", "000111");
        var unknown = await auth.LoginWithPinAsync("nobody", "000111");
        var noPin = await auth.LoginWithPinAsync(TestHost.AdminUsername, "000111");
        Assert.Equal(wrong.Message, unknown.Message);
        Assert.Equal(wrong.Message, noPin.Message);

        for (var i = 1; i < User.MaxFailedLoginAttempts - 1; i++)
        {
            Assert.Equal(LoginStatus.InvalidCredentials, (await auth.LoginWithPinAsync("cashier1", "000111")).Status);
        }

        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginWithPinAsync("cashier1", "000111")).Status);

        // Locked: neither the right PIN nor the right password works until the lockout ends.
        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginWithPinAsync("cashier1", Pin)).Status);
        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginAsync("cashier1", CashierPassword)).Status);

        host.Clock.Advance(User.LockoutDuration + TimeSpan.FromSeconds(1));
        Assert.True((await auth.LoginWithPinAsync("cashier1", Pin)).Succeeded);
    }

    [Fact]
    public async Task A_password_reset_by_the_administrator_removes_the_pin()
    {
        await using var host = await CashierWithPinSignInAsync();
        var auth = host.Get<AuthenticationService>();
        var cashier = await auth.SetPinAsync(CashierPassword, Pin, Pin);

        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        await host.Get<UserManagementService>().ResetPasswordAsync(cashier.UserId, "Temp99999", "Temp99999");
        host.Session.SignOut();

        Assert.Equal(LoginStatus.InvalidCredentials, (await auth.LoginWithPinAsync("cashier1", Pin)).Status);
        await using var db = host.CreateDbContext();
        Assert.False((await db.Users.SingleAsync(u => u.Id == cashier.UserId)).HasPin);
    }

    [Fact]
    public async Task Turning_pin_sign_in_off_stops_existing_pins_and_users_can_remove_their_own()
    {
        await using var host = await CashierWithPinSignInAsync();
        var auth = host.Get<AuthenticationService>();
        var cashier = await auth.SetPinAsync(CashierPassword, Pin, Pin);
        var removed = await auth.RemovePinAsync();
        Assert.False(removed.HasPin);
        await auth.SetPinAsync(CashierPassword, Pin, Pin);

        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        await host.Get<SystemSettingsService>().SetPinSignInEnabledAsync(false);
        host.Session.SignOut();
        Assert.Equal(LoginStatus.PinNotAvailable, (await auth.LoginWithPinAsync("cashier1", Pin)).Status);

        await using var db = host.CreateDbContext();
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.PinRemoved && a.UserId == cashier.UserId).ToListAsync());
    }

    [Fact]
    public async Task Owner_recovers_the_account_with_the_recovery_key_once()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var auth = host.Get<AuthenticationService>();
        var oldKey = host.RecoveryKey!;

        // Typed in lower case with spaces instead of dashes: still accepted.
        var newKey = await auth.RecoverAccountAsync("Admin", oldKey.ToLowerInvariant().Replace('-', ' '), "Recovered123", "Recovered123");
        Assert.NotEqual(oldKey, newKey);

        Assert.Equal(LoginStatus.InvalidCredentials, (await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword)).Status);
        Assert.True((await auth.LoginAsync(TestHost.AdminUsername, "Recovered123")).Succeeded);

        // The old key is used up; the new key works.
        await Assert.ThrowsAsync<AppValidationException>(() => auth.RecoverAccountAsync(TestHost.AdminUsername, oldKey, "Another1234", "Another1234"));
        await auth.RecoverAccountAsync(TestHost.AdminUsername, newKey, "Another1234", "Another1234");

        await using var db = host.CreateDbContext();
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.AccountRecovered));
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.AccountRecoveryFailed));
    }

    [Fact]
    public async Task Recovery_waits_while_the_account_is_locked_and_then_resets_the_password()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var auth = host.Get<AuthenticationService>();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            await auth.LoginAsync(TestHost.AdminUsername, "Wrong12345");
        }

        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword)).Status);

        // While locked out, recovery waits too (so the key cannot be guessed faster than a password).
        await Assert.ThrowsAsync<AppValidationException>(() =>
            auth.RecoverAccountAsync(TestHost.AdminUsername, host.RecoveryKey!, "Recovered123", "Recovered123"));

        host.Clock.Advance(User.LockoutDuration + TimeSpan.FromSeconds(1));
        await auth.RecoverAccountAsync(TestHost.AdminUsername, host.RecoveryKey!, "Recovered123", "Recovered123");
        Assert.True((await auth.LoginAsync(TestHost.AdminUsername, "Recovered123")).Succeeded);
    }

    [Fact]
    public async Task Wrong_recovery_keys_lock_the_account()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var auth = host.Get<AuthenticationService>();
        const string wrongKey = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE";

        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            await Assert.ThrowsAsync<AppValidationException>(() => auth.RecoverAccountAsync(TestHost.AdminUsername, wrongKey, "Recovered123", "Recovered123"));
        }

        var locked = await Assert.ThrowsAsync<AppValidationException>(() =>
            auth.RecoverAccountAsync(TestHost.AdminUsername, host.RecoveryKey!, "Recovered123", "Recovered123"));
        Assert.Contains("locked", locked.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(LoginStatus.LockedOut, (await auth.LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword)).Status);
    }

    [Fact]
    public async Task Staff_accounts_and_unknown_users_cannot_use_recovery()
    {
        await using var host = await CashierWithPinSignInAsync(enablePin: false);
        host.Session.SignOut();
        var auth = host.Get<AuthenticationService>();

        var staff = await Assert.ThrowsAsync<AppValidationException>(() =>
            auth.RecoverAccountAsync("cashier1", host.RecoveryKey!, "Recovered123", "Recovered123"));
        var unknown = await Assert.ThrowsAsync<AppValidationException>(() =>
            auth.RecoverAccountAsync("nobody", host.RecoveryKey!, "Recovered123", "Recovered123"));
        Assert.Equal(staff.Message, unknown.Message);

        // The owner's key does not open another account, and the cashier's password is unchanged.
        Assert.True((await auth.LoginAsync("cashier1", CashierPassword)).Succeeded);
    }

    [Fact]
    public async Task A_deactivated_administrator_cannot_be_recovered()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();
        var adminRole = (await users.GetRolesAsync()).Single(r => r.Name == SystemRoles.Owner);
        var owner = (await users.GetUsersAsync()).Single(u => u.Username == TestHost.AdminUsername);
        await host.CreateAndSignInAsync("owner2", adminRole.Id);
        await users.SetActiveAsync(owner.Id, active: false);
        host.Session.SignOut();

        await Assert.ThrowsAsync<AppValidationException>(() =>
            host.Get<AuthenticationService>().RecoverAccountAsync(TestHost.AdminUsername, host.RecoveryKey!, "Recovered123", "Recovered123"));
    }

    [Fact]
    public async Task An_administrator_can_replace_the_recovery_key_with_the_current_password()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var auth = host.Get<AuthenticationService>();
        var oldKey = host.RecoveryKey!;

        await Assert.ThrowsAsync<AppValidationException>(() => auth.CreateRecoveryKeyAsync("Wrong12345"));
        var newKey = await auth.CreateRecoveryKeyAsync(TestHost.AdminPassword);
        Assert.NotEqual(oldKey, newKey);
        host.Session.SignOut();

        await Assert.ThrowsAsync<AppValidationException>(() => auth.RecoverAccountAsync(TestHost.AdminUsername, oldKey, "Recovered123", "Recovered123"));
        await auth.RecoverAccountAsync(TestHost.AdminUsername, newKey, "Recovered123", "Recovered123");
    }

    [Fact]
    public async Task Staff_cannot_create_recovery_keys()
    {
        await using var host = await CashierWithPinSignInAsync(enablePin: false);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<AuthenticationService>().CreateRecoveryKeyAsync(CashierPassword));
    }
}

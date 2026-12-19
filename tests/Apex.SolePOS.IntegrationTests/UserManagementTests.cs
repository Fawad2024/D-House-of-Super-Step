using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

public sealed class UserManagementTests
{
    private static async Task<Guid> RoleIdAsync(TestHost host, string name) =>
        (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == name).Id;

    [Fact]
    public async Task Administrator_creates_a_user_who_must_change_the_temporary_password()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();

        var id = await users.CreateUserAsync(new CreateUserRequest("cashier1", "Cashier One", await RoleIdAsync(host, SystemRoles.Cashier), "Temp12345", "Temp12345"));

        var created = Assert.Single(await users.GetUsersAsync(), u => u.Id == id);
        Assert.True(created.MustChangePassword);
        Assert.Equal(SystemRoles.Cashier, created.RoleName);

        await using var db = host.CreateDbContext();
        var entity = await db.Users.SingleAsync(u => u.Id == id);
        Assert.Equal(host.Session.CurrentUser!.UserId, entity.CreatedByUserId);
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.UserCreated).ToListAsync());
    }

    [Fact]
    public async Task Usernames_are_unique_regardless_of_case()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();
        var role = await RoleIdAsync(host, SystemRoles.Cashier);

        await users.CreateUserAsync(new CreateUserRequest("cashier1", "One", role, "Temp12345", "Temp12345"));
        await Assert.ThrowsAsync<AppValidationException>(() =>
            users.CreateUserAsync(new CreateUserRequest("CASHIER1", "Two", role, "Temp12345", "Temp12345")));
    }

    [Fact]
    public async Task Database_rejects_duplicate_usernames_even_without_the_service_check()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();
        var adminRoleId = (await db.UserRoles.SingleAsync()).RoleId;
        db.Users.Add(new User("ADMIN", "Duplicate", "hash", adminRoleId, DateTime.UtcNow, false));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Cashier_is_refused_by_the_service_even_without_a_ui()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashierRole = await RoleIdAsync(host, SystemRoles.Cashier);
        await host.CreateAndSignInAsync("cashier1", cashierRole);

        var users = host.Get<UserManagementService>();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.GetUsersAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            users.CreateUserAsync(new CreateUserRequest("intruder", "Intruder", cashierRole, "Temp12345", "Temp12345")));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<AuditLogService>().GetRecentAsync(null));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<BackupService>().CreateBackupAsync(host.Directory));
    }

    [Fact]
    public async Task Manager_can_view_but_not_manage_users()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.CreateAndSignInAsync("manager1", await RoleIdAsync(host, SystemRoles.Manager));
        var users = host.Get<UserManagementService>();

        Assert.Equal(2, (await users.GetUsersAsync()).Count);
        var adminId = (await users.GetUsersAsync()).Single(u => u.Username == TestHost.AdminUsername).Id;
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.SetActiveAsync(adminId, false));
    }

    [Fact]
    public async Task Administrator_cannot_deactivate_or_demote_themself()
    {
        await using var host = await TestHost.CreateAsync();
        var admin = await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();

        var cashierRole = await RoleIdAsync(host, SystemRoles.Cashier);

        await Assert.ThrowsAsync<AppValidationException>(() => users.SetActiveAsync(admin.UserId, false));
        await Assert.ThrowsAsync<AppValidationException>(() => users.ChangeRoleAsync(admin.UserId, cashierRole));
    }

    [Fact]
    public async Task Only_an_owner_can_change_an_owner_and_the_last_owner_stays_active()
    {
        await using var host = await TestHost.CreateAsync();
        var admin = await host.SetUpAndSignInAsAdminAsync();
        var users0 = host.Get<UserManagementService>();

        // The only owner cannot disable or demote themself, so an active owner always remains.
        await Assert.ThrowsAsync<AppValidationException>(() => users0.SetActiveAsync(admin.UserId, false));
        var administratorRole = await RoleIdAsync(host, SystemRoles.Administrator);
        await Assert.ThrowsAsync<AppValidationException>(() => users0.ChangeRoleAsync(admin.UserId, administratorRole));

        // A custom role that may manage users but is not Administrator.
        Guid supervisorRoleId;
        await using (var db = host.CreateDbContext())
        {
            var role = new Role("Supervisor", "Can manage users", isSystem: false);
            role.Grant(Permissions.UsersView);
            role.Grant(Permissions.UsersManage);
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            supervisorRoleId = role.Id;
        }

        await host.CreateAndSignInAsync("supervisor", supervisorRoleId);
        var users = host.Get<UserManagementService>();
        var error = await Assert.ThrowsAsync<PermissionDeniedException>(() => users.SetActiveAsync(admin.UserId, false));
        Assert.Contains("owner", error.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.ChangeRoleAsync(admin.UserId, supervisorRoleId));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.ResetPasswordAsync(admin.UserId, "Taken12345", "Taken12345"));

        // An Administrator is not an owner either.
        host.Session.SignOut();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        await host.CreateAndSignInAsync("admin2", await RoleIdAsync(host, SystemRoles.Administrator));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.SetActiveAsync(admin.UserId, false));
        Assert.True((await users.GetUsersAsync()).Single(u => u.Id == admin.UserId).IsActive);
    }

    [Fact]
    public async Task A_second_owner_can_disable_the_first()
    {
        await using var host = await TestHost.CreateAsync();
        var first = await host.SetUpAndSignInAsAdminAsync();
        await host.CreateAndSignInAsync("owner2", await RoleIdAsync(host, SystemRoles.Owner));

        await host.Get<UserManagementService>().SetActiveAsync(first.UserId, false);
        var summary = (await host.Get<UserManagementService>().GetUsersAsync()).Single(u => u.Id == first.UserId);
        Assert.False(summary.IsActive);
    }

    [Fact]
    public async Task Password_reset_unlocks_and_forces_a_change()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();
        var auth = host.Get<AuthenticationService>();
        var id = await users.CreateUserAsync(new CreateUserRequest("cashier1", "One", await RoleIdAsync(host, SystemRoles.Cashier), "Temp12345", "Temp12345"));

        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            await auth.LoginAsync("cashier1", "Wrong12345");
        }

        Assert.True((await users.GetUsersAsync()).Single(u => u.Id == id).IsLockedOut);

        await users.ResetPasswordAsync(id, "Reset12345", "Reset12345");
        var summary = (await users.GetUsersAsync()).Single(u => u.Id == id);
        Assert.False(summary.IsLockedOut);
        Assert.True(summary.MustChangePassword);
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync("cashier1", "Reset12345")).Status);
    }

    [Fact]
    public async Task Role_change_is_audited()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();
        var id = await users.CreateUserAsync(new CreateUserRequest("staff1", "Staff", await RoleIdAsync(host, SystemRoles.Cashier), "Temp12345", "Temp12345"));

        await users.ChangeRoleAsync(id, await RoleIdAsync(host, SystemRoles.Manager));

        Assert.Equal(SystemRoles.Manager, (await users.GetUsersAsync()).Single(u => u.Id == id).RoleName);
        var audit = await host.Get<AuditLogService>().GetRecentAsync("role_changed");
        Assert.Contains("from 'Cashier' to 'Manager'", Assert.Single(audit).Details, StringComparison.Ordinal);
    }
}

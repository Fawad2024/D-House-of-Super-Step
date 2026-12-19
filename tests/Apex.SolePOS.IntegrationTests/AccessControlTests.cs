using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Role-based access control enforced by the application services: several roles per user, custom roles, the
/// permission editor's limits, privilege escalation, the owner's protection, sessions ending when access changes,
/// and the history of disabled accounts.
/// </summary>
public sealed class AccessControlTests
{
    private const string Temporary = "Temp12345";
    private const string StaffPassword = "Staff12345";

    private static async Task<Guid> RoleIdAsync(TestHost host, string name) =>
        (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == name).Id;

    private static async Task<AuthenticatedUser> SignInAgainAsync(TestHost host, string username, string password)
    {
        host.Session.SignOut();
        return await host.SignInAsync(username, password);
    }

    /// <summary>Creates a custom role through the services (as the signed-in owner).</summary>
    private static async Task<Guid> CustomRoleAsync(TestHost host, string name, params string[] permissions)
    {
        var roles = host.Get<RoleManagementService>();
        var id = await roles.CreateRoleAsync(name, $"{name} (test role)");
        await roles.SetPermissionsAsync(id, permissions);
        return id;
    }

    [Fact]
    public async Task All_eight_default_roles_exist_and_the_first_user_is_the_owner()
    {
        await using var host = await TestHost.CreateAsync();
        var owner = await host.SetUpAndSignInAsAdminAsync();
        var roles = await host.Get<UserManagementService>().GetRolesAsync();

        Assert.Equal(SystemRoles.All, roles.Select(r => r.Name));
        Assert.True(roles.All(r => r.IsSystem));
        Assert.True(owner.IsOwner);
        Assert.Equal(Permissions.All.Count, owner.Permissions.Count);
        var ownerRole = roles.Single(r => r.IsOwner);
        Assert.NotNull(ownerRole.EditRestriction); // nobody can edit the Owner role
        Assert.Null(roles.Single(r => r.Name == SystemRoles.Cashier).EditRestriction);
    }

    [Fact]
    public async Task A_user_with_several_roles_has_the_permissions_of_all_of_them()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashier = await RoleIdAsync(host, SystemRoles.Cashier);
        var inventory = await RoleIdAsync(host, SystemRoles.InventoryManager);
        await host.Get<UserManagementService>().CreateUserAsync(
            new CreateUserRequest("multi", "Multi Role", cashier, Temporary, Temporary) { RoleIds = [cashier, inventory] });

        var user = await SignInAgainAsync(host, "multi", Temporary);

        Assert.True(user.HasPermission(Permissions.SalesCreate));
        Assert.True(user.HasPermission(Permissions.InventoryAdjustStock));
        Assert.False(user.HasPermission(Permissions.UsersManage));
        Assert.False(user.HasPermission(Permissions.DashboardGrossProfit));
        Assert.Contains(SystemRoles.Cashier, user.RoleName, StringComparison.Ordinal);
        Assert.Contains(SystemRoles.InventoryManager, user.RoleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nobody_can_give_access_they_do_not_have()
    {
        await using var host = await TestHost.CreateAsync();
        var owner = await host.SetUpAndSignInAsAdminAsync();
        var supervisorRole = await CustomRoleAsync(host, "Supervisor", Permissions.DashboardView, Permissions.UsersView, Permissions.UsersManage);
        var greeterRole = await CustomRoleAsync(host, "Greeter", Permissions.DashboardView);
        var adminRole = await RoleIdAsync(host, SystemRoles.Administrator);
        var ownerRole = await RoleIdAsync(host, SystemRoles.Owner);
        var cashierRole = await RoleIdAsync(host, SystemRoles.Cashier);
        await host.CreateAndSignInAsync("supervisor", supervisorRole, StaffPassword);
        var users = host.Get<UserManagementService>();

        // Roles within the supervisor's own access can be given; anything more cannot.
        var greeter = await users.CreateUserAsync(new CreateUserRequest("greeter", "Greeter", greeterRole, Temporary, Temporary));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.CreateUserAsync(new CreateUserRequest("boss", "Boss", adminRole, Temporary, Temporary)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.CreateUserAsync(new CreateUserRequest("boss2", "Boss", ownerRole, Temporary, Temporary)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.CreateUserAsync(new CreateUserRequest("till", "Till", cashierRole, Temporary, Temporary)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.SetRolesAsync(greeter, [greeterRole, adminRole]));

        // Accounts with more access than the supervisor's cannot be touched at all.
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.ResetPasswordAsync(owner.UserId, "Taken12345", "Taken12345"));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.TerminateAllSessionsAsync(owner.UserId));

        // The supervisor cannot change the permissions of any role (no "Manage permissions").
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            host.Get<RoleManagementService>().SetPermissionsAsync(supervisorRole, [Permissions.DashboardView, Permissions.UsersView, Permissions.UsersManage, Permissions.SettingsManage]));

        await using var db = host.CreateDbContext();
        Assert.Equal(1, await db.Users.CountAsync(u => u.Username == "greeter"));
        Assert.False(await db.Users.AnyAsync(u => u.Username.StartsWith("boss") || u.Username == "till"));
    }

    [Fact]
    public async Task The_permission_editor_is_limited_to_the_editors_own_access()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var roles = host.Get<RoleManagementService>();
        var ownerRole = await RoleIdAsync(host, SystemRoles.Owner);
        var adminRole = await RoleIdAsync(host, SystemRoles.Administrator);
        var cashierRole = await RoleIdAsync(host, SystemRoles.Cashier);
        var accountantRole = await RoleIdAsync(host, SystemRoles.Accountant);
        await host.CreateAndSignInAsync("admin2", adminRole, StaffPassword);
        var cashierDefaults = SystemRoles.DefaultPermissions[SystemRoles.Cashier];

        await Assert.ThrowsAsync<PermissionDeniedException>(() => roles.SetPermissionsAsync(ownerRole, []));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => roles.SetPermissionsAsync(adminRole, [.. Permissions.All.Keys]));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => roles.SetPermissionsAsync(accountantRole, [Permissions.DashboardView]));
        var denied = await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            roles.SetPermissionsAsync(cashierRole, [.. cashierDefaults, Permissions.DashboardNetProfit]));
        Assert.Contains("View net profit", denied.Message, StringComparison.Ordinal);

        var change = await roles.SetPermissionsAsync(cashierRole, [.. cashierDefaults, Permissions.SalesDiscount]);
        Assert.Equal((1, 0), (change.Added, change.Removed));
        await Assert.ThrowsAsync<AppValidationException>(() => roles.SetPermissionsAsync(cashierRole, ["no.such.permission"]));

        await using var db = host.CreateDbContext();
        var audit = await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.RolePermissionsChanged && a.Username == "admin2");
        Assert.Contains("Added: Apply discount", audit.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Roles_can_only_be_managed_with_the_role_permissions()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashierRole = await RoleIdAsync(host, SystemRoles.Cashier);
        var managerRole = await RoleIdAsync(host, SystemRoles.Manager);
        await host.CreateAndSignInAsync("manager1", managerRole, StaffPassword);
        var roles = host.Get<RoleManagementService>();

        // The Manager role has neither "Manage roles" nor "Manage permissions".
        await Assert.ThrowsAsync<PermissionDeniedException>(() => roles.CreateRoleAsync("Helper", "Helps"));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => roles.SetPermissionsAsync(cashierRole, [Permissions.DashboardView]));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => roles.DeleteRoleAsync(cashierRole));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<UserManagementService>().SetRolesAsync(Guid.NewGuid(), [cashierRole]));
    }

    [Fact]
    public async Task Custom_roles_can_be_created_copied_renamed_and_deleted_but_built_in_roles_cannot()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var roles = host.Get<RoleManagementService>();
        var cashierRole = await RoleIdAsync(host, SystemRoles.Cashier);

        var senior = await roles.CreateRoleAsync("Senior Cashier", "Cashier who may give discounts", copyFromRoleId: cashierRole);
        var summary = (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Id == senior);
        Assert.False(summary.IsSystem);
        Assert.Equal(SystemRoles.DefaultPermissions[SystemRoles.Cashier].Order(), summary.Permissions);
        await Assert.ThrowsAsync<AppValidationException>(() => roles.CreateRoleAsync("senior cashier", "duplicate name"));

        await roles.UpdateRoleAsync(senior, "Head Cashier", "Leads the counter");
        await Assert.ThrowsAsync<AppValidationException>(() => roles.UpdateRoleAsync(cashierRole, "Till Operator", "renamed"));
        await Assert.ThrowsAsync<AppValidationException>(() => roles.DeleteRoleAsync(cashierRole));

        var member = await host.Get<UserManagementService>().CreateUserAsync(new CreateUserRequest("head", "Head", senior, Temporary, Temporary));
        var inUse = await Assert.ThrowsAsync<AppValidationException>(() => roles.DeleteRoleAsync(senior));
        Assert.Contains("1 user", inUse.Message, StringComparison.Ordinal);
        await host.Get<UserManagementService>().SetRolesAsync(member, [cashierRole]);
        await roles.DeleteRoleAsync(senior);

        await using var db = host.CreateDbContext();
        Assert.False(await db.Roles.AnyAsync(r => r.Id == senior));
        Assert.Equal(new[] { AuditActions.RoleCreated, AuditActions.RoleUpdated, AuditActions.RoleDeleted },
            await db.AuditLogs.Where(a => a.Action.StartsWith("roles.") && a.EntityId == senior.ToString()).OrderBy(a => a.OccurredAtUtc).ThenBy(a => a.Id)
                .Select(a => a.Action).ToArrayAsync());
    }

    [Fact]
    public async Task Changing_a_roles_permissions_ends_its_members_sessions_and_stale_sessions_are_refused()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var supervisorRole = await CustomRoleAsync(host, "Supervisor", Permissions.DashboardView, Permissions.UsersView, Permissions.UsersManage);
        var greeterRole = await CustomRoleAsync(host, "Greeter", Permissions.DashboardView);
        var supervisor = await host.CreateAndSignInAsync("supervisor", supervisorRole, StaffPassword);

        // The owner takes "Create users" away from the role while the supervisor is signed in elsewhere.
        await SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        var change = await host.Get<RoleManagementService>().SetPermissionsAsync(supervisorRole, [Permissions.DashboardView, Permissions.UsersView]);
        Assert.Equal((1, 1), (change.UsersAffected, change.SessionsEnded));

        // The supervisor's screen still remembers the old permissions, but the services check the database.
        host.Session.SignIn(supervisor);
        var refused = await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            host.Get<UserManagementService>().CreateUserAsync(new CreateUserRequest("late", "Late", greeterRole, Temporary, Temporary)));
        Assert.Contains("session has ended", refused.Message, StringComparison.Ordinal);
        var check = await host.Get<AuthenticationService>().CheckSessionAsync();
        Assert.False(check.IsActive);
        Assert.Contains("changed", check.Message, StringComparison.Ordinal);

        await using var db = host.CreateDbContext();
        var session = await db.UserSessions.SingleAsync(s => s.Id == supervisor.SessionId);
        Assert.Equal(SessionEndReason.AccessChanged, session.EndReason);
        Assert.NotNull(session.EndedByUserId);
    }

    [Fact]
    public async Task Role_status_and_password_changes_end_the_users_sessions()
    {
        await using var host = await TestHost.CreateAsync();
        var owner = await host.SetUpAndSignInAsAdminAsync();
        var cashierRole = await RoleIdAsync(host, SystemRoles.Cashier);
        var managerRole = await RoleIdAsync(host, SystemRoles.Manager);
        var cashier = await host.CreateAndSignInAsync("cashier1", cashierRole, StaffPassword);
        await SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        var users = host.Get<UserManagementService>();

        async Task<SessionEndReason?> LatestEndAsync()
        {
            await using var db = host.CreateDbContext();
            return (await db.UserSessions.Where(s => s.UserId == cashier.UserId).OrderByDescending(s => s.StartedAtUtc).ThenByDescending(s => s.Id).FirstAsync()).EndReason;
        }

        await users.SetRolesAsync(cashier.UserId, [managerRole]);
        Assert.Equal(SessionEndReason.AccessChanged, await LatestEndAsync());

        await host.Get<AuthenticationService>().LoginAsync("cashier1", StaffPassword);
        await users.RequirePasswordChangeAsync(cashier.UserId);
        Assert.Equal(SessionEndReason.AccessChanged, await LatestEndAsync());
        var forced = await host.Get<AuthenticationService>().LoginAsync("cashier1", StaffPassword);
        Assert.True(forced.Succeeded);
        Assert.True(forced.User!.MustChangePassword); // the old password still works once, to choose a new one

        await users.SetActiveAsync(cashier.UserId, false);
        Assert.Equal(SessionEndReason.AccessChanged, await LatestEndAsync());
        Assert.Equal(LoginStatus.Inactive, (await host.Get<AuthenticationService>().LoginAsync("cashier1", StaffPassword)).Status);
        Assert.Equal(owner.UserId, host.Session.CurrentUser!.UserId);
    }

    [Fact]
    public async Task An_administrator_can_end_another_persons_session_but_not_their_own()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashier = await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        var owner = await SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        var users = host.Get<UserManagementService>();

        var open = await users.GetOpenSessionsAsync(cashier.UserId);
        var session = Assert.Single(open, s => s.Id == cashier.SessionId);
        Assert.Equal(SessionClient.Desktop, session.Client);
        Assert.Contains(await users.GetOpenSessionsAsync(), s => s.IsCurrent && s.Id == owner.SessionId);

        await users.TerminateSessionAsync(session.Id);
        await Assert.ThrowsAsync<AppValidationException>(() => users.TerminateSessionAsync(owner.SessionId!.Value));
        Assert.DoesNotContain(await users.GetOpenSessionsAsync(cashier.UserId), s => s.Id == cashier.SessionId);

        host.Session.SignIn(cashier);
        var check = await host.Get<AuthenticationService>().CheckSessionAsync();
        Assert.Contains("administrator ended", check.Message, StringComparison.Ordinal);
        await using var db = host.CreateDbContext();
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.SessionTerminated).ToListAsync());
    }

    [Fact]
    public async Task A_disabled_account_keeps_its_history_and_cannot_sign_in()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashier = await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        await SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        var users = host.Get<UserManagementService>();
        var historyBefore = await users.GetLoginHistoryAsync(cashier.UserId);
        var activityBefore = await users.GetActivityAsync(cashier.UserId);

        await users.SetActiveAsync(cashier.UserId, false);
        var refused = await host.Get<AuthenticationService>().LoginAsync("cashier1", StaffPassword);

        Assert.Equal(LoginStatus.Inactive, refused.Status);
        var historyAfter = await users.GetLoginHistoryAsync(cashier.UserId);
        Assert.Equal(historyBefore.Count + 1, historyAfter.Count);
        Assert.Equal("Inactive", historyAfter[0].Result);
        Assert.True(activityBefore.Count >= 2); // signed in, changed password
        Assert.Equal(activityBefore.Count + 1, (await users.GetActivityAsync(cashier.UserId)).Count);
        var details = await users.GetUserAsync(cashier.UserId);
        Assert.False(details.IsActive);
        Assert.NotNull(details.LastLoginUtc);
        Assert.Contains(await users.GetUsersAsync(), u => u.Id == cashier.UserId); // never deleted
    }

    [Fact]
    public async Task Activity_needs_the_audit_permission_and_history_needs_view_users()
    {
        await using var host = await TestHost.CreateAsync();
        var owner = await host.SetUpAndSignInAsAdminAsync();
        var viewerRole = await CustomRoleAsync(host, "Staff Viewer", Permissions.DashboardView, Permissions.UsersView);
        await host.CreateAndSignInAsync("viewer", viewerRole, StaffPassword);
        var users = host.Get<UserManagementService>();

        Assert.NotEmpty(await users.GetLoginHistoryAsync(owner.UserId));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.GetActivityAsync(owner.UserId));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.GetEmployeesAsync());
        var details = await users.GetUserAsync(owner.UserId);
        Assert.NotNull(details.EditRestriction);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => users.TerminateAllSessionsAsync(owner.UserId));

        // The owner (who also has "View audit logs") sees the viewer's activity.
        var viewer = host.Session.CurrentUser!;
        await SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        Assert.Contains(await users.GetActivityAsync(viewer.UserId), a => a.Action == AuditActions.PasswordChanged);
    }

    [Fact]
    public async Task Branch_counter_and_employee_record_can_be_assigned()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var users = host.Get<UserManagementService>();
        var branch = Assert.Single(await users.GetBranchesAsync());
        var counter = Assert.Single(branch.Counters);
        var cashierId = await users.CreateUserAsync(new CreateUserRequest("cashier1", "Ayesha Khan", await RoleIdAsync(host, SystemRoles.Cashier), Temporary, Temporary)
        {
            BranchId = branch.Id,
            CounterId = counter.Id,
        });

        var details = await users.GetUserAsync(cashierId);
        var assignment = Assert.Single(details.Branches);
        Assert.Equal((branch.Id, counter.Id, counter.Name, true), (assignment.BranchId, assignment.CounterId, assignment.CounterName, assignment.IsDefault));
        await Assert.ThrowsAsync<AppValidationException>(() => users.SetBranchesAsync(cashierId, [new BranchAssignment(branch.Id, Guid.NewGuid())], branch.Id));
        await users.SetBranchesAsync(cashierId, [new BranchAssignment(branch.Id, null)], branch.Id);
        Assert.Null(Assert.Single((await users.GetUserAsync(cashierId)).Branches).CounterId);

        var employeeId = await users.CreateEmployeeForUserAsync(cashierId, new NewEmployeeRecord("E-001", "Sales staff", "0300 1234567", new DateOnly(2026, 12, 1)));
        details = await users.GetUserAsync(cashierId);
        Assert.Equal((employeeId, "E-001", "Ayesha Khan"), (details.Employee!.Id, details.Employee.Code, details.Employee.FullName));
        Assert.Contains(await users.GetEmployeesAsync(), e => e.Id == employeeId && e.UserId == cashierId);

        // One employee record per account, and a record cannot belong to two accounts.
        await Assert.ThrowsAsync<AppValidationException>(() => users.CreateEmployeeForUserAsync(cashierId, new NewEmployeeRecord("E-002", null, null, new DateOnly(2026, 12, 1))));
        var other = await users.CreateUserAsync(new CreateUserRequest("cashier2", "Bilal", await RoleIdAsync(host, SystemRoles.Cashier), Temporary, Temporary));
        await Assert.ThrowsAsync<AppValidationException>(() => users.LinkEmployeeAsync(other, employeeId));
        await users.LinkEmployeeAsync(cashierId, null);
        await users.LinkEmployeeAsync(other, employeeId);
        Assert.Null((await users.GetUserAsync(cashierId)).Employee);
        Assert.Equal(employeeId, (await users.GetUserAsync(other)).Employee!.Id);

        await using var db = host.CreateDbContext();
        Assert.Equal(0m, (await db.Employees.SingleAsync()).MonthlySalary); // salary is never set from user management
    }

    [Fact]
    public async Task An_administrator_can_edit_details_remove_a_pin_and_lift_a_lockout()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.Get<SystemSettingsService>().SetPinSignInEnabledAsync(true);
        var cashier = await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        await host.Get<AuthenticationService>().SetPinAsync(StaffPassword, "482916", "482916");
        await SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        var users = host.Get<UserManagementService>();
        var auth = host.Get<AuthenticationService>();

        await users.UpdateUserAsync(cashier.UserId, "ayesha", "Ayesha Khan");
        await Assert.ThrowsAsync<AppValidationException>(() => users.UpdateUserAsync(cashier.UserId, TestHost.AdminUsername, "Clash"));
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync("ayesha", StaffPassword)).Status);

        await users.RemovePinAsync(cashier.UserId);
        Assert.False((await users.GetUserAsync(cashier.UserId)).HasPin);
        Assert.NotEqual(LoginStatus.Success, (await auth.LoginWithPinAsync("ayesha", "482916")).Status);

        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            await auth.LoginAsync("ayesha", "Wrong12345");
        }

        Assert.True((await users.GetUserAsync(cashier.UserId)).IsLockedOut);
        await users.UnlockAsync(cashier.UserId);
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync("ayesha", StaffPassword)).Status);

        await using var db = host.CreateDbContext();
        foreach (var action in new[] { AuditActions.UserUpdated, AuditActions.UserPinRemoved, AuditActions.UserUnlocked })
        {
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == action), action);
        }
    }
}

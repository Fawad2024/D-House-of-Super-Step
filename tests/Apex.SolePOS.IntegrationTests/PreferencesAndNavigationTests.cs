using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

public sealed class PreferencesAndNavigationTests
{
    private static async Task<Guid> RoleIdAsync(TestHost host, string name) =>
        (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == name).Id;

    [Fact]
    public async Task Preferences_are_saved_and_returned_at_the_next_sign_in()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();

        var updated = await host.Get<UserPreferencesService>().SaveAsync(UiTheme.Dark, NavigationMode.Simple);
        Assert.Equal(UiTheme.Dark, updated.Theme);
        Assert.Equal(NavigationMode.Simple, updated.NavigationMode);

        host.Session.SignOut();
        var again = await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        Assert.Equal(UiTheme.Dark, again.Theme);
        Assert.Equal(NavigationMode.Simple, again.EffectiveNavigationMode);
    }

    [Fact]
    public async Task Cashier_gets_the_simple_menu_and_cannot_save_the_advanced_one()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashier = await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier));

        Assert.False(cashier.CanUseAdvancedNavigation);
        Assert.Equal(NavigationMode.Simple, cashier.NavigationMode);
        Assert.Equal(NavigationMode.Simple, cashier.EffectiveNavigationMode);

        var ex = await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            host.Get<UserPreferencesService>().SaveAsync(UiTheme.Light, NavigationMode.Advanced));
        Assert.Equal(Permissions.NavigationAdvanced, ex.Permission);

        // A cashier may still choose a theme.
        var updated = await host.Get<UserPreferencesService>().SaveAsync(UiTheme.Dark, NavigationMode.Simple);
        Assert.Equal(UiTheme.Dark, updated.Theme);
    }

    [Fact]
    public async Task Effective_menu_falls_back_to_simple_when_the_permission_is_removed()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var manager = await host.CreateAndSignInAsync("manager1", await RoleIdAsync(host, SystemRoles.Manager));
        Assert.Equal(NavigationMode.Advanced, manager.NavigationMode);

        await using (var db = host.CreateDbContext())
        {
            var role = await db.Roles.Include(r => r.Permissions).SingleAsync(r => r.Name == SystemRoles.Manager);
            role.Revoke(Permissions.NavigationAdvanced);
            await db.SaveChangesAsync();
        }

        host.Session.SignOut();
        var again = await host.SignInAsync("manager1", "Staff12345");
        Assert.Equal(NavigationMode.Advanced, again.NavigationMode); // stored preference is kept…
        Assert.Equal(NavigationMode.Simple, again.EffectiveNavigationMode); // …but the role decides.
    }

    [Fact]
    public async Task Preferences_require_a_signed_in_user()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            host.Get<UserPreferencesService>().SaveAsync(UiTheme.Dark, NavigationMode.Simple));
    }

    [Fact]
    public async Task Database_rejects_unknown_preference_values()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE Users SET Theme = 'Purple'"));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE Users SET NavigationMode = 'Expert'"));
    }

    [Fact]
    public async Task Status_bar_shows_business_branch_and_last_backup()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var info = await host.Get<StatusBarService>().GetAsync();
        Assert.Equal("Main Branch", info.BranchName);
        Assert.Null(info.LastBackupUtc);

        await host.Get<BackupService>().CreateBackupAsync(host.Directory);
        Assert.Equal(host.Clock.Now.UtcDateTime, (await host.Get<StatusBarService>().GetAsync()).LastBackupUtc);

        host.Session.SignOut();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<StatusBarService>().GetAsync());
    }

    [Fact]
    public async Task Menu_entries_follow_the_role_in_both_modes()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var cashier = await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier));

        foreach (var mode in new[] { NavigationMode.Simple, NavigationMode.Advanced })
        {
            var visible = NavigationCatalog.VisibleTo(mode, cashier.HasPermission);
            Assert.DoesNotContain(visible, e => e.Key == ModuleKeys.Users);
            Assert.DoesNotContain(visible, e => e.Key == ModuleKeys.AuditLogs);
            Assert.DoesNotContain(visible, e => e.Key == ModuleKeys.Settings && e.IsAvailable && !cashier.HasPermission(Permissions.SettingsView));
        }

        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Users, cashier.HasPermission));
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Help, cashier.HasPermission));
    }

    [Fact]
    public async Task New_default_permissions_are_granted_once_and_an_administrators_removal_is_kept()
    {
        await using var host = await TestHost.CreateAsync();

        // Simulate a database created by a version without navigation.advanced.
        await using (var db = host.CreateDbContext())
        {
            var manager = await db.Roles.Include(r => r.Permissions).SingleAsync(r => r.Name == SystemRoles.Manager);
            manager.Revoke(Permissions.NavigationAdvanced);
            var applied = await db.AppSettings.SingleAsync(s => s.Key == AppSettingKeys.DefaultPermissionsApplied);
            Assert.Contains(Permissions.NavigationAdvanced, applied.Value, StringComparison.Ordinal);
            applied.SetValue(string.Join(',', applied.Value.Split(',').Where(p => p != Permissions.NavigationAdvanced)), host.Clock.Now.UtcDateTime);
            await db.SaveChangesAsync();
        }

        // Upgrade: the new permission is granted to the role that has it by default.
        await host.Get<IDatabaseInitializer>().InitializeAsync();
        await using (var db = host.CreateDbContext())
        {
            var manager = await db.Roles.Include(r => r.Permissions).SingleAsync(r => r.Name == SystemRoles.Manager);
            Assert.True(manager.HasPermission(Permissions.NavigationAdvanced));
            var cashier = await db.Roles.Include(r => r.Permissions).SingleAsync(r => r.Name == SystemRoles.Cashier);
            Assert.False(cashier.HasPermission(Permissions.NavigationAdvanced));

            // An administrator then removes it on purpose.
            manager.Revoke(Permissions.NavigationAdvanced);
            await db.SaveChangesAsync();
        }

        // Later starts do not grant it again.
        await host.Get<IDatabaseInitializer>().InitializeAsync();
        await using (var db = host.CreateDbContext())
        {
            var manager = await db.Roles.Include(r => r.Permissions).SingleAsync(r => r.Name == SystemRoles.Manager);
            Assert.False(manager.HasPermission(Permissions.NavigationAdvanced));
        }
    }
}

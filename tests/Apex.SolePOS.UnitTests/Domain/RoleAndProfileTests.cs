using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class RoleAndProfileTests
{
    [Fact]
    public void Owner_default_permissions_include_every_permission()
    {
        Assert.Equal(Permissions.All.Keys.Order(), SystemRoles.DefaultPermissions[SystemRoles.Owner].Order());
    }

    [Fact]
    public void Administrator_runs_the_system_but_does_not_see_profit_or_balances()
    {
        var admin = SystemRoles.DefaultPermissions[SystemRoles.Administrator];
        Assert.Contains(Permissions.UsersManage, admin);
        Assert.Contains(Permissions.PermissionsManage, admin);
        Assert.Contains(Permissions.BackupRestore, admin);
        Assert.DoesNotContain(Permissions.DashboardNetProfit, admin);
        Assert.DoesNotContain(Permissions.DashboardFinancialBalances, admin);
        Assert.DoesNotContain(Permissions.AccountsViewSalaries, admin);
        Assert.DoesNotContain(Permissions.AccountsClosePeriod, admin);
    }

    [Theory]
    [InlineData("dashboard.purchase_costs")]
    [InlineData("dashboard.gross_profit")]
    [InlineData("dashboard.net_profit")]
    [InlineData("dashboard.financial_balances")]
    [InlineData("purchasing.view_supplier_cost")]
    [InlineData("accounts.view_profit")]
    [InlineData("accounts.view_confidential_expenses")]
    [InlineData("accounts.view_salaries")]
    [InlineData("accounts.view_financial_reports")]
    [InlineData("accounts.view_expenses")]
    public void Cashier_never_sees_costs_profit_balances_confidential_expenses_or_salaries(string permission)
    {
        Assert.True(Permissions.All.ContainsKey(permission), "Permission codes are stored in the database and must not change.");
        Assert.DoesNotContain(permission, SystemRoles.DefaultPermissions[SystemRoles.Cashier]);
    }

    [Fact]
    public void Cashier_defaults_cover_selling_holding_bills_exchanges_their_shift_and_stock_lookup()
    {
        Assert.Equal(
            new[] { Permissions.DashboardView, Permissions.SalesCreate, Permissions.SalesHold, Permissions.SalesResume, Permissions.SalesExchange, Permissions.SalesShift,
                Permissions.InventoryViewStock }.Order(),
            SystemRoles.DefaultPermissions[SystemRoles.Cashier].Order());
    }

    [Fact]
    public void Every_default_role_exists_has_a_description_and_only_known_permissions()
    {
        Assert.Equal(8, SystemRoles.All.Count);
        foreach (var role in SystemRoles.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(SystemRoles.Descriptions[role]));
            Assert.All(SystemRoles.DefaultPermissions[role], code => Assert.True(Permissions.All.ContainsKey(code), $"{role}: {code}"));
        }

        Assert.DoesNotContain(Permissions.UsersManage, SystemRoles.DefaultPermissions[SystemRoles.Auditor]);
        Assert.Contains(Permissions.AuditLogView, SystemRoles.DefaultPermissions[SystemRoles.Auditor]);
    }

    [Fact]
    public void Every_permission_belongs_to_one_of_the_six_categories_and_codes_are_unique()
    {
        Assert.Equal(Permissions.Definitions.Count, Permissions.Definitions.Select(d => d.Code).Distinct(StringComparer.Ordinal).Count());
        Assert.All(Permissions.Definitions, d => Assert.Contains(d.Category, PermissionCategories.All));
        Assert.All(PermissionCategories.All, c => Assert.Contains(Permissions.Definitions, d => d.Category == c));
    }

    [Fact]
    public void The_owner_role_keeps_every_permission()
    {
        var owner = new Role(SystemRoles.Owner, "Owner", isSystem: true);
        Assert.Throws<DomainException>(() => owner.SetPermissions([Permissions.DashboardView]));
        Assert.Throws<DomainException>(() => owner.Revoke(Permissions.DashboardView));
    }

    [Fact]
    public void Cashier_cannot_manage_users_or_settings_by_default()
    {
        var cashier = SystemRoles.DefaultPermissions[SystemRoles.Cashier];
        Assert.DoesNotContain(Permissions.UsersManage, cashier);
        Assert.DoesNotContain(Permissions.SettingsManage, cashier);
        Assert.DoesNotContain(Permissions.AuditLogView, cashier);
    }

    [Fact]
    public void Every_default_permission_is_a_known_permission()
    {
        foreach (var permission in SystemRoles.DefaultPermissions.Values.SelectMany(p => p))
        {
            Assert.True(Permissions.All.ContainsKey(permission), permission);
        }
    }

    [Fact]
    public void Granting_an_unknown_permission_is_rejected()
    {
        var role = new Role("Test", "Test role", isSystem: false);
        Assert.Throws<DomainException>(() => role.Grant("does.not.exist"));
    }

    [Fact]
    public void Granting_twice_does_not_duplicate()
    {
        var role = new Role("Test", "Test role", isSystem: false);
        role.Grant(Permissions.UsersView);
        role.Grant(Permissions.UsersView);
        Assert.Single(role.Permissions);
    }
}

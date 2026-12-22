using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Application;

public sealed class NavigationCatalogTests
{
    [Fact]
    public void Simple_menu_matches_the_specification_in_order()
    {
        Assert.Equal(
            ["Dashboard", "New Sale", "Cash and Shifts", "Products", "Stock", "Purchases", "Returns and Exchanges", "Expenses", "Reports"],
            NavigationCatalog.Simple.Select(e => e.Title));
    }

    [Fact]
    public void Advanced_menu_matches_the_specification_in_order()
    {
        Assert.Equal(
            [
                "Dashboard", "Point of Sale", "Sales History", "Returns and Exchanges", "Cash and Shifts", "Products", "Categories and Brands", "Inventory",
                "Stock Adjustments", "Stock Transfers", "Stock Counts", "Purchases", "Suppliers", "Customers", "Promotions", "Accounts",
                "Expenses", "Tax and FBR", "Employees", "Reports", "Barcode and Labels", "Users and Permissions", "Audit Logs", "Backup and Restore",
                "Counters and Computers", "Settings", "Help and Support",
            ],
            NavigationCatalog.Advanced.Select(e => e.Title));
    }

    [Fact]
    public void Every_simple_entry_opens_a_module_of_the_advanced_menu()
    {
        var advancedKeys = NavigationCatalog.Advanced.Select(e => e.Key).ToHashSet();
        Assert.All(NavigationCatalog.Simple, e => Assert.Contains(e.Key, advancedKeys));
        Assert.Equal(NavigationCatalog.Advanced.Count, advancedKeys.Count); // keys are unique
    }

    [Fact]
    public void Available_modules_are_protected_by_a_real_permission()
    {
        foreach (var entry in NavigationCatalog.Advanced.Where(e => e.IsAvailable && e.Permission is not null))
        {
            Assert.True(Permissions.All.ContainsKey(entry.Permission!), entry.Key);
        }

        Assert.All(NavigationCatalog.Advanced.Where(e => !e.IsAvailable), e => Assert.Null(e.Permission));
    }

    [Fact]
    public void Barcode_and_labels_open_with_the_print_labels_permission()
    {
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Barcodes, p => p == Permissions.InventoryPrintLabels));
        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Barcodes, p => p == Permissions.InventoryViewStock));
        Assert.False(NavigationCatalog.CanOpen("no-such-module", _ => true));
        Assert.All(NavigationCatalog.Advanced, e => Assert.True(e.IsAvailable, e.Key)); // every module of Phase 1 is built
        foreach (var (role, opens) in new[] { (SystemRoles.Manager, true), (SystemRoles.InventoryManager, true), (SystemRoles.PurchaseOfficer, true), (SystemRoles.Cashier, false) })
        {
            Assert.Equal(opens, NavigationCatalog.CanOpen(ModuleKeys.Barcodes, SystemRoles.DefaultPermissions[role].Contains));
        }
    }

    [Fact]
    public void Visible_entries_depend_on_permissions()
    {
        var none = NavigationCatalog.VisibleTo(NavigationMode.Advanced, _ => false);
        Assert.DoesNotContain(none, e => e.Key == ModuleKeys.Users);
        Assert.Contains(none, e => e.Key == ModuleKeys.Help); // needs no permission

        var all = NavigationCatalog.VisibleTo(NavigationMode.Advanced, _ => true);
        Assert.Equal(NavigationCatalog.Advanced.Count, all.Count);
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Users, p => p == Permissions.UsersView));
    }

    [Fact]
    public void Returns_and_exchanges_open_with_either_the_return_or_the_exchange_permission()
    {
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Returns, p => p == Permissions.SalesExchange)); // a cashier
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Returns, p => p == Permissions.SalesReturn));
        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Returns, p => p == Permissions.SalesCreate));
        Assert.Contains(NavigationCatalog.VisibleTo(NavigationMode.Simple, p => p == Permissions.SalesReturn), e => e.Key == ModuleKeys.Returns && e.IsAvailable);
        Assert.DoesNotContain(NavigationCatalog.VisibleTo(NavigationMode.Advanced, _ => false), e => e.Key == ModuleKeys.Returns);
    }

    [Fact]
    public void Accounts_open_for_people_who_see_the_figures_or_receive_customer_payments()
    {
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Accounts, p => p is Permissions.AccountsViewFinancialReports or Permissions.AccountsViewProfit));
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Accounts, p => p == Permissions.AccountsReceivePayments));
        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Accounts, p => p == Permissions.AccountsViewFinancialReports)); // the reports show profit
        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Accounts, p => p == Permissions.AccountsViewProfit));
        foreach (var (role, opens) in new[] { (SystemRoles.Owner, true), (SystemRoles.Accountant, true), (SystemRoles.Auditor, true), (SystemRoles.Cashier, false) })
        {
            Assert.Equal(opens, NavigationCatalog.CanOpen(ModuleKeys.Accounts, SystemRoles.DefaultPermissions[role].Contains));
        }
    }

    [Fact]
    public void Purchases_and_suppliers_open_with_the_purchasing_view_permission()
    {
        foreach (var key in new[] { ModuleKeys.Purchases, ModuleKeys.Suppliers })
        {
            Assert.True(NavigationCatalog.CanOpen(key, p => p == Permissions.PurchasingView), key);
            Assert.False(NavigationCatalog.CanOpen(key, p => p == Permissions.InventoryViewStock), key);
        }

        Assert.Contains(NavigationCatalog.Simple, e => e.Key == ModuleKeys.Purchases && e.IsAvailable);
    }

    [Fact]
    public void Only_administrator_and_manager_get_the_advanced_menu_by_default()
    {
        Assert.Contains(Permissions.NavigationAdvanced, SystemRoles.DefaultPermissions[SystemRoles.Administrator]);
        Assert.Contains(Permissions.NavigationAdvanced, SystemRoles.DefaultPermissions[SystemRoles.Manager]);
        Assert.DoesNotContain(Permissions.NavigationAdvanced, SystemRoles.DefaultPermissions[SystemRoles.Cashier]);
    }

    [Fact]
    public void The_till_and_the_sales_history_open_with_the_new_sale_permission()
    {
        foreach (var key in new[] { ModuleKeys.PointOfSale, ModuleKeys.SalesHistory })
        {
            Assert.True(NavigationCatalog.CanOpen(key, p => p == Permissions.SalesCreate), key);
            Assert.False(NavigationCatalog.CanOpen(key, p => p == Permissions.InventoryViewStock), key);
        }

        Assert.Contains(NavigationCatalog.Simple, e => e.Key == ModuleKeys.PointOfSale && e.Title == "New Sale" && e.IsAvailable);
        Assert.Contains(NavigationCatalog.Advanced, e => e.Key == ModuleKeys.PointOfSale && e.Title == "Point of Sale" && e.IsAvailable);
    }
}

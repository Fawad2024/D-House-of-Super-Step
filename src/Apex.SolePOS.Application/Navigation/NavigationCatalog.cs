using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.Application.Navigation;

/// <summary>Stable identifiers of the application's modules (used by the menus and keyboard shortcuts).</summary>
public static class ModuleKeys
{
    public const string Dashboard = "dashboard";
    public const string PointOfSale = "pos";
    public const string SalesHistory = "sales-history";
    public const string Returns = "returns";
    public const string Cash = "cash";
    public const string Products = "products";
    public const string CategoriesAndBrands = "categories-brands";
    public const string Inventory = "inventory";
    public const string StockAdjustments = "stock-adjustments";
    public const string StockTransfers = "stock-transfers";
    public const string StockCounts = "stock-counts";
    public const string Purchases = "purchases";
    public const string Suppliers = "suppliers";
    public const string Customers = "customers";
    public const string Promotions = "promotions";
    public const string Accounts = "accounts";
    public const string Expenses = "expenses";
    public const string Tax = "tax";
    public const string Employees = "employees";
    public const string Reports = "reports";
    public const string Barcodes = "barcodes";
    public const string Users = "users";
    public const string AuditLogs = "audit";
    public const string Backup = "backup";
    public const string Counters = "counters";
    public const string Settings = "settings";
    public const string Help = "help";
}

/// <summary>
/// One entry of a menu. <see cref="IsAvailable"/> is false for modules planned for a later phase: they are shown
/// disabled and marked "coming soon" so staff can see what is planned, and they cannot be opened.
/// <see cref="Permission"/> is null when every signed-in user may open the module.
/// </summary>
public sealed record NavigationEntry(string Key, string Title, string Description, string? Permission, bool IsAvailable)
{
    /// <summary>A second permission that also opens the module (e.g. returns open with "Process return" or "Process exchange").</summary>
    public string? OrPermission { get; init; }

    /// <summary>A third permission that also opens the module.</summary>
    public string? OrElsePermission { get; init; }

    /// <summary>A permission needed together with <see cref="Permission"/> (the accounts need both the reports and the profit permission).</summary>
    public string? AndPermission { get; init; }

    /// <summary>Opens the module when the person may open any of these (the Reports page: any report of the catalogue).</summary>
    public IReadOnlyList<IReadOnlyList<string>>? AnyOfAll { get; init; }

    /// <summary>True when the entry needs no permission or the person holds one of its permissions.</summary>
    public bool AllowedBy(Func<string, bool> hasPermission)
    {
        ArgumentNullException.ThrowIfNull(hasPermission);
        if (AnyOfAll is not null)
        {
            return AnyOfAll.Any(set => set.All(hasPermission));
        }

        return Permission is null || (hasPermission(Permission) && (AndPermission is null || hasPermission(AndPermission)))
            || (OrPermission is not null && hasPermission(OrPermission)) || (OrElsePermission is not null && hasPermission(OrElsePermission));
    }
}

/// <summary>
/// The two main menus. The menus only decide what is <em>shown</em>; every application service still checks the
/// user's permission itself, so a hidden or visible menu entry never grants or removes access.
/// </summary>
public static class NavigationCatalog
{
    private static readonly NavigationEntry Dashboard = new(ModuleKeys.Dashboard, "Dashboard", "Today at a glance", Permissions.DashboardView, true);
    private static readonly NavigationEntry PointOfSale = new(ModuleKeys.PointOfSale, "New Sale", "Sell to a customer", Permissions.SalesCreate, true);
    private static readonly NavigationEntry Reports = new(ModuleKeys.Reports, "Reports", "Sales, stock, purchase, customer, expense, financial and admin reports", null, true)
    {
        AnyOfAll = [.. Apex.SolePOS.Application.Reports.ReportCatalog.All.Select(r => r.Needs).DistinctBy(n => string.Join('|', n))],
    };
    private static readonly NavigationEntry Returns = new(ModuleKeys.Returns, "Returns and Exchanges", "Take back or exchange sold items", Permissions.SalesExchange, true)
    {
        OrPermission = Permissions.SalesReturn,
    };
    private static readonly NavigationEntry Cash = new(ModuleKeys.Cash, "Cash and Shifts", "Open and close shifts, count the cash", Permissions.SalesShift, true)
    {
        OrPermission = Permissions.SalesCashReports,
    };
    private static readonly NavigationEntry Products = new(ModuleKeys.Products, "Products", "Articles, sizes, colours and prices", Permissions.InventoryViewStock, true);
    private static readonly NavigationEntry Purchases = new(ModuleKeys.Purchases, "Purchases", "Stock bought from suppliers", Permissions.PurchasingView, true);
    private static readonly NavigationEntry Expenses = new(ModuleKeys.Expenses, "Expenses", "Rent, electricity, salaries and other running costs", Permissions.AccountsViewExpenses, true)
    {
        OrPermission = Permissions.AccountsCreateExpense,
        OrElsePermission = Permissions.AccountsApproveExpense,
    };

    /// <summary>Daily shop tasks only.</summary>
    public static IReadOnlyList<NavigationEntry> Simple { get; } =
    [
        Dashboard,
        PointOfSale,
        Cash,
        Products,
        new(ModuleKeys.Inventory, "Stock", "What is in the shop", Permissions.InventoryViewStock, true),
        Purchases,
        Returns,
        Expenses,
        Reports,
    ];

    /// <summary>Every module.</summary>
    public static IReadOnlyList<NavigationEntry> Advanced { get; } =
    [
        Dashboard,
        PointOfSale with { Title = "Point of Sale" },
        new(ModuleKeys.SalesHistory, "Sales History", "Past sales and receipts", Permissions.SalesCreate, true),
        Returns,
        Cash,
        Products,
        new(ModuleKeys.CategoriesAndBrands, "Categories and Brands", "Organise products", Permissions.InventoryViewStock, true),
        new(ModuleKeys.Inventory, "Inventory", "Stock on hand by size and colour", Permissions.InventoryViewStock, true),
        new(ModuleKeys.StockAdjustments, "Stock Adjustments", "Damaged, missing and found stock", Permissions.InventoryViewStock, true),
        new(ModuleKeys.StockTransfers, "Stock Transfers", "Move stock between locations", Permissions.InventoryViewStock, true),
        new(ModuleKeys.StockCounts, "Stock Counts", "Count the shelves and correct the stock", Permissions.InventoryViewStock, true),
        Purchases,
        new(ModuleKeys.Suppliers, "Suppliers", "Supplier details, balances and payments", Permissions.PurchasingView, true),
        new(ModuleKeys.Customers, "Customers", "Details, history, loyalty points and gift cards", Permissions.CustomersView, true),
        new(ModuleKeys.Promotions, "Promotions", "Offers, coupons and seasonal collections", Permissions.PromotionsView, true),
        new(ModuleKeys.Accounts, "Accounts", "Profit, cash, banks, ledgers and closing", Permissions.AccountsViewFinancialReports, true)
        {
            AndPermission = Permissions.AccountsViewProfit,
            OrPermission = Permissions.AccountsReceivePayments, // customer payments and gift cards only
        },
        Expenses,
        new(ModuleKeys.Tax, "Tax and FBR", "Tax groups and rates, tax rules and optional FBR reporting", Permissions.TaxView, true),
        new(ModuleKeys.Employees, "Employees", "Staff, attendance, targets, salaries and commission", Permissions.EmployeesView, true),
        Reports,
        new(ModuleKeys.Barcodes, "Barcode and Labels", "Shoe box labels, barcodes and the label print history", Permissions.InventoryPrintLabels, true),
        new(ModuleKeys.Users, "Users and Permissions", "Staff accounts and roles", Permissions.UsersView, true),
        new(ModuleKeys.AuditLogs, "Audit Logs", "Who did what, and when", Permissions.AuditLogView, true),
        new(ModuleKeys.Backup, "Backup and Restore", "Protect the shop's data", Permissions.BackupCreate, true),
        new(ModuleKeys.Counters, "Counters and Computers", "Billing counters and the computers that use them", Permissions.SettingsView, true),
        new(ModuleKeys.Settings, "Settings", "Business details and devices", Permissions.SettingsView, true),
        new(ModuleKeys.Help, "Help and Support", "Shortcuts, support and version", null, true),
    ];

    public static IReadOnlyList<NavigationEntry> For(NavigationMode mode) => mode == NavigationMode.Advanced ? Advanced : Simple;

    /// <summary>
    /// The entries a user sees: available modules they are allowed to open, plus planned modules (shown disabled).
    /// </summary>
    public static IReadOnlyList<NavigationEntry> VisibleTo(NavigationMode mode, Func<string, bool> hasPermission)
    {
        ArgumentNullException.ThrowIfNull(hasPermission);
        return [.. For(mode).Where(e => !e.IsAvailable || e.AllowedBy(hasPermission))];
    }

    /// <summary>Finds a module in either menu (both menus share the same modules).</summary>
    public static NavigationEntry? Find(string key) =>
        Advanced.FirstOrDefault(e => e.Key == key) ?? Simple.FirstOrDefault(e => e.Key == key);

    /// <summary>Whether a user with the given permissions may open the module.</summary>
    public static bool CanOpen(string key, Func<string, bool> hasPermission)
    {
        ArgumentNullException.ThrowIfNull(hasPermission);
        return Find(key) is { IsAvailable: true } entry && entry.AllowedBy(hasPermission);
    }
}

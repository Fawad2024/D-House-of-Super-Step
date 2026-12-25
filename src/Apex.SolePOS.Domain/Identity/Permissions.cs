namespace Apex.SolePOS.Domain.Identity;

/// <summary>The groups shown in the permission editor, in display order.</summary>
public static class PermissionCategories
{
    public const string Dashboard = "Dashboard";
    public const string Sales = "Sales";
    public const string Customers = "Customers";
    public const string Employees = "Employees";
    public const string Inventory = "Inventory";
    public const string Purchasing = "Purchasing";
    public const string Accounts = "Accounts";
    public const string Administration = "Administration";

    public static IReadOnlyList<string> All { get; } = [Dashboard, Sales, Customers, Employees, Inventory, Purchasing, Accounts, Administration];
}

/// <summary>One permission: its stored code, its group, a short name and an explanation for the permission editor.</summary>
public sealed record PermissionDefinition(string Code, string Category, string Name, string Description);

/// <summary>
/// Permission codes checked by application services. New modules add their permissions here.
/// Codes are stored in the database, so an existing code must never be renamed.
/// </summary>
public static class Permissions
{
    // Dashboard
    public const string DashboardView = "dashboard.view";
    public const string DashboardSales = "dashboard.sales";
    public const string DashboardPurchaseCosts = "dashboard.purchase_costs";
    public const string DashboardGrossProfit = "dashboard.gross_profit";
    public const string DashboardNetProfit = "dashboard.net_profit";
    public const string DashboardFinancialBalances = "dashboard.financial_balances";

    // Sales
    public const string SalesCreate = "sales.create";
    public const string SalesHold = "sales.hold";
    public const string SalesResume = "sales.resume";
    public const string SalesDiscount = "sales.discount";
    public const string SalesPriceOverride = "sales.price_override";
    public const string SalesCancelDraft = "sales.cancel_draft";
    public const string SalesReprint = "sales.reprint";
    public const string SalesReturn = "sales.return";
    public const string SalesExchange = "sales.exchange";
    public const string SalesApproveRefund = "sales.approve_refund";
    public const string SalesDiscountOverride = "sales.discount_override";
    public const string SalesCreditLimit = "sales.credit_limit";
    public const string SalesViewAll = "sales.view_all";
    public const string SalesShift = "sales.shift";
    public const string SalesApproveCash = "sales.approve_cash";
    public const string SalesCashReports = "sales.cash_reports";
    public const string PromotionsView = "promotions.view";
    public const string PromotionsManage = "promotions.manage";

    // Customers
    public const string CustomersView = "customers.view";
    public const string CustomersManage = "customers.manage";
    public const string CustomersLoyalty = "customers.loyalty";

    // Employees
    public const string EmployeesView = "employees.view";
    public const string EmployeesManage = "employees.manage";
    public const string EmployeesAttendance = "employees.attendance";
    public const string EmployeesPay = "employees.pay";

    // Inventory
    public const string InventoryViewStock = "inventory.view_stock";
    public const string InventoryAddProduct = "inventory.add_product";
    public const string InventoryEditProduct = "inventory.edit_product";
    public const string InventoryChangePrices = "inventory.change_prices";
    public const string InventoryAdjustStock = "inventory.adjust_stock";
    public const string InventoryApproveAdjustment = "inventory.approve_adjustment";
    public const string InventoryTransferStock = "inventory.transfer_stock";
    public const string InventoryApproveCount = "inventory.approve_count";
    public const string InventoryManageCategories = "inventory.manage_categories";
    public const string InventoryApproveTransfer = "inventory.approve_transfer";
    public const string InventoryManageLocations = "inventory.manage_locations";
    public const string InventoryPrintLabels = "inventory.print_labels";

    // Purchasing
    public const string PurchasingView = "purchasing.view";
    public const string PurchasingManageSuppliers = "purchasing.manage_suppliers";
    public const string PurchasingCreate = "purchasing.create";
    public const string PurchasingApprove = "purchasing.approve";
    public const string PurchasingReceiveGoods = "purchasing.receive_goods";
    public const string PurchasingViewSupplierCost = "purchasing.view_supplier_cost";
    public const string PurchasingSupplierReturn = "purchasing.supplier_return";
    public const string PurchasingSupplierPayment = "purchasing.supplier_payment";

    // Accounts
    public const string AccountsCreateExpense = "accounts.create_expense";
    public const string AccountsApproveExpense = "accounts.approve_expense";
    public const string AccountsViewExpenses = "accounts.view_expenses";
    public const string AccountsViewConfidentialExpenses = "accounts.view_confidential_expenses";
    public const string AccountsViewSalaries = "accounts.view_salaries";
    public const string AccountsManageExpenses = "accounts.manage_expenses";
    public const string AccountsOwnerMoney = "accounts.owner_money";
    public const string AccountsViewProfit = "accounts.view_profit";
    public const string AccountsViewFinancialReports = "accounts.view_financial_reports";
    public const string AccountsReceivePayments = "accounts.receive_payments";
    public const string AccountsPostJournal = "accounts.post_journal";
    public const string AccountsClosePeriod = "accounts.close_period";
    public const string TaxView = "accounts.view_tax";
    public const string TaxManage = "accounts.manage_tax";

    // Administration (the first codes date from version 1.0 and keep their original spelling)
    public const string UsersView = "users.view";
    public const string UsersManage = "users.manage";
    public const string UsersUnlock = "users.unlock";
    public const string RolesManage = "roles.manage";
    public const string PermissionsManage = "roles.permissions";
    public const string AuditLogView = "audit.view";
    public const string DataExport = "data.export";
    public const string BackupCreate = "backup.create";
    public const string BackupRestore = "backup.restore";
    public const string SettingsView = "settings.view";
    public const string SettingsManage = "settings.manage";
    public const string LicenseManage = "license.manage";
    public const string UpdatesManage = "updates.manage";
    public const string SupportDiagnostics = "support.diagnostics";
    public const string NavigationAdvanced = "navigation.advanced";

    /// <summary>Every permission in display order (grouped by <see cref="PermissionCategories"/>).</summary>
    public static IReadOnlyList<PermissionDefinition> Definitions { get; } =
    [
        new(DashboardView, PermissionCategories.Dashboard, "Open the dashboard", "See the home page with today's status."),
        new(DashboardSales, PermissionCategories.Dashboard, "View sales", "See sales totals and counts."),
        new(DashboardPurchaseCosts, PermissionCategories.Dashboard, "View purchase costs", "See what stock cost to buy."),
        new(DashboardGrossProfit, PermissionCategories.Dashboard, "View gross profit", "See sales minus the cost of the goods sold."),
        new(DashboardNetProfit, PermissionCategories.Dashboard, "View net profit", "See profit after expenses."),
        new(DashboardFinancialBalances, PermissionCategories.Dashboard, "View financial balances",
            "See cash and bank balances, supplier balances and the owner's capital."),

        new(SalesCreate, PermissionCategories.Sales, "Create sale", "Sell, search articles, take payment and print the receipt."),
        new(SalesHold, PermissionCategories.Sales, "Hold sale", "Put a bill aside to serve another customer."),
        new(SalesResume, PermissionCategories.Sales, "Resume sale", "Continue a bill that was put aside."),
        new(SalesDiscount, PermissionCategories.Sales, "Apply discount", "Give a discount on an item or a bill."),
        new(SalesPriceOverride, PermissionCategories.Sales, "Override selling price", "Sell at a price other than the price list."),
        new(SalesCancelDraft, PermissionCategories.Sales, "Cancel draft sale", "Throw away a bill that was not paid."),
        new(SalesReprint, PermissionCategories.Sales, "Reprint invoice", "Print an earlier receipt again."),
        new(SalesReturn, PermissionCategories.Sales, "Process return", "Take back sold items."),
        new(SalesExchange, PermissionCategories.Sales, "Process exchange", "Exchange sold items for others."),
        new(SalesApproveRefund, PermissionCategories.Sales, "Approve refund", "Allow money to be paid back to a customer."),
        new(SalesDiscountOverride, PermissionCategories.Sales, "Approve large discounts",
            "Give, or approve for a cashier, a discount above the shop's limit."),
        new(SalesCreditLimit, PermissionCategories.Sales, "Set customer credit limits", "Decide how much a customer may buy on credit."),
        new(SalesViewAll, PermissionCategories.Sales, "View all sales", "See the sales of every cashier and day (others see only their own sales of today)."),
        new(SalesShift, PermissionCategories.Sales, "Open and close shifts",
            "Open a shift with the cash in the drawer, record cash in and out, count the cash and close or hand over the shift."),
        new(SalesApproveCash, PermissionCategories.Sales, "Approve cash",
            "Put cash in or take it out, petty cash, bank deposits, expenses above the limit and cash differences; close any cashier's shift."),
        new(SalesCashReports, PermissionCategories.Sales, "View cash reports",
            "See every shift, the daily cash collection, payment methods, cashier performance and cash differences."),

        new(PromotionsView, PermissionCategories.Sales, "View promotions",
            "See the shop's offers, coupons and collections, and what the offers sold."),
        new(PromotionsManage, PermissionCategories.Sales, "Manage promotions",
            "Add, change and switch off offers and coupons, and choose the articles of a collection."),
        new(CustomersView, PermissionCategories.Customers, "View customers",
            "Open the Customers page: details, purchases, returns, favourite articles, loyalty points and reports."),
        new(CustomersManage, PermissionCategories.Customers, "Manage customers",
            "Change customer details, category and membership, switch customers off, and prepare payment reminders."),
        new(CustomersLoyalty, PermissionCategories.Customers, "Manage loyalty programme",
            "Set the rules for points, the VIP discount and membership levels, and correct a customer's points."),

        new(EmployeesView, PermissionCategories.Employees, "View employees",
            "Open the Employees page: staff details, attendance, sales and targets. Salaries and commission need \"View salaries\"."),
        new(EmployeesManage, PermissionCategories.Employees, "Manage employees", "Add and change staff, their branch and sales targets, and link them to a user account."),
        new(EmployeesAttendance, PermissionCategories.Employees, "Record attendance", "Mark who is present or absent, and record leave."),
        new(EmployeesPay, PermissionCategories.Employees, "Approve and pay staff", "Record salaries, approve commission, pay both and take them back. Also needs \"View salaries\"."),

        new(InventoryViewStock, PermissionCategories.Inventory, "View stock", "See available quantities by size, colour and location."),
        new(InventoryAddProduct, PermissionCategories.Inventory, "Add product", "Create new articles and variants."),
        new(InventoryEditProduct, PermissionCategories.Inventory, "Edit product", "Change article details."),
        new(InventoryChangePrices, PermissionCategories.Inventory, "Change prices", "Change selling prices."),
        new(InventoryAdjustStock, PermissionCategories.Inventory, "Adjust stock", "Prepare corrections of stock quantities."),
        new(InventoryApproveAdjustment, PermissionCategories.Inventory, "Approve adjustment", "Post stock corrections."),
        new(InventoryTransferStock, PermissionCategories.Inventory, "Transfer stock", "Prepare, dispatch and receive transfers between locations."),
        new(InventoryApproveTransfer, PermissionCategories.Inventory, "Approve transfer",
            "Approve a transfer before its stock leaves, and close a transfer with pairs that never arrived."),
        new(InventoryApproveCount, PermissionCategories.Inventory, "Approve stock count", "Post the result of a stock count."),
        new(InventoryManageCategories, PermissionCategories.Inventory, "Manage categories", "Add, rename and switch off product categories and brands."),
        new(InventoryManageLocations, PermissionCategories.Inventory, "Manage stock locations", "Add, rename and switch off shops and store rooms."),
        new(InventoryPrintLabels, PermissionCategories.Inventory, "Print labels", "Print shoe box labels and barcodes, and see the label print history."),

        new(PurchasingView, PermissionCategories.Purchasing, "View purchases and suppliers", "Open the Purchases and Suppliers pages and see purchases (prices only with \"View supplier cost\")."),
        new(PurchasingManageSuppliers, PermissionCategories.Purchasing, "Manage suppliers", "Add suppliers and change their details, credit limit and opening balance."),
        new(PurchasingCreate, PermissionCategories.Purchasing, "Create purchase", "Enter purchases and supplier bills, and prepare purchase orders."),
        new(PurchasingApprove, PermissionCategories.Purchasing, "Approve purchase", "Approve purchase orders, and close orders that will not be delivered in full."),
        new(PurchasingReceiveGoods, PermissionCategories.Purchasing, "Receive goods", "Record stock arriving from suppliers."),
        new(PurchasingViewSupplierCost, PermissionCategories.Purchasing, "View supplier cost", "See supplier prices and balances."),
        new(PurchasingSupplierReturn, PermissionCategories.Purchasing, "Process supplier return", "Send stock back to a supplier."),
        new(PurchasingSupplierPayment, PermissionCategories.Purchasing, "Record supplier payment", "Record money paid to suppliers."),

        new(AccountsCreateExpense, PermissionCategories.Accounts, "Create expense", "Record shop expenses."),
        new(AccountsApproveExpense, PermissionCategories.Accounts, "Approve expense", "Approve recorded expenses."),
        new(AccountsViewExpenses, PermissionCategories.Accounts, "View expenses", "See ordinary expenses."),
        new(AccountsViewConfidentialExpenses, PermissionCategories.Accounts, "View confidential expenses",
            "See expenses marked confidential."),
        new(AccountsViewSalaries, PermissionCategories.Accounts, "View employee salaries", "See salaries in employee records and expenses."),
        new(AccountsManageExpenses, PermissionCategories.Accounts, "Set up expenses", "Expense categories, monthly budgets and regular expenses."),
        new(AccountsOwnerMoney, PermissionCategories.Accounts, "Owner's money", "Record money the owner puts in or takes out."),
        new(AccountsViewProfit, PermissionCategories.Accounts, "View profit", "See profit figures in accounts."),
        new(AccountsViewFinancialReports, PermissionCategories.Accounts, "View financial reports", "See ledgers, trial balance and statements."),
        new(AccountsReceivePayments, PermissionCategories.Accounts, "Receive customer payments", "Take money customers owe, and sell gift cards."),
        new(AccountsPostJournal, PermissionCategories.Accounts, "Post journal entries", "Post manual journal entries."),
        new(AccountsClosePeriod, PermissionCategories.Accounts, "Close financial period", "Close a month or year so it cannot change."),
        new(TaxView, PermissionCategories.Accounts, "View tax", "See the tax groups and rates, the tax report and the FBR reporting status."),
        new(TaxManage, PermissionCategories.Accounts, "Manage tax and FBR", "Change tax groups, rates and rules, and the optional FBR reporting settings."),

        new(UsersView, PermissionCategories.Administration, "View users", "See staff accounts, sign-in history and sessions."),
        new(UsersManage, PermissionCategories.Administration, "Create users",
            "Create and edit users, assign roles and branches, reset passwords, enable or disable accounts and end sessions."),
        new(UsersUnlock, PermissionCategories.Administration, "Unlock accounts (manager approval)",
            "Unlock a locked account at the sign-in screen by signing in as manager."),
        new(RolesManage, PermissionCategories.Administration, "Manage roles", "Create, rename and delete custom roles."),
        new(PermissionsManage, PermissionCategories.Administration, "Manage permissions", "Choose what each role may do."),
        new(AuditLogView, PermissionCategories.Administration, "View audit logs", "See who did what, and when."),
        new(DataExport, PermissionCategories.Administration, "Export business data", "Save business data to files."),
        new(BackupCreate, PermissionCategories.Administration, "Backup database", "Make backup copies of the data."),
        new(BackupRestore, PermissionCategories.Administration, "Restore database", "Replace the data with a backup copy."),
        new(SettingsView, PermissionCategories.Administration, "View settings", "See business details and device settings."),
        new(SettingsManage, PermissionCategories.Administration, "Manage settings", "Change business details, devices and security settings."),
        new(LicenseManage, PermissionCategories.Administration, "Manage the licence", "Prepare the activation request and install licence files."),
        new(UpdatesManage, PermissionCategories.Administration, "Install program updates", "Check for updates, switch the automatic check on or off, and install a verified update."),
        new(SupportDiagnostics, PermissionCategories.Administration, "Save support diagnostics", "Save a file for software support with the program's state and errors, without business data."),
        new(NavigationAdvanced, PermissionCategories.Administration, "Use the full menu", "Switch to the advanced menu with every module."),
    ];

    /// <summary>Every permission code with its short name (for messages and the database's Permissions table).</summary>
    public static IReadOnlyDictionary<string, string> All { get; } = Definitions.ToDictionary(d => d.Code, d => d.Name, StringComparer.Ordinal);

    /// <summary>The definition of <paramref name="code"/>, or null when the code is unknown.</summary>
    public static PermissionDefinition? Find(string code) => Definitions.FirstOrDefault(d => d.Code == code);

    /// <summary>
    /// Permissions that make a role administrator-level: holders must always sign in with their password (no PIN).
    /// </summary>
    public static IReadOnlySet<string> Administrative { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        UsersManage, RolesManage, PermissionsManage, SettingsManage, BackupRestore,
    };
}

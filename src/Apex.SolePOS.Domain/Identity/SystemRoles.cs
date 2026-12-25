namespace Apex.SolePOS.Domain.Identity;

/// <summary>
/// Built-in roles created on first start. They cannot be renamed or deleted. Their permissions can be changed in the
/// permission editor, except the Owner's: the Owner always holds every permission.
/// </summary>
public static class SystemRoles
{
    public const string Owner = "Owner";
    public const string Administrator = "Administrator";
    public const string Manager = "Manager";
    public const string Cashier = "Cashier";
    public const string InventoryManager = "Inventory Manager";
    public const string PurchaseOfficer = "Purchase Officer";
    public const string Accountant = "Accountant";
    public const string Auditor = "Auditor";

    /// <summary>
    /// Permissions only the Owner (and, for accounts, the Accountant or Auditor) has by default: profit, balances,
    /// confidential expenses, salaries and the owner's own money.
    /// </summary>
    private static readonly string[] OwnerConfidential =
    [
        Permissions.DashboardGrossProfit,
        Permissions.DashboardNetProfit,
        Permissions.DashboardFinancialBalances,
        Permissions.AccountsViewConfidentialExpenses,
        Permissions.AccountsViewSalaries,
        Permissions.EmployeesPay,
        Permissions.AccountsOwnerMoney,
        Permissions.AccountsViewProfit,
        Permissions.AccountsClosePeriod,
    ];

    /// <summary>
    /// Default permissions of each built-in role. A permission introduced by a later version is granted to the
    /// built-in roles listed here once, when that version first starts (see the database initializer).
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> DefaultPermissions { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Owner] = [.. Permissions.All.Keys],
        [Administrator] = [.. Permissions.All.Keys.Except(OwnerConfidential, StringComparer.Ordinal)],
        [Manager] =
        [
            Permissions.DashboardView,
            Permissions.DashboardSales,
            Permissions.SalesCreate,
            Permissions.SalesHold,
            Permissions.SalesResume,
            Permissions.SalesDiscount,
            Permissions.SalesPriceOverride,
            Permissions.SalesCancelDraft,
            Permissions.SalesReprint,
            Permissions.SalesReturn,
            Permissions.SalesExchange,
            Permissions.SalesApproveRefund,
            Permissions.SalesDiscountOverride,
            Permissions.SalesCreditLimit,
            Permissions.SalesViewAll,
            Permissions.SalesShift,
            Permissions.SalesApproveCash,
            Permissions.SalesCashReports,
            Permissions.PromotionsView,
            Permissions.PromotionsManage,
            Permissions.CustomersView,
            Permissions.CustomersManage,
            Permissions.EmployeesView,
            Permissions.EmployeesManage,
            Permissions.EmployeesAttendance,
            Permissions.InventoryViewStock,
            Permissions.InventoryAddProduct,
            Permissions.InventoryEditProduct,
            Permissions.InventoryChangePrices,
            Permissions.InventoryAdjustStock,
            Permissions.InventoryApproveAdjustment,
            Permissions.InventoryTransferStock,
            Permissions.InventoryApproveTransfer,
            Permissions.InventoryApproveCount,
            Permissions.InventoryPrintLabels,
            Permissions.PurchasingView,
            Permissions.PurchasingManageSuppliers,
            Permissions.PurchasingCreate,
            Permissions.PurchasingReceiveGoods,
            Permissions.PurchasingSupplierReturn,
            Permissions.AccountsCreateExpense,
            Permissions.AccountsReceivePayments,
            Permissions.UsersView,
            Permissions.UsersUnlock,
            Permissions.AuditLogView,
            Permissions.BackupCreate,
            Permissions.SettingsView,
            Permissions.SupportDiagnostics,
            Permissions.TaxView,
            Permissions.NavigationAdvanced,
        ],
        // New sale, article search, available stock, payment, receipt, hold and resume, authorized exchanges.
        // Never purchase cost, profit, supplier balances, owner capital, confidential expenses or salaries.
        [Cashier] =
        [
            Permissions.DashboardView,
            Permissions.SalesCreate,
            Permissions.SalesHold,
            Permissions.SalesResume,
            Permissions.SalesExchange,
            Permissions.SalesShift,
            Permissions.InventoryViewStock,
        ],
        [InventoryManager] =
        [
            Permissions.DashboardView,
            Permissions.InventoryViewStock,
            Permissions.InventoryAddProduct,
            Permissions.InventoryEditProduct,
            Permissions.InventoryChangePrices,
            Permissions.InventoryAdjustStock,
            Permissions.InventoryApproveAdjustment,
            Permissions.InventoryTransferStock,
            Permissions.InventoryApproveTransfer,
            Permissions.InventoryApproveCount,
            Permissions.InventoryManageCategories,
            Permissions.InventoryManageLocations,
            Permissions.InventoryPrintLabels,
            Permissions.PurchasingView,
            Permissions.PurchasingReceiveGoods,
            Permissions.NavigationAdvanced,
        ],
        [PurchaseOfficer] =
        [
            Permissions.DashboardView,
            Permissions.DashboardPurchaseCosts,
            Permissions.InventoryViewStock,
            Permissions.InventoryAddProduct,
            Permissions.InventoryPrintLabels,
            Permissions.PurchasingView,
            Permissions.PurchasingManageSuppliers,
            Permissions.PurchasingCreate,
            Permissions.PurchasingReceiveGoods,
            Permissions.PurchasingViewSupplierCost,
            Permissions.PurchasingSupplierReturn,
            Permissions.NavigationAdvanced,
        ],
        [Accountant] =
        [
            Permissions.DashboardView,
            Permissions.DashboardSales,
            Permissions.DashboardPurchaseCosts,
            Permissions.DashboardGrossProfit,
            Permissions.DashboardNetProfit,
            Permissions.DashboardFinancialBalances,
            Permissions.SalesCreditLimit,
            Permissions.SalesViewAll,
            Permissions.SalesCashReports,
            Permissions.PromotionsView,
            Permissions.CustomersView,
            Permissions.CustomersManage,
            Permissions.EmployeesView,
            Permissions.EmployeesPay,
            Permissions.PurchasingView,
            Permissions.PurchasingManageSuppliers,
            Permissions.PurchasingViewSupplierCost,
            Permissions.PurchasingSupplierPayment,
            Permissions.AccountsCreateExpense,
            Permissions.AccountsApproveExpense,
            Permissions.AccountsViewExpenses,
            Permissions.AccountsViewSalaries,
            Permissions.AccountsManageExpenses,
            Permissions.AccountsOwnerMoney,
            Permissions.AccountsViewProfit,
            Permissions.AccountsViewFinancialReports,
            Permissions.AccountsReceivePayments,
            Permissions.AccountsPostJournal,
            Permissions.TaxView,
            Permissions.TaxManage,
            Permissions.DataExport,
            Permissions.NavigationAdvanced,
        ],
        // Read-only access to figures and records.
        [Auditor] =
        [
            Permissions.DashboardView,
            Permissions.DashboardSales,
            Permissions.DashboardPurchaseCosts,
            Permissions.DashboardGrossProfit,
            Permissions.DashboardNetProfit,
            Permissions.DashboardFinancialBalances,
            Permissions.SalesViewAll,
            Permissions.SalesCashReports,
            Permissions.PromotionsView,
            Permissions.CustomersView,
            Permissions.EmployeesView,
            Permissions.InventoryViewStock,
            Permissions.PurchasingView,
            Permissions.PurchasingViewSupplierCost,
            Permissions.AccountsViewExpenses,
            Permissions.AccountsViewProfit,
            Permissions.AccountsViewFinancialReports,
            Permissions.TaxView,
            Permissions.UsersView,
            Permissions.AuditLogView,
            Permissions.DataExport,
            Permissions.SettingsView,
            Permissions.NavigationAdvanced,
        ],
    };

    public static IReadOnlyDictionary<string, string> Descriptions { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Owner] = "The business owner: every function, including profit, balances and closing periods. Cannot be changed.",
        [Administrator] = "Runs the system: users, roles, settings, backups, products, stock and sales. No profit or balances.",
        [Manager] = "Runs the shop floor: sales with discounts and refunds, stock, receiving goods and approvals.",
        [Cashier] = "Sells at the counter: new sales, article search, stock check, payment, receipts, hold and resume, exchanges, own cash shift.",
        [InventoryManager] = "Looks after products and stock: adding articles, prices, adjustments, transfers and counts.",
        [PurchaseOfficer] = "Buys stock: purchase orders, receiving goods, supplier costs and supplier returns.",
        [Accountant] = "Keeps the books: expenses, supplier payments, journals, profit and financial reports.",
        [Auditor] = "Checks the records: can view figures, reports and the audit log but change nothing.",
    };

    /// <summary>Built-in roles in display order.</summary>
    public static IReadOnlyList<string> All { get; } = [Owner, Administrator, Manager, Cashier, InventoryManager, PurchaseOfficer, Accountant, Auditor];

    public static bool IsOwner(string normalizedRoleName) => normalizedRoleName == Role.Normalize(Owner);
}

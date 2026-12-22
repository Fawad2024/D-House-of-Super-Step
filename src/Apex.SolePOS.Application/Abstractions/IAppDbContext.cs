using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Purchasing;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.SystemData;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Apex.SolePOS.Application.Abstractions;

/// <summary>
/// The unit of work used by application services. Create one per operation through
/// <see cref="IAppDbContextFactory"/> and dispose it when the operation ends; contexts are never kept alive
/// by view models (keeps memory low and avoids stale data).
/// </summary>
public interface IAppDbContext : IAsyncDisposable, IDisposable
{
    // Organization
    DbSet<Organization> Organizations { get; }
    DbSet<Branch> Branches { get; }
    DbSet<Warehouse> Warehouses { get; }
    DbSet<Counter> Counters { get; }
    DbSet<Terminal> Terminals { get; }
    DbSet<BusinessSetting> BusinessSettings { get; }
    DbSet<AppSetting> AppSettings { get; }
    DbSet<DocumentSequence> DocumentSequences { get; }
    DbSet<BusinessLogo> BusinessLogos { get; }

    // Security
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<UserBranch> UserBranches { get; }
    DbSet<LoginHistory> LoginHistories { get; }
    DbSet<AuditLogEntry> AuditLogs { get; }
    DbSet<UserSession> UserSessions { get; }
    DbSet<ManagerApproval> ManagerApprovals { get; }

    // Product catalog
    DbSet<Product> Products { get; }
    DbSet<ProductVariant> ProductVariants { get; }
    DbSet<ProductBarcode> ProductBarcodes { get; }
    DbSet<LabelPrintJob> LabelPrintJobs { get; }
    DbSet<LabelPrintLine> LabelPrintLines { get; }
    DbSet<ProductImage> ProductImages { get; }
    DbSet<Category> Categories { get; }
    DbSet<SubCategory> SubCategories { get; }
    DbSet<Brand> Brands { get; }
    DbSet<Size> Sizes { get; }
    DbSet<SizeGroup> SizeGroups { get; }
    DbSet<Colour> Colours { get; }
    DbSet<Material> Materials { get; }
    DbSet<Collection> Collections { get; }
    DbSet<Season> Seasons { get; }
    DbSet<TaxCategory> TaxCategories { get; }
    DbSet<TaxCategoryRate> TaxCategoryRates { get; }
    DbSet<Domain.Tax.FbrSubmission> FbrSubmissions { get; }
    DbSet<Domain.Tax.FbrSubmissionAttempt> FbrSubmissionAttempts { get; }
    DbSet<PriceHistory> PriceHistories { get; }

    // Inventory
    DbSet<InventoryBalance> InventoryBalances { get; }
    DbSet<InventoryTransaction> InventoryTransactions { get; }
    DbSet<InventoryReservation> InventoryReservations { get; }
    DbSet<StockAdjustment> StockAdjustments { get; }
    DbSet<StockAdjustmentLine> StockAdjustmentLines { get; }
    DbSet<StockTransfer> StockTransfers { get; }
    DbSet<StockTransferLine> StockTransferLines { get; }
    DbSet<StockCount> StockCounts { get; }
    DbSet<StockCountLine> StockCountLines { get; }

    // Sales
    DbSet<Sale> Sales { get; }
    DbSet<ReceiptSnapshot> ReceiptSnapshots { get; }
    DbSet<SaleLine> SaleLines { get; }
    DbSet<SalePayment> SalePayments { get; }
    DbSet<SaleReturn> SaleReturns { get; }
    DbSet<SaleReturnLine> SaleReturnLines { get; }
    DbSet<Exchange> Exchanges { get; }
    DbSet<HeldSale> HeldSales { get; }
    DbSet<CashierShift> CashierShifts { get; }
    DbSet<CashMovement> CashMovements { get; }
    DbSet<CashCount> CashCounts { get; }
    DbSet<CashCountLine> CashCountLines { get; }

    // Purchasing
    DbSet<Supplier> Suppliers { get; }
    DbSet<SupplierProductReference> SupplierProductReferences { get; }
    DbSet<PurchaseOrder> PurchaseOrders { get; }
    DbSet<PurchaseOrderLine> PurchaseOrderLines { get; }
    DbSet<GoodsReceipt> GoodsReceipts { get; }
    DbSet<GoodsReceiptLine> GoodsReceiptLines { get; }
    DbSet<PurchaseInvoice> PurchaseInvoices { get; }
    DbSet<PurchaseInvoiceLine> PurchaseInvoiceLines { get; }
    DbSet<PurchaseReturn> PurchaseReturns { get; }
    DbSet<PurchaseReturnLine> PurchaseReturnLines { get; }
    DbSet<SupplierPayment> SupplierPayments { get; }
    DbSet<PurchaseInvoiceReceipt> PurchaseInvoiceReceipts { get; }
    DbSet<PurchaseOrderClosure> PurchaseOrderClosures { get; }
    DbSet<SupplierLedgerEntry> SupplierLedgerEntries { get; }

    // Customers
    DbSet<Customer> Customers { get; }
    DbSet<CustomerPayment> CustomerPayments { get; }
    DbSet<MembershipLevel> MembershipLevels { get; }
    DbSet<LoyaltyTransaction> LoyaltyTransactions { get; }
    DbSet<Promotion> Promotions { get; }
    DbSet<PromotionTarget> PromotionTargets { get; }
    DbSet<Coupon> Coupons { get; }
    DbSet<CollectionArticle> CollectionArticles { get; }
    DbSet<SalePromotion> SalePromotions { get; }
    DbSet<GiftCard> GiftCards { get; }
    DbSet<GiftCardTransaction> GiftCardTransactions { get; }

    // Accounting
    DbSet<Account> Accounts { get; }
    DbSet<FiscalYear> FiscalYears { get; }
    DbSet<AccountingPeriod> AccountingPeriods { get; }
    DbSet<JournalEntry> JournalEntries { get; }
    DbSet<JournalEntryLine> JournalEntryLines { get; }
    DbSet<Expense> Expenses { get; }
    DbSet<ExpenseCategory> ExpenseCategories { get; }
    DbSet<ExpenseAttachment> ExpenseAttachments { get; }
    DbSet<ExpensePayment> ExpensePayments { get; }
    DbSet<RecurringExpense> RecurringExpenses { get; }
    DbSet<ExpenseBudget> ExpenseBudgets { get; }
    DbSet<OwnerTransaction> OwnerTransactions { get; }
    DbSet<AccountVoucher> AccountVouchers { get; }
    DbSet<CustomerAccountEntry> CustomerAccountEntries { get; }
    DbSet<BankReconciliation> BankReconciliations { get; }
    DbSet<BankReconciliationLine> BankReconciliationLines { get; }
    DbSet<BankAccount> BankAccounts { get; }
    DbSet<PaymentMethod> PaymentMethods { get; }
    DbSet<OpeningBalance> OpeningBalances { get; }

    // Employees
    DbSet<Employee> Employees { get; }
    DbSet<Attendance> Attendances { get; }
    DbSet<CommissionRule> CommissionRules { get; }
    DbSet<CommissionTransaction> CommissionTransactions { get; }
    DbSet<EmployeeLeave> EmployeeLeaves { get; }
    DbSet<EmployeePay> EmployeePays { get; }
    DbSet<SalesTarget> SalesTargets { get; }

    // System
    DbSet<BackupHistory> BackupHistories { get; }
    DbSet<License> Licenses { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<PrintTemplate> PrintTemplates { get; }
    DbSet<PrintHistory> PrintHistories { get; }
    DbSet<IntegrationQueueItem> IntegrationQueue { get; }

    DatabaseFacade Database { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IAppDbContextFactory
{
    IAppDbContext CreateDbContext();
}

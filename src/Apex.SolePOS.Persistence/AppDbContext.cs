using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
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
using Apex.SolePOS.Persistence.Conventions;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Apex.SolePOS.Persistence;

/// <summary>
/// The database of the application. The same model runs on SQLite (standalone) and PostgreSQL (network); storage
/// differences are handled by <see cref="StoreConventions"/> and each provider has its own migrations.
/// </summary>
public sealed class AppDbContext : DbContext, IAppDbContext
{
    private readonly TimeProvider _timeProvider;
    private readonly IUserContext? _userContext;

    public AppDbContext(DbContextOptions<AppDbContext> options, TimeProvider timeProvider, IUserContext? userContext)
        : base(options)
    {
        _timeProvider = timeProvider;
        _userContext = userContext;
    }

    // Organization
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Counter> Counters => Set<Counter>();
    public DbSet<Terminal> Terminals => Set<Terminal>();
    public DbSet<BusinessSetting> BusinessSettings => Set<BusinessSetting>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<BusinessLogo> BusinessLogos => Set<BusinessLogo>();

    // Security
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserBranch> UserBranches => Set<UserBranch>();
    public DbSet<LoginHistory> LoginHistories => Set<LoginHistory>();
    public DbSet<AuditLogEntry> AuditLogs => Set<AuditLogEntry>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<ManagerApproval> ManagerApprovals => Set<ManagerApproval>();

    // Product catalog
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<ProductBarcode> ProductBarcodes => Set<ProductBarcode>();
    public DbSet<LabelPrintJob> LabelPrintJobs => Set<LabelPrintJob>();
    public DbSet<LabelPrintLine> LabelPrintLines => Set<LabelPrintLine>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<SubCategory> SubCategories => Set<SubCategory>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Size> Sizes => Set<Size>();
    public DbSet<SizeGroup> SizeGroups => Set<SizeGroup>();
    public DbSet<Colour> Colours => Set<Colour>();
    public DbSet<Material> Materials => Set<Material>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<TaxCategory> TaxCategories => Set<TaxCategory>();
    public DbSet<TaxCategoryRate> TaxCategoryRates => Set<TaxCategoryRate>();
    public DbSet<Domain.Tax.FbrSubmission> FbrSubmissions => Set<Domain.Tax.FbrSubmission>();
    public DbSet<Domain.Tax.FbrSubmissionAttempt> FbrSubmissionAttempts => Set<Domain.Tax.FbrSubmissionAttempt>();
    public DbSet<PriceHistory> PriceHistories => Set<PriceHistory>();

    // Inventory
    public DbSet<InventoryBalance> InventoryBalances => Set<InventoryBalance>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();
    public DbSet<InventoryReservation> InventoryReservations => Set<InventoryReservation>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockAdjustmentLine> StockAdjustmentLines => Set<StockAdjustmentLine>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<StockTransferLine> StockTransferLines => Set<StockTransferLine>();
    public DbSet<StockCount> StockCounts => Set<StockCount>();
    public DbSet<StockCountLine> StockCountLines => Set<StockCountLine>();

    // Sales
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<ReceiptSnapshot> ReceiptSnapshots => Set<ReceiptSnapshot>();
    public DbSet<SaleLine> SaleLines => Set<SaleLine>();
    public DbSet<SalePayment> SalePayments => Set<SalePayment>();
    public DbSet<SaleReturn> SaleReturns => Set<SaleReturn>();
    public DbSet<SaleReturnLine> SaleReturnLines => Set<SaleReturnLine>();
    public DbSet<Exchange> Exchanges => Set<Exchange>();
    public DbSet<HeldSale> HeldSales => Set<HeldSale>();
    public DbSet<CashierShift> CashierShifts => Set<CashierShift>();
    public DbSet<CashMovement> CashMovements => Set<CashMovement>();
    public DbSet<CashCount> CashCounts => Set<CashCount>();
    public DbSet<CashCountLine> CashCountLines => Set<CashCountLine>();

    // Purchasing
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<SupplierProductReference> SupplierProductReferences => Set<SupplierProductReference>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<GoodsReceiptLine> GoodsReceiptLines => Set<GoodsReceiptLine>();
    public DbSet<PurchaseInvoice> PurchaseInvoices => Set<PurchaseInvoice>();
    public DbSet<PurchaseInvoiceLine> PurchaseInvoiceLines => Set<PurchaseInvoiceLine>();
    public DbSet<PurchaseReturn> PurchaseReturns => Set<PurchaseReturn>();
    public DbSet<PurchaseReturnLine> PurchaseReturnLines => Set<PurchaseReturnLine>();
    public DbSet<SupplierPayment> SupplierPayments => Set<SupplierPayment>();
    public DbSet<PurchaseInvoiceReceipt> PurchaseInvoiceReceipts => Set<PurchaseInvoiceReceipt>();
    public DbSet<PurchaseOrderClosure> PurchaseOrderClosures => Set<PurchaseOrderClosure>();
    public DbSet<SupplierLedgerEntry> SupplierLedgerEntries => Set<SupplierLedgerEntry>();

    // Customers
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerPayment> CustomerPayments => Set<CustomerPayment>();
    public DbSet<MembershipLevel> MembershipLevels => Set<MembershipLevel>();
    public DbSet<LoyaltyTransaction> LoyaltyTransactions => Set<LoyaltyTransaction>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<PromotionTarget> PromotionTargets => Set<PromotionTarget>();
    public DbSet<Coupon> Coupons => Set<Coupon>();
    public DbSet<CollectionArticle> CollectionArticles => Set<CollectionArticle>();
    public DbSet<SalePromotion> SalePromotions => Set<SalePromotion>();
    public DbSet<GiftCard> GiftCards => Set<GiftCard>();
    public DbSet<GiftCardTransaction> GiftCardTransactions => Set<GiftCardTransaction>();

    // Accounting
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<FiscalYear> FiscalYears => Set<FiscalYear>();
    public DbSet<AccountingPeriod> AccountingPeriods => Set<AccountingPeriod>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalEntryLine> JournalEntryLines => Set<JournalEntryLine>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<ExpenseAttachment> ExpenseAttachments => Set<ExpenseAttachment>();
    public DbSet<ExpensePayment> ExpensePayments => Set<ExpensePayment>();
    public DbSet<RecurringExpense> RecurringExpenses => Set<RecurringExpense>();
    public DbSet<ExpenseBudget> ExpenseBudgets => Set<ExpenseBudget>();
    public DbSet<OwnerTransaction> OwnerTransactions => Set<OwnerTransaction>();
    public DbSet<AccountVoucher> AccountVouchers => Set<AccountVoucher>();
    public DbSet<CustomerAccountEntry> CustomerAccountEntries => Set<CustomerAccountEntry>();
    public DbSet<BankReconciliation> BankReconciliations => Set<BankReconciliation>();
    public DbSet<BankReconciliationLine> BankReconciliationLines => Set<BankReconciliationLine>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();
    public DbSet<OpeningBalance> OpeningBalances => Set<OpeningBalance>();

    // Employees
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Attendance> Attendances => Set<Attendance>();
    public DbSet<CommissionRule> CommissionRules => Set<CommissionRule>();
    public DbSet<CommissionTransaction> CommissionTransactions => Set<CommissionTransaction>();
    public DbSet<EmployeeLeave> EmployeeLeaves => Set<EmployeeLeave>();
    public DbSet<EmployeePay> EmployeePays => Set<EmployeePay>();
    public DbSet<SalesTarget> SalesTargets => Set<SalesTarget>();

    // System
    public DbSet<BackupHistory> BackupHistories => Set<BackupHistory>();
    public DbSet<License> Licenses => Set<License>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<PrintTemplate> PrintTemplates => Set<PrintTemplate>();
    public DbSet<PrintHistory> PrintHistories => Set<PrintHistory>();
    public DbSet<IntegrationQueueItem> IntegrationQueue => Set<IntegrationQueueItem>();

    public DatabaseProvider Provider => DatabaseProviders.FromProviderName(Database.ProviderName);

    /// <summary>
    /// Only for <see cref="Transfer.DatabaseTransfer"/>: rows are inserted exactly as they were read (creation times, row
    /// versions and audit details are not stamped again). Nothing can be changed or deleted in this mode.
    /// </summary>
    internal bool CopyMode { get; set; }

    /// <summary>The read-only rule of an expired licence (null: none, e.g. tools and tests that open the file directly).</summary>
    internal Application.Licensing.LicenseRestriction? LicenseRestriction { get; init; }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (CopyMode)
        {
            RefuseAllButInserts();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        RefuseWhenLicenseIsReadOnly();
        ApplyRules();
        StampAuditEntriesAsync(sync: true, CancellationToken.None).GetAwaiter().GetResult();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (CopyMode)
        {
            RefuseAllButInserts();
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        RefuseWhenLicenseIsReadOnly();
        ApplyRules();
        await StampAuditEntriesAsync(sync: false, cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private (Guid? BranchId, string? Counter)? _workstation;

    /// <summary>
    /// Gives new audit entries the branch and counter of this computer: its registered terminal (and the terminal's
    /// counter), otherwise the default branch. Looked up once per context, only when audit entries are saved.
    /// </summary>
    private async Task StampAuditEntriesAsync(bool sync, CancellationToken cancellationToken)
    {
        var added = ChangeTracker.Entries<AuditLogEntry>().Where(e => e.State == EntityState.Added && e.Entity.BranchId is null).ToList();
        if (added.Count == 0)
        {
            return;
        }

        if (_workstation is null)
        {
            var machine = Application.Common.Workstation.TerminalMatch;
            var terminals = Terminals.AsNoTracking().Where(t => t.NormalizedMachineName == machine && t.IsActive)
                .Select(t => new { t.BranchId, t.Name, Counter = Counters.Where(c => c.Id == t.CounterId).Select(c => c.Name).FirstOrDefault() });
            var terminal = sync ? terminals.FirstOrDefault() : await terminals.FirstOrDefaultAsync(cancellationToken);
            if (terminal is not null)
            {
                _workstation = (terminal.BranchId, terminal.Counter is null ? terminal.Name : $"{terminal.Counter} ({terminal.Name})");
            }
            else
            {
                var branches = Branches.AsNoTracking().Where(b => b.IsActive).OrderByDescending(b => b.IsDefault).ThenBy(b => b.CreatedAtUtc).Select(b => (Guid?)b.Id);
                _workstation = (sync ? branches.FirstOrDefault() : await branches.FirstOrDefaultAsync(cancellationToken), null);
            }
        }

        foreach (var entry in added)
        {
            entry.Entity.SetWorkstation(_workstation.Value.BranchId, _workstation.Value.Counter);
        }

        // A settings change records the settings' values before and after, from the change tracker (secrets only as "changed").
        var settingsEntries = added.Where(e => (e.Entity.Action == AuditActions.SettingsChanged || e.Entity.Action.EndsWith(".settings_changed", StringComparison.Ordinal))
                                               && e.Entity.OldValues is null && e.Entity.NewValues is null).ToList();
        if (settingsEntries.Count == 0)
        {
            return;
        }

        var changed = ChangeTracker.Entries<AppSetting>().Where(e => e.State is EntityState.Added or EntityState.Modified)
            .Where(e => e.Entity.Key is not (AppSettingKeys.LastBackupUtc or AppSettingKeys.LastBackupPath))
            .OrderBy(e => e.Entity.Key, StringComparer.Ordinal).ToList();
        if (changed.Count == 0)
        {
            return;
        }

        string? Shown(string key, string? value) =>
            string.IsNullOrEmpty(value) ? "(not set)" : AppSettingKeys.IsSecret(key) ? "(changed)" : value.Length > 200 ? value[..200] + "…" : value;
        var before = Json(changed.ToDictionary(e => e.Entity.Key,
            e => e.State == EntityState.Added ? "(not set)" : Shown(e.Entity.Key, e.OriginalValues.GetValue<string>(nameof(AppSetting.Value)))));
        var after = Json(changed.ToDictionary(e => e.Entity.Key, e => Shown(e.Entity.Key, e.Entity.Value)));
        foreach (var entry in settingsEntries)
        {
            entry.Entity.With(before, after);
        }
    }

    private static readonly System.Text.Json.JsonSerializerOptions AuditJson =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string? Json(Dictionary<string, string?> values)
    {
        var text = System.Text.Json.JsonSerializer.Serialize(values, AuditJson);
        return text.Length <= AuditLogEntry.ValuesMaxLength ? text : null;
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Master data is soft-deleted and filtered, while documents keep referring to it on purpose; reports that
        // join documents to master data use IgnoreQueryFilters().
        optionsBuilder.ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        StoreConventions.Apply(modelBuilder, Provider);
        IntegrityRules.Apply(modelBuilder);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Every DateTime is stored as UTC and read back with DateTimeKind.Utc.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
    }

    /// <summary>
    /// Enforces the record rules before anything reaches the database (the database triggers enforce them again):
    /// append-only rows and posted documents cannot change, master data is soft-deleted, audit columns are stamped
    /// and the row version is increased.
    /// </summary>
    private void ApplyRules()
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = _userContext?.CurrentUser?.UserId;

        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.State is EntityState.Modified or EntityState.Deleted)
            {
                RefuseLockedChange(entry);
            }

            if (entry.State == EntityState.Deleted && entry.Entity is ISoftDeletable deletable)
            {
                entry.State = EntityState.Modified;
                deletable.MarkDeleted(now, userId);
            }

            if (entry.Metadata.FindProperty(nameof(AuditableEntity.Version)) is { IsConcurrencyToken: true })
            {
                var version = entry.Property(nameof(AuditableEntity.Version));
                if (entry.State == EntityState.Added)
                {
                    version.CurrentValue = 1L;
                }
                else if (entry.State == EntityState.Modified)
                {
                    version.CurrentValue = (long)version.OriginalValue! + 1;
                }
            }

            if (entry.Entity is not AuditableEntity auditable)
            {
                continue;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    auditable.CreatedAtUtc = now;
                    auditable.CreatedByUserId ??= userId;
                    break;
                case EntityState.Modified:
                    auditable.UpdatedAtUtc = now;
                    auditable.UpdatedByUserId = userId;
                    entry.Property(nameof(AuditableEntity.CreatedAtUtc)).IsModified = false;
                    entry.Property(nameof(AuditableEntity.CreatedByUserId)).IsModified = false;
                    break;
            }
        }
    }

    /// <summary>After the licence ends (and its grace period), business records are kept exactly as they are.</summary>
    private void RefuseWhenLicenseIsReadOnly()
    {
        if (LicenseRestriction is not { } restriction || !restriction.IsReadOnly(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return;
        }

        if (ChangeTracker.Entries().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                                             && !Application.Licensing.LicenseRestriction.IsAllowed(e.Metadata.GetRootType().ClrType)
                                             && !e.Metadata.IsOwned()))
        {
            throw new Application.Common.AppValidationException(restriction.Message);
        }
    }

    private void RefuseAllButInserts()
    {
        if (ChangeTracker.Entries().FirstOrDefault(e => e.State is EntityState.Modified or EntityState.Deleted) is { } entry)
        {
            throw new InvalidOperationException($"Copying data only adds rows; {entry.Entity.GetType().Name} would be changed.");
        }
    }

    private static void RefuseLockedChange(EntityEntry entry)
    {
        var name = entry.Entity.GetType().Name;
        if (entry.Entity is IAppendOnly)
        {
            throw new InvalidOperationException($"{name} records are append-only and cannot be changed or deleted. Post a reversing entry instead.");
        }

        if (entry.Entity is PostableDocument && entry.Property(nameof(PostableDocument.Status)).OriginalValue is DocumentStatus status
            && status != DocumentStatus.Draft)
        {
            throw new InvalidOperationException($"This {name} is {status.ToString().ToLowerInvariant()} and cannot be changed or deleted. Make a correcting document instead.");
        }

        if (entry.Entity is CashierShift && entry.Property(nameof(CashierShift.Status)).OriginalValue is ShiftStatus.Closed)
        {
            throw new InvalidOperationException("A closed shift cannot be changed or deleted.");
        }
    }
}

using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Auditing;

/// <summary>
/// An immutable record of a security-relevant or business-relevant action: who (user, approving manager), where
/// (computer, branch, counter), when (UTC), what (action, entity, old and new values, details) and why (reason).
/// Secrets (passwords, PINs, keys, tokens) are never written into it.
/// </summary>
public sealed class AuditLogEntry : Entity, IAppendOnly
{
    public const int DetailsMaxLength = 2000;
    public const int ValuesMaxLength = 2000;
    public const int ReasonMaxLength = 500;
    public const int CounterMaxLength = 110;
    public const int ApprovedByMaxLength = 100;

    private AuditLogEntry()
    {
        Action = string.Empty;
        MachineName = string.Empty;
    }

    public AuditLogEntry(DateTime occurredAtUtc, Guid? userId, string? username, string action,
        string? entityType, string? entityId, string? details, string machineName)
    {
        OccurredAtUtc = occurredAtUtc;
        UserId = userId;
        Username = username;
        Action = action;
        EntityType = entityType;
        EntityId = entityId;
        Details = details is { Length: > DetailsMaxLength } ? details[..DetailsMaxLength] : details;
        MachineName = machineName;
    }

    public DateTime OccurredAtUtc { get; private set; }
    public Guid? UserId { get; private set; }
    public string? Username { get; private set; }
    public string Action { get; private set; }
    public string? EntityType { get; private set; }
    public string? EntityId { get; private set; }
    public string? Details { get; private set; }
    public string MachineName { get; private set; }

    /// <summary>The branch of the computer where it happened (set when the entry is saved).</summary>
    public Guid? BranchId { get; private set; }

    /// <summary>The counter and terminal of that computer, when it is registered as one.</summary>
    public string? Counter { get; private set; }

    /// <summary>The relevant values before the change, as a JSON object of plain names and values.</summary>
    public string? OldValues { get; private set; }

    /// <summary>The relevant values after the change, as a JSON object of plain names and values.</summary>
    public string? NewValues { get; private set; }

    /// <summary>The reason the person gave.</summary>
    public string? Reason { get; private set; }

    /// <summary>The manager who approved the action, when it needed an approval.</summary>
    public Guid? ApprovedByUserId { get; private set; }

    public string? ApprovedBy { get; private set; }

    /// <summary>Adds the old and new values, the reason and the approving manager (before the entry is saved).</summary>
    public AuditLogEntry With(string? oldValues = null, string? newValues = null, string? reason = null, Guid? approvedByUserId = null, string? approvedBy = null)
    {
        OldValues = Cut(oldValues, ValuesMaxLength) ?? OldValues;
        NewValues = Cut(newValues, ValuesMaxLength) ?? NewValues;
        Reason = Cut(string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), ReasonMaxLength) ?? Reason;
        ApprovedByUserId = approvedByUserId ?? ApprovedByUserId;
        ApprovedBy = Cut(approvedBy, ApprovedByMaxLength) ?? ApprovedBy;
        return this;
    }

    /// <summary>Records where it happened; done once, when the entry is saved.</summary>
    public void SetWorkstation(Guid? branchId, string? counter)
    {
        BranchId ??= branchId;
        Counter ??= Cut(counter, CounterMaxLength);
    }

    private static string? Cut(string? value, int max) => value is { Length: > 0 } && value.Length > max ? value[..max] : value;
}

/// <summary>Audit action codes.</summary>
public static class AuditActions
{
    public const string SetupCompleted = "setup.completed";
    public const string LoginSucceeded = "auth.login_succeeded";
    public const string LoginFailed = "auth.login_failed";
    public const string LoginLockedOut = "auth.locked_out";
    public const string Logout = "auth.logout";
    public const string PasswordChanged = "auth.password_changed";
    public const string UserCreated = "users.created";
    public const string UserActivated = "users.activated";
    public const string UserDeactivated = "users.deactivated";
    public const string UserPasswordReset = "users.password_reset";
    public const string UserRoleChanged = "users.role_changed";
    public const string BusinessProfileUpdated = "settings.business_profile_updated";
    public const string BackupCreated = "backup.created";
    public const string PermissionDenied = "security.permission_denied";
    public const string PinSet = "auth.pin_set";
    public const string PinRemoved = "auth.pin_removed";
    public const string RecoveryKeyCreated = "auth.recovery_key_created";
    public const string AccountRecovered = "auth.account_recovered";
    public const string AccountRecoveryFailed = "auth.account_recovery_failed";
    public const string SettingsChanged = "settings.changed";
    public const string BusinessLogoChanged = "settings.business_logo_changed";
    public const string OpeningBalanceRecorded = "finance.opening_balance_recorded";
    public const string AutomaticBackupCreated = "backup.automatic_created";
    public const string AutomaticBackupFailed = "backup.automatic_failed";
    public const string BackupFailed = "backup.failed";
    public const string DatabaseRestored = "backup.restored";
    public const string BackupTaskChanged = "backup.task_changed";
    public const string ComputerRegistered = "network.computer_registered";
    public const string ComputerChanged = "network.computer_changed";
    public const string CounterChanged = "network.counter_changed";
    public const string DataMigrated = "network.data_migrated";
    public const string LicenseActivated = "license.activated";
    public const string LicenseRejected = "license.rejected";
    public const string SupportPackagePrepared = "support.package_prepared";
    public const string UpdateCheckChanged = "updates.automatic_check_changed";
    public const string UpdateRejected = "updates.rejected";
    public const string UpdateDownloaded = "updates.downloaded";
    public const string UpdateStarted = "updates.started";
    public const string UpdateInstalled = "updates.installed";
    public const string UpdateNotInstalled = "updates.not_installed";
    public const string UserUpdated = "users.updated";
    public const string UserBranchesChanged = "users.branches_changed";
    public const string UserPasswordChangeRequired = "users.password_change_required";
    public const string UserPinRemoved = "users.pin_removed";
    public const string UserUnlocked = "users.unlocked";
    public const string UserEmployeeLinked = "users.employee_linked";
    public const string EmployeeCreated = "employees.created";
    public const string EmployeeChanged = "employees.changed";
    public const string EmployeeLeft = "employees.left";
    public const string EmployeeReturned = "employees.returned";
    public const string EmployeeSalaryChanged = "employees.salary_changed";
    public const string AttendanceRecorded = "employees.attendance";
    public const string LeaveRecorded = "employees.leave";
    public const string LeaveCancelled = "employees.leave_cancelled";
    public const string SalesTargetChanged = "employees.target";
    public const string CommissionRuleSaved = "employees.commission_rule";
    public const string CommissionCorrected = "employees.commission_corrected";
    public const string SalaryRecorded = "employees.salary_recorded";
    public const string CommissionApproved = "employees.commission_approved";
    public const string EmployeePayReversed = "employees.pay_reversed";
    public const string SessionTerminated = "users.session_terminated";
    public const string SessionExpired = "auth.session_expired";
    public const string ScreenLocked = "auth.screen_locked";
    public const string ScreenUnlocked = "auth.screen_unlocked";
    public const string ScreenUnlockFailed = "auth.screen_unlock_failed";
    public const string SignInRateLimited = "auth.rate_limited";
    public const string RoleCreated = "roles.created";
    public const string RoleUpdated = "roles.updated";
    public const string RolePermissionsChanged = "roles.permissions_changed";
    public const string RoleDeleted = "roles.deleted";
    public const string ManagerApprovalGranted = "approvals.granted";
    public const string ManagerApprovalRefused = "approvals.refused";
    public const string ProductCreated = "products.created";
    public const string ProductUpdated = "products.updated";
    public const string ProductStatusChanged = "products.status_changed";
    public const string ProductDuplicated = "products.duplicated";
    public const string ProductVariantsAdded = "products.variants_added";
    public const string ProductVariantUpdated = "products.variant_updated";
    public const string ProductPricesChanged = "products.prices_changed";
    public const string ProductCostsChanged = "products.costs_changed";
    public const string ProductBarcodeAdded = "products.barcode_added";
    public const string ProductBarcodeRemoved = "products.barcode_removed";
    public const string ProductPhotoAdded = "products.photo_added";
    public const string ProductPhotoRemoved = "products.photo_removed";
    public const string ProductsImported = "products.imported";
    public const string ProductsExported = "products.exported";
    public const string CategoryCreated = "categories.created";
    public const string CategoryUpdated = "categories.updated";
    public const string BrandCreated = "brands.created";
    public const string BrandUpdated = "brands.updated";
    public const string OpeningStockPosted = "inventory.opening_stock_posted";
    public const string OpeningStockAccountsPosted = "inventory.opening_stock_accounts_posted";
    public const string StockAdjustmentPosted = "inventory.adjustment_posted";
    public const string StockAdjustmentRequested = "inventory.adjustment_requested";
    public const string StockAdjustmentRejected = "inventory.adjustment_rejected";
    public const string StockTransferCreated = "inventory.transfer_created";
    public const string StockTransferApproved = "inventory.transfer_approved";
    public const string StockTransferDispatched = "inventory.transfer_dispatched";
    public const string StockTransferReceived = "inventory.transfer_received";
    public const string StockTransferCompleted = "inventory.transfer_completed";
    public const string StockTransferCancelled = "inventory.transfer_cancelled";
    public const string StockCountStarted = "inventory.count_started";
    public const string StockCountSubmitted = "inventory.count_submitted";
    public const string StockCountReopened = "inventory.count_reopened";
    public const string StockCountPosted = "inventory.count_posted";
    public const string StockCountCancelled = "inventory.count_cancelled";
    public const string SupplierCreated = "purchasing.supplier_created";
    public const string SupplierUpdated = "purchasing.supplier_updated";
    public const string SupplierOpeningBalancePosted = "purchasing.supplier_opening_balance";
    public const string PurchasePosted = "purchasing.purchase_posted";
    public const string PurchaseOrderCreated = "purchasing.order_created";
    public const string PurchaseOrderApproved = "purchasing.order_approved";
    public const string PurchaseOrderCancelled = "purchasing.order_cancelled";
    public const string PurchaseOrderClosed = "purchasing.order_closed";
    public const string GoodsReceived = "purchasing.goods_received";
    public const string SupplierBillPosted = "purchasing.bill_posted";
    public const string PurchaseReturnPosted = "purchasing.return_posted";
    public const string SupplierPaymentPosted = "purchasing.payment_posted";
    public const string SaleCompleted = "sales.sale_completed";
    public const string SaleHeld = "sales.sale_held";
    public const string HeldSaleResumed = "sales.held_sale_resumed";
    public const string HeldSaleDiscarded = "sales.held_sale_discarded";
    public const string SaleDraftCancelled = "sales.draft_cancelled";
    public const string ReceiptPrinted = "sales.receipt_printed";
    public const string LabelsPrinted = "labels.printed";
    public const string LabelSettingsChanged = "labels.settings_changed";
    public const string TaxGroupChanged = "tax.group_changed";
    public const string TaxRateChanged = "tax.rate_changed";
    public const string TaxSettingsChanged = "tax.settings_changed";
    public const string FbrSettingsChanged = "fbr.settings_changed";
    public const string FbrDocumentSentAgain = "fbr.sent_again";
    public const string CustomerCreated = "sales.customer_created";
    public const string CustomerUpdated = "customers.updated";
    public const string LoyaltyRulesChanged = "customers.loyalty_rules";
    public const string MembershipLevelSaved = "customers.level_saved";
    public const string PointsAdjusted = "customers.points_adjusted";
    public const string PointsExpired = "customers.points_expired";
    public const string MessagePrepared = "customers.message_prepared";
    public const string EmailSent = "customers.email_sent";
    public const string EmailFailed = "customers.email_failed";
    public const string PromotionCreated = "promotions.created";
    public const string PromotionChanged = "promotions.changed";
    public const string PromotionSwitched = "promotions.switched";
    public const string CouponAdded = "promotions.coupon_added";
    public const string CouponSwitched = "promotions.coupon_switched";
    public const string CollectionChanged = "promotions.collection_changed";
    public const string SaleReturned = "sales.return_posted";
    public const string ExchangeCompleted = "sales.exchange_completed";
    public const string ReturnReceiptPrinted = "sales.return_receipt_printed";
    public const string ShiftOpened = "cash.shift_opened";
    public const string ShiftClosed = "cash.shift_closed";
    public const string ShiftHandedOver = "cash.shift_handed_over";
    public const string CashMovementRecorded = "cash.movement_recorded";
    public const string CashMovementReversed = "cash.movement_reversed";
    public const string ShiftReportPrinted = "cash.shift_report_printed";
    public const string ExpensePosted = "expense.posted";
    public const string ExpenseRequested = "expense.sent_for_approval";
    public const string ExpenseApproved = "expense.approved";
    public const string ExpenseRejected = "expense.rejected";
    public const string ExpensePaid = "expense.paid";
    public const string ExpenseReversed = "expense.reversed";
    public const string ExpenseReceiptAttached = "expense.receipt_attached";
    public const string ExpenseCategoryCreated = "expense.category_created";
    public const string ExpenseCategoryUpdated = "expense.category_updated";
    public const string ExpenseBudgetChanged = "expense.budget_changed";
    public const string RecurringExpenseSaved = "expense.recurring_saved";
    public const string RecurringExpenseSkipped = "expense.recurring_skipped";
    public const string OwnerMoneyRecorded = "accounts.owner_money_recorded";
    public const string OwnerMoneyReversed = "accounts.owner_money_reversed";
    public const string VoucherPosted = "accounts.voucher_posted";
    public const string VoucherReversed = "accounts.voucher_reversed";
    public const string AccountCreated = "accounts.account_created";
    public const string AccountUpdated = "accounts.account_updated";
    public const string CustomerPaymentReceived = "accounts.customer_payment";
    public const string CustomerPaymentReversed = "accounts.customer_payment_reversed";
    public const string CustomerOpeningBalancePosted = "accounts.customer_opening";
    public const string CustomerBalanceWrittenOff = "accounts.customer_written_off";
    public const string SupplierPaymentReversed = "purchasing.payment_reversed";
    public const string GiftCardSold = "accounts.gift_card_sold";
    public const string GiftCardEnded = "accounts.gift_card_ended";
    public const string BankAccountAdded = "accounts.bank_account_added";
    public const string PaymentMethodAccountChanged = "accounts.payment_method_account";
    public const string BankReconciled = "accounts.bank_reconciled";
    public const string BankReconciliationUndone = "accounts.bank_reconciliation_undone";
    public const string PeriodClosed = "accounts.period_closed";
    public const string PeriodReopened = "accounts.period_reopened";
    public const string FiscalYearClosed = "accounts.year_closed";
    public const string OpeningMoneyPosted = "accounts.opening_money_posted";
    public const string WarehouseCreated = "inventory.location_created";
    public const string WarehouseUpdated = "inventory.location_updated";
    public const string ReportExported = "reports.exported";
    public const string ReportPrinted = "reports.printed";

    /// <summary>Plain-language names of the actions, for display and filtering.</summary>
    public static IReadOnlyDictionary<string, string> Descriptions { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [SetupCompleted] = "First-time setup completed",
        [LoginSucceeded] = "Signed in",
        [LoginFailed] = "Sign-in failed",
        [LoginLockedOut] = "Account locked after failed sign-ins",
        [Logout] = "Signed out",
        [PasswordChanged] = "Changed own password",
        [UserCreated] = "User created",
        [UserActivated] = "User activated",
        [UserDeactivated] = "User deactivated",
        [UserPasswordReset] = "User password reset",
        [UserRoleChanged] = "User role changed",
        [BusinessProfileUpdated] = "Business details changed",
        [BackupCreated] = "Backup created",
        [PermissionDenied] = "Action refused (no permission)",
        [PinSet] = "Sign-in PIN set",
        [PinRemoved] = "Sign-in PIN removed",
        [RecoveryKeyCreated] = "Owner recovery key created",
        [AccountRecovered] = "Password reset with the owner recovery key",
        [AccountRecoveryFailed] = "Owner recovery failed",
        [SettingsChanged] = "Settings changed",
        [BusinessLogoChanged] = "Business logo changed",
        [OpeningBalanceRecorded] = "Opening balance recorded",
        [AutomaticBackupCreated] = "Automatic backup created",
        [AutomaticBackupFailed] = "Automatic backup failed",
        [BackupFailed] = "Backup failed",
        [DatabaseRestored] = "Data restored from a backup",
        [BackupTaskChanged] = "Backup while closed switched on or off",
        [ComputerRegistered] = "Computer registered as a counter",
        [ComputerChanged] = "Computer moved or switched on or off",
        [CounterChanged] = "Counter added or changed",
        [DataMigrated] = "Data moved to the network server",
        [LicenseActivated] = "Licence installed",
        [LicenseRejected] = "Licence file refused",
        [SupportPackagePrepared] = "Support diagnostics prepared",
        [UpdateCheckChanged] = "Automatic update check switched",
        [UpdateRejected] = "Program update refused",
        [UpdateDownloaded] = "Program update downloaded",
        [UpdateStarted] = "Program update started",
        [UpdateInstalled] = "Program updated",
        [UpdateNotInstalled] = "Program update not installed",
        [UserUpdated] = "User details changed",
        [UserBranchesChanged] = "User branches changed",
        [UserPasswordChangeRequired] = "User must change password",
        [UserPinRemoved] = "User's sign-in PIN removed",
        [UserUnlocked] = "User account unlocked",
        [UserEmployeeLinked] = "User linked to employee record",
        [EmployeeCreated] = "Employee record created",
        [EmployeeChanged] = "Employee details changed",
        [EmployeeLeft] = "Employee left",
        [EmployeeReturned] = "Employee works here again",
        [EmployeeSalaryChanged] = "Employee salary changed",
        [AttendanceRecorded] = "Attendance recorded",
        [LeaveRecorded] = "Leave recorded",
        [LeaveCancelled] = "Leave cancelled",
        [SalesTargetChanged] = "Sales target changed",
        [CommissionRuleSaved] = "Commission rule saved",
        [CommissionCorrected] = "Commission corrected",
        [SalaryRecorded] = "Salary recorded",
        [CommissionApproved] = "Commission approved",
        [EmployeePayReversed] = "Salary or commission taken back",
        [SessionTerminated] = "Session ended by administrator",
        [SessionExpired] = "Session expired",
        [ScreenLocked] = "Screen locked",
        [ScreenUnlocked] = "Screen unlocked",
        [ScreenUnlockFailed] = "Screen unlock failed",
        [SignInRateLimited] = "Sign-in paused (too many attempts on this computer)",
        [RoleCreated] = "Role created",
        [RoleUpdated] = "Role renamed or described",
        [RolePermissionsChanged] = "Role permissions changed",
        [RoleDeleted] = "Role deleted",
        [ManagerApprovalGranted] = "Manager approval given",
        [ManagerApprovalRefused] = "Manager approval refused",
        [ProductCreated] = "Article added",
        [ProductUpdated] = "Article changed",
        [ProductStatusChanged] = "Article activated or deactivated",
        [ProductDuplicated] = "Article copied",
        [ProductVariantsAdded] = "Sizes or colours added",
        [ProductVariantUpdated] = "Size or colour changed",
        [ProductPricesChanged] = "Retail prices changed",
        [ProductCostsChanged] = "Purchase costs changed",
        [ProductBarcodeAdded] = "Barcode added",
        [ProductBarcodeRemoved] = "Barcode removed",
        [ProductPhotoAdded] = "Product photo added",
        [ProductPhotoRemoved] = "Product photo removed",
        [ProductsImported] = "Articles imported from Excel",
        [ProductsExported] = "Articles exported to Excel",
        [CategoryCreated] = "Category added",
        [CategoryUpdated] = "Category changed",
        [BrandCreated] = "Brand added",
        [BrandUpdated] = "Brand changed",
        [OpeningStockPosted] = "Opening stock entered",
        [OpeningStockAccountsPosted] = "Accounts entry added for earlier opening stock",
        [StockAdjustmentPosted] = "Stock adjustment posted",
        [StockAdjustmentRequested] = "Stock adjustment sent for approval",
        [StockAdjustmentRejected] = "Stock adjustment rejected",
        [StockTransferCreated] = "Stock transfer prepared",
        [StockTransferApproved] = "Stock transfer approved",
        [StockTransferDispatched] = "Stock transfer dispatched",
        [StockTransferReceived] = "Stock transfer received",
        [StockTransferCompleted] = "Stock transfer completed",
        [StockTransferCancelled] = "Stock transfer cancelled",
        [StockCountStarted] = "Stock count started",
        [StockCountSubmitted] = "Stock count sent for approval",
        [StockCountReopened] = "Stock count sent back for recounting",
        [StockCountPosted] = "Stock count posted",
        [StockCountCancelled] = "Stock count cancelled",
        [SupplierCreated] = "Supplier added",
        [SupplierUpdated] = "Supplier changed",
        [SupplierOpeningBalancePosted] = "Supplier opening balance entered",
        [PurchasePosted] = "Purchase entered",
        [PurchaseOrderCreated] = "Purchase order prepared",
        [PurchaseOrderApproved] = "Purchase order approved",
        [PurchaseOrderCancelled] = "Purchase order cancelled",
        [PurchaseOrderClosed] = "Purchase order closed",
        [GoodsReceived] = "Goods received from supplier",
        [SupplierBillPosted] = "Supplier bill entered",
        [PurchaseReturnPosted] = "Goods returned to supplier",
        [SupplierPaymentPosted] = "Supplier payment recorded",
        [SaleCompleted] = "Sale completed",
        [SaleHeld] = "Bill put on hold",
        [HeldSaleResumed] = "Held bill resumed",
        [HeldSaleDiscarded] = "Held bill thrown away",
        [SaleDraftCancelled] = "Unpaid bill cancelled",
        [ReceiptPrinted] = "Receipt printed again",
        [LabelsPrinted] = "Labels printed",
        [LabelSettingsChanged] = "Label setup changed",
        [TaxGroupChanged] = "Tax group changed",
        [TaxRateChanged] = "Tax rate changed",
        [TaxSettingsChanged] = "Tax rules changed",
        [FbrSettingsChanged] = "FBR settings changed",
        [FbrDocumentSentAgain] = "FBR document sent again",
        [CustomerCreated] = "Customer added",
        [CustomerUpdated] = "Customer changed",
        [LoyaltyRulesChanged] = "Loyalty rules changed",
        [PromotionCreated] = "Offer added",
        [PromotionChanged] = "Offer changed",
        [PromotionSwitched] = "Offer switched on or off",
        [CouponAdded] = "Coupon codes added",
        [CouponSwitched] = "Coupon switched on or off",
        [CollectionChanged] = "Collection changed",
        [MembershipLevelSaved] = "Membership level saved",
        [PointsAdjusted] = "Loyalty points corrected",
        [PointsExpired] = "Loyalty points expired",
        [MessagePrepared] = "WhatsApp message prepared",
        [EmailSent] = "E-mail handed to the mail server",
        [EmailFailed] = "E-mail not sent",
        [SaleReturned] = "Items returned",
        [ExchangeCompleted] = "Items exchanged",
        [ReturnReceiptPrinted] = "Return receipt printed again",
        [ShiftOpened] = "Shift opened",
        [ShiftClosed] = "Shift closed",
        [ShiftHandedOver] = "Shift handed over",
        [CashMovementRecorded] = "Cash put in or taken out",
        [CashMovementReversed] = "Cash entry corrected",
        [ShiftReportPrinted] = "Shift report printed",
        [ExpensePosted] = "Expense recorded",
        [ExpenseRequested] = "Expense sent for approval",
        [ExpenseApproved] = "Expense approved",
        [ExpenseRejected] = "Expense not approved",
        [ExpensePaid] = "Expense bill paid",
        [ExpenseReversed] = "Expense reversed",
        [ExpenseReceiptAttached] = "Receipt attached to expense",
        [ExpenseCategoryCreated] = "Expense category added",
        [ExpenseCategoryUpdated] = "Expense category changed",
        [ExpenseBudgetChanged] = "Expense budget changed",
        [RecurringExpenseSaved] = "Regular expense saved",
        [RecurringExpenseSkipped] = "Regular expense skipped",
        [OwnerMoneyRecorded] = "Owner's money recorded",
        [OwnerMoneyReversed] = "Owner's money entry corrected",
        [VoucherPosted] = "Voucher posted",
        [VoucherReversed] = "Voucher reversed",
        [AccountCreated] = "Account added",
        [AccountUpdated] = "Account changed",
        [CustomerPaymentReceived] = "Customer payment received",
        [CustomerPaymentReversed] = "Customer payment taken back",
        [CustomerOpeningBalancePosted] = "Customer opening balance entered",
        [CustomerBalanceWrittenOff] = "Customer balance written off",
        [SupplierPaymentReversed] = "Supplier payment taken back",
        [GiftCardSold] = "Gift card sold",
        [GiftCardEnded] = "Gift card ended",
        [BankAccountAdded] = "Bank account added",
        [PaymentMethodAccountChanged] = "Account of a way of paying changed",
        [BankReconciled] = "Bank statement matched",
        [BankReconciliationUndone] = "Bank statement match undone",
        [PeriodClosed] = "Month closed",
        [PeriodReopened] = "Month opened again",
        [FiscalYearClosed] = "Financial year closed",
        [OpeningMoneyPosted] = "Opening cash and bank balance posted",
        [WarehouseCreated] = "Stock location added",
        [WarehouseUpdated] = "Stock location changed",
        [ReportExported] = "Report saved to a file",
        [ReportPrinted] = "Report printed",
    };

    /// <summary>The plain-language name of <paramref name="action"/>, or the code itself when unknown.</summary>
    public static string Describe(string action) => Descriptions.GetValueOrDefault(action, action);
}

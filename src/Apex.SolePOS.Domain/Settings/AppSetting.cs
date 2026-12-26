namespace Apex.SolePOS.Domain.Settings;

/// <summary>A simple key/value application setting stored in the database.</summary>
public sealed class AppSetting
{
    private AppSetting()
    {
        Key = string.Empty;
        Value = string.Empty;
    }

    public AppSetting(string key, string value, DateTime nowUtc)
    {
        Key = key;
        Value = value;
        UpdatedAtUtc = nowUtc;
    }

    public string Key { get; private set; }
    public string Value { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public void SetValue(string value, DateTime nowUtc)
    {
        Value = value;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>Well-known setting keys.</summary>
public static class AppSettingKeys
{
    /// <summary>Settings that hold a protected password or key: their values never appear in the audit log.</summary>
    public static bool IsSecret(string key) =>
        key.EndsWith(".secret", StringComparison.Ordinal) || key.EndsWith(".password", StringComparison.Ordinal);

    public const string LastBackupUtc = "backup.last_utc";
    public const string LastBackupPath = "backup.last_path";

    /// <summary>Permission codes whose default grants to the built-in roles have been applied (comma-separated).</summary>
    public const string DefaultPermissionsApplied = "security.default_permissions_applied";

    /// <summary>"true" when users may sign in with a PIN instead of their password.</summary>
    public const string PinSignInEnabled = "security.pin_signin_enabled";

    /// <summary>Minutes without keyboard or mouse use after which the screen locks.</summary>
    public const string AutoLockMinutes = "security.auto_lock_minutes";

    /// <summary>Hours after which a session ends and the user must sign in again.</summary>
    public const string SessionHours = "security.session_hours";

    public const string InstallationMode = "installation.mode";

    /// <summary>
    /// The random ID of this installation that licences are issued for (not a hardware fingerprint). It is in the
    /// database, so a backup restored on a replacement computer keeps it and the licence stays valid.
    /// </summary>
    public const string InstallationId = "license.installation_id";

    /// <summary>"true" once the default product categories were added (so removed ones are not added again).</summary>
    public const string DefaultCategoriesApplied = "catalog.default_categories_applied";

    /// <summary>The largest discount, in percent of the bill, a cashier with "Apply discount" may give without a manager.</summary>
    public const string MaxDiscountPercent = "sales.max_discount_percent";

    /// <summary>When the receipt is printed after a sale (<c>ReceiptPrinting</c>).</summary>
    public const string ReceiptPrinting = "sales.receipt_printing";

    /// <summary>How receipts look (<c>ReceiptSettings</c>): paper, letter size, margins, copies, code.</summary>
    public const string ReceiptPaper = "receipt.paper";
    public const string ReceiptFontSize = "receipt.font_size";
    public const string ReceiptRollMargin = "receipt.roll_margin_mm";
    public const string ReceiptSheetMargin = "receipt.sheet_margin_mm";
    public const string ReceiptCopies = "receipt.copies";
    public const string ReceiptCode = "receipt.code";

    /// <summary>How shoe box labels look (<c>LabelSettings</c>): size, roll or A4 sheet, margins, printer dots, code.</summary>
    public const string LabelWidth = "label.width_mm";
    public const string LabelHeight = "label.height_mm";
    public const string LabelStock = "label.stock";
    public const string LabelMargin = "label.margin_mm";
    public const string LabelGap = "label.gap_mm";
    public const string LabelSheetMargin = "label.sheet_margin_mm";
    public const string LabelDpi = "label.dpi";
    public const string LabelCode = "label.code";
    public const string LabelSkuAsBarcode = "label.sku_as_barcode";
    public const string LabelShowLogo = "label.show_logo";
    public const string LabelShowName = "label.show_name";
    public const string LabelSheetPrinter = "label.sheet_printer";

    /// <summary>The ordinary (A4/A5) printer for invoices and vouchers; empty = ask each time.</summary>
    public const string DocumentPrinter = "hardware.document_printer";

    /// <summary>Days after the sale within which items may be returned for a refund; empty when the shop has not set a period.</summary>
    public const string ReturnDays = "returns.return_days";

    /// <summary>Days after the sale within which items may be exchanged; empty when the shop has not set a period.</summary>
    public const string ExchangeDays = "returns.exchange_days";

    /// <summary>Refunds above this amount need "Approve refund" or a manager (0 = every refund).</summary>
    public const string RefundApprovalLimit = "returns.refund_approval_limit";

    /// <summary>Whether a refund may be paid in money (otherwise only exchanges and customer credit).</summary>
    public const string MoneyRefunds = "returns.money_refunds";

    /// <summary>The stock location for damaged and faulty returns; empty = the damaged stock of the counter's location.</summary>
    public const string DamagedReturnsLocation = "returns.damaged_location";

    /// <summary>"false" when the till may sell without an open shift (cash is then not counted per shift); open shifts are required by default.</summary>
    public const string ShiftRequired = "cash.shift_required";

    /// <summary>The note and coin values offered when cash is counted, e.g. "5000,1000,500,100,50,20,10".</summary>
    public const string CashDenominations = "cash.denominations";

    /// <summary>A closing count differing from the expected cash by more than this needs a manager (0 = any difference).</summary>
    public const string CashDifferenceLimit = "cash.difference_limit";

    /// <summary>Expenses paid from the drawer above this amount need a manager (0 = every expense).</summary>
    public const string CashExpenseLimit = "cash.expense_limit";

    /// <summary>Expenses above this amount wait for, or need, someone who may approve expenses (0 = every expense).</summary>
    public const string ExpenseApprovalLimit = "expenses.approval_limit";

    /// <summary>"true" once the default expense categories were added (so removed ones are not added again).</summary>
    public const string DefaultExpenseCategoriesApplied = "expenses.default_categories_applied";
    public const string DefaultCollectionsApplied = "catalog.default_collections_applied";

    /// <summary>"true" while members earn points and may pay with them.</summary>
    public const string LoyaltyPointsEnabled = "loyalty.points_enabled";

    /// <summary>The amount a member spends for one point.</summary>
    public const string LoyaltyRupeesPerPoint = "loyalty.rupees_per_point";

    /// <summary>What one point is worth when it is used.</summary>
    public const string LoyaltyPointValue = "loyalty.point_value";

    /// <summary>The fewest points that can be used at once.</summary>
    public const string LoyaltyMinimumRedeem = "loyalty.minimum_redeem";

    /// <summary>Months after which unused points expire; empty = never.</summary>
    public const string LoyaltyExpiryMonths = "loyalty.expiry_months";

    /// <summary>Discount of VIP customers on every retail bill, in percent.</summary>
    public const string LoyaltyVipDiscount = "loyalty.vip_discount_percent";

    public const string EmailServer = "email.server";
    public const string EmailPort = "email.port";
    public const string EmailUser = "email.user";
    public const string EmailFrom = "email.from";

    /// <summary>The mail password, encrypted for this computer (never readable text).</summary>
    public const string EmailSecret = "email.secret";

    /// <summary>Tax rules (<c>TaxSettings</c>): rounding and discounts. Rates belong to the tax groups.</summary>
    public const string TaxRounding = "tax.rounding";
    public const string TaxDiscounts = "tax.discounts";

    /// <summary>Regional settings: language (English, or Urdu with right-to-left layout).</summary>
    public const string Language = "regional.language";

    /// <summary>
    /// The optional FBR reporting module (<c>FbrSettings</c>). Off by default; it can only go live when every condition of
    /// the checklist is met. The credentials are encrypted for this computer.
    /// </summary>
    public const string FbrMode = "fbr.mode";
    public const string FbrRequiredByLaw = "fbr.required_by_law";
    public const string FbrRegistrationConfirmed = "fbr.registration_confirmed";
    public const string FbrRequirementsVerified = "fbr.requirements_verified";
    public const string FbrApiDocument = "fbr.api_document";
    public const string FbrPosId = "fbr.pos_id";
    public const string FbrEndpoint = "fbr.endpoint";
    public const string FbrSecret = "fbr.secret";
    public const string FbrLastTest = "fbr.last_test";

    public const string ReceiptPrinter = "hardware.receipt_printer";
    public const string LabelPrinter = "hardware.label_printer";
    public const string BarcodeScanner = "hardware.barcode_scanner";
    public const string CashDrawer = "hardware.cash_drawer";

    /// <summary>Which ESC/POS command opens the drawer (<c>CashDrawerCommand</c>).</summary>
    public const string DrawerCommand = "hardware.drawer_command";

    /// <summary>The customer display on a second screen: on or off, and which screen (Windows display name).</summary>
    public const string CustomerDisplay = "hardware.customer_display";
    public const string CustomerDisplayScreen = "hardware.customer_display_screen";

    public const string BackupFolder = "backup.folder";
    public const string BackupSchedule = "backup.schedule";
    public const string BackupTime = "backup.time";
    public const string BackupRetention = "backup.retention_count";
    public const string LastAutomaticBackupUtc = "backup.last_automatic_utc";

    /// <summary>Day of a weekly backup (DayOfWeek name) and of a monthly backup (1–28).</summary>
    public const string BackupWeekday = "backup.weekday";
    public const string BackupMonthDay = "backup.month_day";

    /// <summary>"true" to make a backup each time the application is closed.</summary>
    public const string BackupOnClose = "backup.on_close";

    /// <summary>Extra copies of each backup (JSON list of folder and kind).</summary>
    public const string BackupCopies = "backup.copies";

    /// <summary>"true" to encrypt backups; the password itself is DPAPI-encrypted in <see cref="BackupPassword"/>.</summary>
    public const string BackupEncrypt = "backup.encrypt";
    public const string BackupPassword = "backup.password";

    /// <summary>"true" when the Windows scheduled task for backups while the application is closed was set up here.</summary>
    public const string BackupWindowsTask = "backup.windows_task";

    /// <summary>"true" to look for and download program updates by itself; not set = as the brand pack says.</summary>
    public const string UpdateAutomaticCheck = "updates.automatic_check";
    public const string UpdateLastCheckUtc = "updates.last_check_utc";
}

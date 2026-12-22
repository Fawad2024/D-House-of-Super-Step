using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Hardware;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Services;

/// <summary>
/// Devices connected to this PC. Every device is optional and off until the user switches it on: a printer is used
/// only when one is chosen (no printer = switched off), the scanner, drawer and customer display only when ticked.
/// Nothing here is needed to sell: a missing or failing device never stops a sale.
/// </summary>
public sealed record HardwareSettings(string? ReceiptPrinter, string? LabelPrinter, bool BarcodeScanner, bool CashDrawer)
{
    public const int PrinterNameMaxLength = 200;
    public const int ScreenNameMaxLength = 64;
    public static HardwareSettings None { get; } = new(null, null, false, false);

    /// <summary>The ESC/POS command that opens the drawer (printers differ).</summary>
    public CashDrawerCommand DrawerCommand { get; init; } = CashDrawerCommand.Pin2;

    /// <summary>Show the bill to the customer on a second screen.</summary>
    public bool CustomerDisplay { get; init; }

    /// <summary>The screen for the customer display (Windows display name such as <c>\\.\DISPLAY2</c>); null = the first screen that is not the main one.</summary>
    public string? CustomerDisplayScreen { get; init; }

    /// <summary>Null when the settings are consistent, otherwise a message for the user.</summary>
    public string? Check()
    {
        if (ReceiptPrinter?.Length > PrinterNameMaxLength || LabelPrinter?.Length > PrinterNameMaxLength)
        {
            return "The printer name is too long.";
        }

        if (!Enum.IsDefined(DrawerCommand))
        {
            return "Choose how the cash drawer is opened.";
        }

        if (CustomerDisplayScreen?.Length > ScreenNameMaxLength)
        {
            return "The screen name is too long.";
        }

        return CashDrawer && string.IsNullOrWhiteSpace(ReceiptPrinter)
            ? "A cash drawer opens through the receipt printer. Choose the receipt printer first."
            : null;
    }
}

/// <summary>Where and when automatic backups are made, and how many are kept.</summary>
/// <summary>When the receipt is printed after a sale.</summary>
public enum ReceiptPrinting
{
    /// <summary>The till asks after each sale (the default).</summary>
    Ask = 0,

    /// <summary>Printed straight away on the receipt printer.</summary>
    Always = 1,

    /// <summary>Not printed; the cashier can still print it from the sale.</summary>
    Never = 2,
}

/// <summary>Rules of the till.</summary>
/// <param name="MaxDiscountPercent">
/// The largest discount, in percent of the bill, that a cashier with "Apply discount" may give alone. Above it, or
/// for a cashier without that permission, a manager approves on the spot.
/// </param>
public sealed record SalesSettings(decimal MaxDiscountPercent, ReceiptPrinting ReceiptPrinting)
{
    public const decimal DefaultMaxDiscountPercent = 10m;

    public static SalesSettings Default { get; } = new(DefaultMaxDiscountPercent, ReceiptPrinting.Ask);

    public string? Check() =>
        MaxDiscountPercent is < 0 or > 100 || decimal.Round(MaxDiscountPercent, 2) != MaxDiscountPercent
            ? "Type the largest discount as a percentage from 0 to 100."
            : !Enum.IsDefined(ReceiptPrinting) ? "Choose when receipts are printed." : null;
}

/// <summary>
/// The shop's return policy. Nothing about the period is assumed: until the owner sets the number of days, returns and
/// exchanges are not limited by age (the Settings page says so).
/// </summary>
/// <param name="ReturnDays">Days after the sale within which a refund is given; null = not set.</param>
/// <param name="ExchangeDays">Days after the sale within which items are exchanged; null = not set.</param>
/// <param name="RefundApprovalLimit">Refunds above this need "Approve refund" or a manager; 0 = every refund.</param>
/// <param name="MoneyRefunds">False when refunds are given only as an exchange or customer credit.</param>
/// <param name="DamagedReturnsLocationId">Where damaged and faulty returns go; null = the damaged stock of the counter's location.</param>
public sealed record ReturnPolicy(int? ReturnDays, int? ExchangeDays, decimal RefundApprovalLimit, bool MoneyRefunds, Guid? DamagedReturnsLocationId)
{
    public const int MaxDays = 3650;
    public const decimal MaxApprovalLimit = 10_000_000m;

    public static ReturnPolicy Default { get; } = new(null, null, 0m, true, null);

    public string? Check() =>
        ReturnDays is < 0 or > MaxDays || ExchangeDays is < 0 or > MaxDays
            ? $"Type the number of days from 0 to {MaxDays}, or leave it empty."
            : RefundApprovalLimit is < 0 or > MaxApprovalLimit || decimal.Round(RefundApprovalLimit, 2) != RefundApprovalLimit
                ? "Type the refund limit as an amount in rupees (0 = every refund needs approval)."
                : null;
}

/// <summary>
/// How cash is handled at the counters. No cash drawer hardware is needed: cash is counted by hand.
/// </summary>
/// <param name="ShiftRequired">True when the till sells only while a shift is open on the counter.</param>
/// <param name="Denominations">Note and coin values offered when cash is counted, largest first.</param>
/// <param name="DifferenceLimit">A cash difference at closing above this needs "Approve cash" or a manager; 0 = any difference.</param>
/// <param name="ExpenseApprovalLimit">Expenses paid from the drawer above this need approval; 0 = every expense.</param>
public sealed record CashPolicy(bool ShiftRequired, IReadOnlyList<decimal> Denominations, decimal DifferenceLimit, decimal ExpenseApprovalLimit)
{
    public const decimal MaxLimit = 10_000_000m;

    public static CashPolicy Default { get; } = new(true, CashDenominations.Default, 0m, 0m);

    /// <summary>Cash put in or taken out by the owner, petty cash and bank deposits always need approval; expenses above the limit.</summary>
    public bool NeedsApproval(CashMovementType type, decimal amount) => type switch
    {
        CashMovementType.Receipt => false,
        CashMovementType.Expense => amount > ExpenseApprovalLimit,
        _ => true,
    };

    public bool DifferenceNeedsApproval(decimal difference) => Math.Abs(difference) > DifferenceLimit;

    public string? Check() =>
        CashDenominations.Normalize(Denominations ?? []).Error
        ?? (DifferenceLimit is < 0 or > MaxLimit || decimal.Round(DifferenceLimit, 2) != DifferenceLimit
            ? "Type the allowed cash difference in rupees (0 = any difference needs a manager)."
            : ExpenseApprovalLimit is < 0 or > MaxLimit || decimal.Round(ExpenseApprovalLimit, 2) != ExpenseApprovalLimit
                ? "Type the expense limit in rupees (0 = every expense needs a manager)."
                : null);
}

/// <summary>An extra place that receives a copy of every backup (a folder on a USB drive, external disk, network or cloud folder).</summary>
public sealed record BackupTarget(string Folder, BackupTargetKind Kind)
{
    /// <summary>The kind in words with the folder, for the history ("USB drive F:\ShopBackups", "Network folder \\pc\Backups").</summary>
    public string Describe()
    {
        var text = $"{KindText(Kind)} {Path.TrimEndingDirectorySeparator(Folder.Trim())}";
        return text.Length <= Domain.SystemData.BackupHistory.DestinationMaxLength ? text : text[..(Domain.SystemData.BackupHistory.DestinationMaxLength - 1)] + "…";
    }

    public static string KindText(BackupTargetKind kind) => kind switch
    {
        BackupTargetKind.UsbDrive => "USB drive",
        BackupTargetKind.ExternalDisk => "External SSD or disk",
        BackupTargetKind.NetworkFolder => "Network folder",
        BackupTargetKind.CloudFolder => "Cloud folder",
        _ => "Other folder",
    };
}

public sealed record BackupSettings(string Folder, BackupSchedule Schedule, TimeOnly Time, int RetentionCount)
{
    public const int MaxRetentionCount = 365;
    public const int MaxCopies = 4;
    public static readonly TimeOnly DefaultTime = new(21, 0);
    public const int DefaultRetentionCount = 30;

    public static BackupSettings Default(string folder) => new(folder, BackupSchedule.Daily, DefaultTime, DefaultRetentionCount);

    /// <summary>The day of a weekly backup.</summary>
    public DayOfWeek Weekday { get; init; } = DayOfWeek.Sunday;

    /// <summary>The day of a monthly backup (1–28, so that every month has it).</summary>
    public int MonthDay { get; init; } = 1;

    /// <summary>Also make a backup each time the application is closed.</summary>
    public bool OnClose { get; init; }

    /// <summary>Protect backups with the backup password (AES-256-GCM).</summary>
    public bool Encrypt { get; init; }

    /// <summary>Extra copies of every backup.</summary>
    public IReadOnlyList<BackupTarget> Copies { get; init; } = [];

    /// <summary>Null when the settings are valid, otherwise a message for the user.</summary>
    public string? Check()
    {
        if (!IsFullFolder(Folder))
        {
            return "Choose a full folder path for backups, for example E:\\Backups or a USB drive.";
        }

        if (!Enum.IsDefined(Schedule) || !Enum.IsDefined(Weekday))
        {
            return "Choose when automatic backups run.";
        }

        if (MonthDay is < 1 or > 28)
        {
            return "Choose a day of the month from 1 to 28 for the monthly backup.";
        }

        if (Copies.Count > MaxCopies)
        {
            return $"Choose at most {MaxCopies} extra places for copies.";
        }

        foreach (var copy in Copies)
        {
            if (!IsFullFolder(copy.Folder) || !Enum.IsDefined(copy.Kind))
            {
                return "Each extra copy needs a full folder path, for example F:\\ShopBackups or \\\\OFFICE-PC\\Backups.";
            }

            if (SameFolder(copy.Folder, Folder) || Copies.Count(c => SameFolder(c.Folder, copy.Folder)) > 1)
            {
                return "Each copy must go to a different folder from the backup folder and from the other copies.";
            }
        }

        return RetentionCount is < 0 or > MaxRetentionCount
            ? $"Keep between 1 and {MaxRetentionCount} backups, or choose to keep all."
            : null;
    }

    /// <summary>"Keep all" is stored as 0.</summary>
    public bool KeepsAll => RetentionCount == 0;

    public bool Equals(BackupSettings? other) =>
        other is not null && Folder == other.Folder && Schedule == other.Schedule && Time == other.Time && RetentionCount == other.RetentionCount &&
        Weekday == other.Weekday && MonthDay == other.MonthDay && OnClose == other.OnClose && Encrypt == other.Encrypt && Copies.SequenceEqual(other.Copies);

    public override int GetHashCode() => HashCode.Combine(Folder, Schedule, Time, RetentionCount, Weekday, MonthDay, OnClose, Encrypt);

    private static bool IsFullFolder(string? folder) => !string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder) && folder.Length <= 400;

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a.Trim()), Path.TrimEndingDirectorySeparator(b.Trim()), StringComparison.OrdinalIgnoreCase);
}

/// <summary>When the next automatic backup is due (pure calculation, in Pakistan time).</summary>
public static class BackupPlanner
{
    /// <summary>The latest daily scheduled moment at or before <paramref name="localNow"/>.</summary>
    public static DateTime MostRecentScheduledTime(DateTime localNow, TimeOnly time) =>
        MostRecentScheduledTime(localNow, new BackupSettings(@"C:\", BackupSchedule.Daily, time, 1));

    /// <summary>The latest scheduled moment (daily, weekly or monthly) at or before <paramref name="localNow"/>.</summary>
    public static DateTime MostRecentScheduledTime(DateTime localNow, BackupSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var time = settings.Time.ToTimeSpan();
        switch (settings.Schedule)
        {
            case BackupSchedule.Weekly:
            {
                var back = ((int)localNow.DayOfWeek - (int)settings.Weekday + 7) % 7;
                var candidate = localNow.Date.AddDays(-back) + time;
                return candidate <= localNow ? candidate : candidate.AddDays(-7);
            }

            case BackupSchedule.Monthly:
            {
                var candidate = new DateTime(localNow.Year, localNow.Month, settings.MonthDay) + time;
                return candidate <= localNow ? candidate : candidate.AddMonths(-1);
            }

            default:
            {
                var today = localNow.Date + time;
                return today <= localNow ? today : today.AddDays(-1);
            }
        }
    }

    /// <summary>
    /// A backup is due when the last automatic backup (or the moment the schedule was set) is older than the most
    /// recent scheduled time. A backup missed because the PC was off therefore runs at the next start.
    /// </summary>
    public static bool IsDue(DateTime localNow, TimeOnly time, DateTime lastRunLocal) => lastRunLocal < MostRecentScheduledTime(localNow, time);

    public static bool IsDue(DateTime localNow, BackupSettings settings, DateTime lastRunLocal) =>
        settings is { Schedule: not BackupSchedule.Off } && lastRunLocal < MostRecentScheduledTime(localNow, settings);

    /// <summary>The next daily scheduled moment after <paramref name="localNow"/>.</summary>
    public static DateTime NextScheduledTime(DateTime localNow, TimeOnly time) => MostRecentScheduledTime(localNow, time).AddDays(1);

    /// <summary>The next scheduled moment after <paramref name="localNow"/>.</summary>
    public static DateTime NextScheduledTime(DateTime localNow, BackupSettings settings)
    {
        var last = MostRecentScheduledTime(localNow, settings);
        return settings.Schedule switch
        {
            BackupSchedule.Weekly => last.AddDays(7),
            BackupSchedule.Monthly => last.AddMonths(1),
            _ => last.AddDays(1),
        };
    }
}

/// <summary>The operations of <see cref="SystemSettingsService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ISystemSettingsService
{
    Task<HardwareSettings> GetHardwareAsync(CancellationToken cancellationToken = default);
    Task SaveHardwareAsync(HardwareSettings settings, CancellationToken cancellationToken = default);
    Task<Localization.RegionalSettings> GetRegionalAsync(CancellationToken cancellationToken = default);
    Task SaveRegionalAsync(Localization.RegionalSettings settings, CancellationToken cancellationToken = default);
    Task<Receipts.ReceiptSettings> GetReceiptsAsync(CancellationToken cancellationToken = default);
    Task SaveReceiptsAsync(Receipts.ReceiptSettings settings, CancellationToken cancellationToken = default);
    Task<SalesSettings> GetSalesAsync(CancellationToken cancellationToken = default);
    Task SaveSalesAsync(SalesSettings settings, CancellationToken cancellationToken = default);
    Task<ReturnPolicy> GetReturnPolicyAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<(Guid Id, string Name)>> GetReturnLocationsAsync(CancellationToken cancellationToken = default);
    Task SaveReturnPolicyAsync(ReturnPolicy policy, CancellationToken cancellationToken = default);
    Task<CashPolicy> GetCashPolicyAsync(CancellationToken cancellationToken = default);
    Task SaveCashPolicyAsync(CashPolicy policy, CancellationToken cancellationToken = default);
    Task<decimal> GetExpenseApprovalLimitAsync(CancellationToken cancellationToken = default);
    Task SaveExpenseApprovalLimitAsync(decimal limit, CancellationToken cancellationToken = default);
    Task<BackupSettings?> GetBackupSettingsAsync(CancellationToken cancellationToken = default);
    Task SaveBackupSettingsAsync(BackupSettings settings, string? newPassword = null, CancellationToken cancellationToken = default);
    Task SetBackupWindowsTaskAsync(bool enabled, string description, CancellationToken cancellationToken = default);
    Task<bool> GetPinSignInEnabledAsync(CancellationToken cancellationToken = default);
    Task SetPinSignInEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
    Task<SecurityPolicy> GetSecurityPolicyAsync(CancellationToken cancellationToken = default);
    Task SaveSecurityPolicyAsync(SecurityPolicy policy, CancellationToken cancellationToken = default);
    Task<InstallationMode> GetInstallationModeAsync(CancellationToken cancellationToken = default);
}

/// <summary>System settings stored in the database: devices, automatic backups, PIN sign-in, installation mode.</summary>
public sealed class SystemSettingsService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext, ISecretProtector secrets) : ISystemSettingsService
{
    internal static readonly string[] HardwareKeys =
    [
        AppSettingKeys.ReceiptPrinter, AppSettingKeys.LabelPrinter, AppSettingKeys.BarcodeScanner, AppSettingKeys.CashDrawer, AppSettingKeys.DrawerCommand,
        AppSettingKeys.CustomerDisplay, AppSettingKeys.CustomerDisplayScreen,
    ];

    private static readonly string[] SalesKeys = [AppSettingKeys.MaxDiscountPercent, AppSettingKeys.ReceiptPrinting];

    private static readonly string[] ReceiptKeys =
    [
        AppSettingKeys.ReceiptPaper, AppSettingKeys.ReceiptFontSize, AppSettingKeys.ReceiptRollMargin, AppSettingKeys.ReceiptSheetMargin,
        AppSettingKeys.ReceiptCopies, AppSettingKeys.ReceiptCode, AppSettingKeys.DocumentPrinter,
    ];

    private static readonly string[] ReturnKeys =
        [AppSettingKeys.ReturnDays, AppSettingKeys.ExchangeDays, AppSettingKeys.RefundApprovalLimit, AppSettingKeys.MoneyRefunds, AppSettingKeys.DamagedReturnsLocation];

    internal static readonly string[] BackupKeys =
    [
        AppSettingKeys.BackupFolder, AppSettingKeys.BackupSchedule, AppSettingKeys.BackupTime, AppSettingKeys.BackupRetention,
        AppSettingKeys.BackupWeekday, AppSettingKeys.BackupMonthDay, AppSettingKeys.BackupOnClose, AppSettingKeys.BackupEncrypt, AppSettingKeys.BackupCopies,
    ];

    public async Task<HardwareSettings> GetHardwareAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return ReadHardware(await AppSettingsStore.ReadAsync(db, HardwareKeys, cancellationToken));
    }

    public async Task SaveHardwareAsync(HardwareSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (settings.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await WriteHardwareAsync(db, settings, now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged, details: Describe(settings));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The regional settings (language); every signed-in person needs them for the screens and receipts.</summary>
    public async Task<Localization.RegionalSettings> GetRegionalAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return Localization.RegionalSettings.Read(await AppSettingsStore.ReadAsync(db, [AppSettingKeys.Language], cancellationToken));
    }

    public async Task SaveRegionalAsync(Localization.RegionalSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (!Enum.IsDefined(settings.Language))
        {
            throw new AppValidationException("Choose English or Urdu.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.Language, settings.Language.ToString(), now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged,
            details: settings.IsUrdu ? "Language: Urdu (right-to-left)." : "Language: English.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>How receipts and invoices are printed; every signed-in person prints receipts.</summary>
    public async Task<Receipts.ReceiptSettings> GetReceiptsAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return ReadReceipts(await AppSettingsStore.ReadAsync(db, ReceiptKeys, cancellationToken));
    }

    public async Task SaveReceiptsAsync(Receipts.ReceiptSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (settings.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReceiptPaper, settings.Paper.ToString(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReceiptFontSize, settings.FontSize.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReceiptRollMargin, settings.RollMarginMm.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReceiptSheetMargin, settings.SheetMarginMm.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReceiptCopies, settings.Copies.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReceiptCode, settings.Code.ToString(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.DocumentPrinter, string.IsNullOrWhiteSpace(settings.DocumentPrinter) ? null : settings.DocumentPrinter.Trim(), now,
            cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged,
            details: $"Receipts: {Receipts.ReceiptSettings.Describe(settings.Paper)}, letters {settings.FontSize.ToString("0.#", CultureInfo.InvariantCulture)} pt, "
                     + $"{settings.Copies} {(settings.Copies == 1 ? "copy" : "copies")}, code {settings.Code}, "
                     + $"invoice printer {(string.IsNullOrWhiteSpace(settings.DocumentPrinter) ? "asked each time" : settings.DocumentPrinter.Trim())}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static Receipts.ReceiptSettings ReadReceipts(IReadOnlyDictionary<string, string> values)
    {
        var fallback = Receipts.ReceiptSettings.Default;
        decimal Number(string key, decimal value) =>
            decimal.TryParse(AppSettingsStore.ParseText(values, key), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : value;
        var copies = int.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.ReceiptCopies), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
            ? count
            : fallback.Copies;
        var read = new Receipts.ReceiptSettings(AppSettingsStore.ParseEnum(values, AppSettingKeys.ReceiptPaper, fallback.Paper),
            Number(AppSettingKeys.ReceiptFontSize, fallback.FontSize), Number(AppSettingKeys.ReceiptRollMargin, fallback.RollMarginMm),
            Number(AppSettingKeys.ReceiptSheetMargin, fallback.SheetMarginMm), copies, AppSettingsStore.ParseEnum(values, AppSettingKeys.ReceiptCode, fallback.Code),
            AppSettingsStore.ParseText(values, AppSettingKeys.DocumentPrinter) is { Length: > 0 } printer ? printer : null);

        // A value edited outside the app never stops printing: the default is used instead.
        return read.Check() is null ? read : fallback with { DocumentPrinter = read.DocumentPrinter?.Length > HardwareSettings.PrinterNameMaxLength ? null : read.DocumentPrinter };
    }

    public async Task<SalesSettings> GetSalesAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return await ReadSalesAsync(db, cancellationToken);
    }

    public async Task SaveSalesAsync(SalesSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (settings.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.MaxDiscountPercent, settings.MaxDiscountPercent.ToString(CultureInfo.InvariantCulture), now,
            cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReceiptPrinting, settings.ReceiptPrinting.ToString(), now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged,
            details: $"Till: largest discount without a manager {settings.MaxDiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)}%, "
                     + $"receipts {settings.ReceiptPrinting switch { ReceiptPrinting.Always => "printed automatically", ReceiptPrinting.Never => "not printed", _ => "printed when the cashier chooses" }}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static async Task<SalesSettings> ReadSalesAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var values = await AppSettingsStore.ReadAsync(db, SalesKeys, cancellationToken);
        var max = decimal.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.MaxDiscountPercent), NumberStyles.Number, CultureInfo.InvariantCulture,
            out var parsed) && parsed is >= 0 and <= 100 ? parsed : SalesSettings.DefaultMaxDiscountPercent;
        return new SalesSettings(max, AppSettingsStore.ParseEnum(values, AppSettingKeys.ReceiptPrinting, ReceiptPrinting.Ask));
    }

    public async Task<ReturnPolicy> GetReturnPolicyAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return await ReadReturnPolicyAsync(db, cancellationToken);
    }

    /// <summary>The active stock locations that can hold damaged returns (for the policy's choice in Settings).</summary>
    public async Task<IReadOnlyList<(Guid Id, string Name)>> GetReturnLocationsAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var rows = await db.Warehouses.AsNoTracking().Where(w => w.IsActive).OrderBy(w => w.Name).Select(w => new { w.Id, w.Name }).ToListAsync(cancellationToken);
        return [.. rows.Select(w => (w.Id, w.Name))];
    }

    public async Task SaveReturnPolicyAsync(ReturnPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (policy.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        string? locationName = null;
        if (policy.DamagedReturnsLocationId is { } locationId)
        {
            var location = await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == locationId, cancellationToken);
            if (location is null || !location.IsActive)
            {
                throw new AppValidationException("Choose an active stock location for damaged returns.");
            }

            locationName = location.Name;
        }

        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReturnDays, policy.ReturnDays?.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ExchangeDays, policy.ExchangeDays?.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.RefundApprovalLimit, policy.RefundApprovalLimit.ToString(CultureInfo.InvariantCulture), now,
            cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.MoneyRefunds, AppSettingsStore.Format(policy.MoneyRefunds), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.DamagedReturnsLocation, policy.DamagedReturnsLocationId?.ToString(), now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged,
            details: "Returns: " + (policy.ReturnDays is { } r ? $"refunds within {r} days" : "no refund period set")
                     + ", " + (policy.ExchangeDays is { } e ? $"exchanges within {e} days" : "no exchange period set")
                     + ", " + (policy.RefundApprovalLimit == 0 ? "every refund approved" : $"refunds above Rs {policy.RefundApprovalLimit.ToString("#,##0.##", CultureInfo.InvariantCulture)} approved")
                     + (policy.MoneyRefunds ? string.Empty : ", no money refunds")
                     + ", damaged returns to " + (locationName ?? "the damaged stock of the counter's location") + ".");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<CashPolicy> GetCashPolicyAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return await ReadCashPolicyAsync(db, cancellationToken);
    }

    public async Task SaveCashPolicyAsync(CashPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (policy.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var denominations = CashDenominations.Normalize(policy.Denominations).Values!;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ShiftRequired, AppSettingsStore.Format(policy.ShiftRequired), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.CashDenominations, FormatDenominations(denominations), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.CashDifferenceLimit, policy.DifferenceLimit.ToString(CultureInfo.InvariantCulture), now,
            cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.CashExpenseLimit, policy.ExpenseApprovalLimit.ToString(CultureInfo.InvariantCulture), now,
            cancellationToken);
        static string Rupees(decimal amount) => "Rs " + amount.ToString("#,##0.##", CultureInfo.InvariantCulture);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged,
            details: "Cash: " + (policy.ShiftRequired ? "open shift needed to sell" : "selling allowed without a shift")
                     + ", notes " + string.Join(", ", denominations.Select(Rupees))
                     + ", " + (policy.DifferenceLimit == 0 ? "every cash difference approved" : $"cash differences above {Rupees(policy.DifferenceLimit)} approved")
                     + ", " + (policy.ExpenseApprovalLimit == 0 ? "every expense approved" : $"expenses above {Rupees(policy.ExpenseApprovalLimit)} approved") + ".");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Expenses up to this amount are recorded straight away; larger ones need someone with "Approve expense".</summary>
    public async Task<decimal> GetExpenseApprovalLimitAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return await ReadExpenseApprovalLimitAsync(db, cancellationToken);
    }

    public async Task SaveExpenseApprovalLimitAsync(decimal limit, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (limit is < 0 or > CashPolicy.MaxLimit || decimal.Round(limit, 2) != limit)
        {
            throw new AppValidationException("Type the expense approval limit in rupees (0 = every expense must be approved).");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ExpenseApprovalLimit, limit.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged, details: limit == 0
            ? "Expenses: every expense must be approved."
            : $"Expenses: those above Rs {limit.ToString("#,##0.##", CultureInfo.InvariantCulture)} must be approved.");
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static async Task<decimal> ReadExpenseApprovalLimitAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var values = await AppSettingsStore.ReadAsync(db, [AppSettingKeys.ExpenseApprovalLimit], cancellationToken);
        return decimal.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.ExpenseApprovalLimit), NumberStyles.Number, CultureInfo.InvariantCulture,
            out var limit) && limit is >= 0 and <= CashPolicy.MaxLimit ? limit : 0m;
    }

    internal static string FormatDenominations(IEnumerable<decimal> values) =>
        string.Join(",", values.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture)));

    internal static async Task<CashPolicy> ReadCashPolicyAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var values = await AppSettingsStore.ReadAsync(db,
            [AppSettingKeys.ShiftRequired, AppSettingKeys.CashDenominations, AppSettingKeys.CashDifferenceLimit, AppSettingKeys.CashExpenseLimit], cancellationToken);
        static decimal Limit(string? text) =>
            decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 0 and <= CashPolicy.MaxLimit ? parsed : 0m;
        var notes = (AppSettingsStore.ParseText(values, AppSettingKeys.CashDenominations) ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : -1m)
            .ToList();
        var denominations = notes.Count > 0 && CashDenominations.Normalize(notes).Values is { } valid ? valid : CashDenominations.Default;
        return new CashPolicy(
            !values.TryGetValue(AppSettingKeys.ShiftRequired, out var required) || !string.Equals(required, "false", StringComparison.OrdinalIgnoreCase),
            denominations,
            Limit(AppSettingsStore.ParseText(values, AppSettingKeys.CashDifferenceLimit)),
            Limit(AppSettingsStore.ParseText(values, AppSettingKeys.CashExpenseLimit)));
    }

    internal static async Task<ReturnPolicy> ReadReturnPolicyAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var values = await AppSettingsStore.ReadAsync(db, ReturnKeys, cancellationToken);
        static int? Days(string? text) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is >= 0 and <= ReturnPolicy.MaxDays ? days : null;
        var limit = decimal.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.RefundApprovalLimit), NumberStyles.Number, CultureInfo.InvariantCulture,
            out var parsed) && parsed is >= 0 and <= ReturnPolicy.MaxApprovalLimit ? parsed : 0m;
        return new ReturnPolicy(
            Days(AppSettingsStore.ParseText(values, AppSettingKeys.ReturnDays)),
            Days(AppSettingsStore.ParseText(values, AppSettingKeys.ExchangeDays)),
            limit,
            !values.TryGetValue(AppSettingKeys.MoneyRefunds, out var money) || !string.Equals(money, "false", StringComparison.OrdinalIgnoreCase),
            Guid.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.DamagedReturnsLocation), out var location) ? location : null);
    }

    /// <summary>Null when automatic backups have never been configured (databases from before version 1.0 setup).</summary>
    public async Task<BackupSettings?> GetBackupSettingsAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return ReadBackup(await AppSettingsStore.ReadAsync(db, BackupKeys, cancellationToken));
    }

    /// <param name="newPassword">
    /// A new backup password (stored encrypted for this Windows installation, never shown); null keeps the saved one.
    /// Needed the first time encryption is switched on.
    /// </param>
    public async Task SaveBackupSettingsAsync(BackupSettings settings, string? newPassword = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (settings.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        if (newPassword is not null && Backups.BackupEncryption.CheckPassword(newPassword) is { } weak)
        {
            throw new AppValidationException(weak);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        if (settings.Encrypt && newPassword is null &&
            AppSettingsStore.ParseText(await AppSettingsStore.ReadAsync(db, [AppSettingKeys.BackupPassword], cancellationToken), AppSettingKeys.BackupPassword) is null)
        {
            throw new AppValidationException("Type a backup password to protect the backups, and write it down: without it an encrypted backup cannot be restored.");
        }

        if (newPassword is not null)
        {
            await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupPassword, secrets.Protect(newPassword), now, cancellationToken);
        }

        await WriteBackupAsync(db, settings, now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged, details: Describe(settings));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Records that the Windows scheduled task for backups while the program is closed was set up or removed (the
    /// desktop creates the task itself; this keeps the setting and the audit trail).
    /// </summary>
    public async Task SetBackupWindowsTaskAsync(bool enabled, string description, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.SettingsManage);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupWindowsTask, AppSettingsStore.Format(enabled), now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.BackupTaskChanged, details: description);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> GetPinSignInEnabledAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return AppSettingsStore.ParseBool(await AppSettingsStore.ReadAsync(db, [AppSettingKeys.PinSignInEnabled], cancellationToken),
            AppSettingKeys.PinSignInEnabled);
    }

    public async Task SetPinSignInEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.SettingsManage);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.PinSignInEnabled, AppSettingsStore.Format(enabled), now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged, details: enabled ? "PIN sign-in turned on." : "PIN sign-in turned off.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Screen lock and session length (read by every signed-in user: the desktop applies them).</summary>
    public async Task<SecurityPolicy> GetSecurityPolicyAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return await SecurityPolicy.ReadAsync(db, cancellationToken);
    }

    public async Task SaveSecurityPolicyAsync(SecurityPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var actor = userContext.Demand(Permissions.SettingsManage);
        if (policy.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var before = await SecurityPolicy.ReadAsync(db, cancellationToken);
        if (before == policy)
        {
            return;
        }

        await policy.WriteAsync(db, now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.SettingsChanged,
            details: $"Security: lock the screen after {policy.AutoLockMinutes} minute(s) without use; sessions end after {policy.SessionHours} hour(s).");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<InstallationMode> GetInstallationModeAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        return AppSettingsStore.ParseEnum(await AppSettingsStore.ReadAsync(db, [AppSettingKeys.InstallationMode], cancellationToken),
            AppSettingKeys.InstallationMode, InstallationMode.Standalone);
    }

    internal static HardwareSettings ReadHardware(IReadOnlyDictionary<string, string> values)
    {
        var read = new HardwareSettings(
            AppSettingsStore.ParseText(values, AppSettingKeys.ReceiptPrinter),
            AppSettingsStore.ParseText(values, AppSettingKeys.LabelPrinter),
            AppSettingsStore.ParseBool(values, AppSettingKeys.BarcodeScanner),
            AppSettingsStore.ParseBool(values, AppSettingKeys.CashDrawer))
        {
            DrawerCommand = AppSettingsStore.ParseEnum(values, AppSettingKeys.DrawerCommand, CashDrawerCommand.Pin2),
            CustomerDisplay = AppSettingsStore.ParseBool(values, AppSettingKeys.CustomerDisplay),
            CustomerDisplayScreen = AppSettingsStore.ParseText(values, AppSettingKeys.CustomerDisplayScreen),
        };

        // A value edited outside the program switches that device off rather than stopping the till.
        return read.Check() is null ? read : read with { CashDrawer = read.CashDrawer && read.ReceiptPrinter is not null, CustomerDisplayScreen = null };
    }

    internal static BackupSettings? ReadBackup(IReadOnlyDictionary<string, string> values)
    {
        if (AppSettingsStore.ParseText(values, AppSettingKeys.BackupFolder) is not { } folder)
        {
            return null;
        }

        var time = TimeOnly.TryParseExact(AppSettingsStore.ParseText(values, AppSettingKeys.BackupTime), "HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed) ? parsed : BackupSettings.DefaultTime;
        var retention = int.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.BackupRetention), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var count) ? count : BackupSettings.DefaultRetentionCount;
        var monthDay = int.TryParse(AppSettingsStore.ParseText(values, AppSettingKeys.BackupMonthDay), NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var day) && day is >= 1 and <= 28 ? day : 1;
        return new BackupSettings(folder, AppSettingsStore.ParseEnum(values, AppSettingKeys.BackupSchedule, BackupSchedule.Off), time, retention)
        {
            Weekday = AppSettingsStore.ParseEnum(values, AppSettingKeys.BackupWeekday, DayOfWeek.Sunday),
            MonthDay = monthDay,
            OnClose = AppSettingsStore.ParseBool(values, AppSettingKeys.BackupOnClose),
            Encrypt = AppSettingsStore.ParseBool(values, AppSettingKeys.BackupEncrypt),
            Copies = ReadCopies(AppSettingsStore.ParseText(values, AppSettingKeys.BackupCopies)),
        };
    }

    private static IReadOnlyList<BackupTarget> ReadCopies(string? json)
    {
        if (json is null)
        {
            return [];
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<BackupTarget>>(json)?
                .Where(c => !string.IsNullOrWhiteSpace(c.Folder) && Enum.IsDefined(c.Kind)).Take(BackupSettings.MaxCopies).ToList() ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return []; // a damaged value: no extra copies rather than a broken page
        }
    }

    internal static async Task WriteHardwareAsync(IAppDbContext db, HardwareSettings settings, DateTime now, CancellationToken cancellationToken)
    {
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.ReceiptPrinter, settings.ReceiptPrinter?.Trim(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LabelPrinter, settings.LabelPrinter?.Trim(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BarcodeScanner, AppSettingsStore.Format(settings.BarcodeScanner), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.CashDrawer, AppSettingsStore.Format(settings.CashDrawer), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.DrawerCommand, settings.DrawerCommand.ToString(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.CustomerDisplay, AppSettingsStore.Format(settings.CustomerDisplay), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.CustomerDisplayScreen, settings.CustomerDisplayScreen?.Trim(), now, cancellationToken);
    }

    /// <summary>
    /// Saves the backup settings. The schedule counts from now, so the first automatic backup is the first scheduled
    /// time after the change (not one for a time that already passed).
    /// </summary>
    internal static async Task WriteBackupAsync(IAppDbContext db, BackupSettings settings, DateTime now, CancellationToken cancellationToken)
    {
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupFolder, settings.Folder.Trim(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupSchedule, settings.Schedule.ToString(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupTime, settings.Time.ToString("HH:mm", CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupRetention, settings.RetentionCount.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupWeekday, settings.Weekday.ToString(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupMonthDay, settings.MonthDay.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupOnClose, AppSettingsStore.Format(settings.OnClose), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupEncrypt, AppSettingsStore.Format(settings.Encrypt), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.BackupCopies,
            settings.Copies.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(settings.Copies), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LastAutomaticBackupUtc, AppSettingsStore.Format(now), now, cancellationToken);
    }

    internal static string Describe(HardwareSettings s) =>
        $"Devices: receipt printer '{s.ReceiptPrinter ?? "none"}', label printer '{s.LabelPrinter ?? "none"}', " +
        $"barcode scanner {(s.BarcodeScanner ? "yes" : "no")}, cash drawer {(s.CashDrawer ? $"yes ({s.DrawerCommand})" : "no")}, " +
        $"customer display {(s.CustomerDisplay ? $"yes ({s.CustomerDisplayScreen ?? "second screen"})" : "no")}.";

    internal static string Describe(BackupSettings s) =>
        $"Backups: folder '{s.Folder}', " + ScheduleText(s) +
        (s.KeepsAll ? ", keep all" : $", keep the latest {s.RetentionCount}") +
        (s.OnClose ? ", also when the program closes" : string.Empty) +
        (s.Encrypt ? ", password-protected" : string.Empty) +
        (s.Copies.Count == 0 ? "." : $", copies to {string.Join(", ", s.Copies.Select(c => $"{BackupTarget.KindText(c.Kind)} '{c.Folder}'"))}.");

    /// <summary>"automatic daily at 21:00", "automatic every Sunday at 21:00", "automatic on day 1 of each month at 21:00" or "automatic backups off".</summary>
    public static string ScheduleText(BackupSettings s) => s.Schedule switch
    {
        BackupSchedule.Daily => $"automatic daily at {s.Time:HH:mm}",
        BackupSchedule.Weekly => $"automatic every {s.Weekday} at {s.Time:HH:mm}",
        BackupSchedule.Monthly => $"automatic on day {s.MonthDay} of each month at {s.Time:HH:mm}",
        _ => "automatic backups off",
    };
}

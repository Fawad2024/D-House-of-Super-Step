using System.Collections.ObjectModel;
using System.Globalization;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Application.Hardware;
using Apex.SolePOS.Application.Labels;
using Apex.SolePOS.Hardware.Displays;
using Apex.SolePOS.Hardware.Printing;
using Apex.SolePOS.Infrastructure.Environment;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// Settings: the business details printed on receipts, the logo, the devices connected to this computer and PIN
/// sign-in. Everyone can read them; only users with "settings.manage" can change them (checked again by the services).
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly IBusinessProfileService _profileService;
    private readonly ISystemSettingsService _systemSettings;
    private readonly WindowsPrinterCatalog _printerCatalog;
    private readonly DeviceTester _deviceTester;
    private readonly ILabelService _labels;
    private readonly CustomerDisplay _customerDisplay;
    private readonly bool _canPrintLabels;
    private readonly ScanDetector _scanTest = new();
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly AppPaths _paths;
    private BusinessDetails? _saved;
    private HardwareSettings? _savedHardware;

    public SettingsViewModel(IBusinessProfileService profileService, ISystemSettingsService systemSettings, CurrentSession session,
        WindowsPrinterCatalog printerCatalog, DeviceTester deviceTester, DialogService dialogs, DisplayTimeZone timeZone, AppPaths paths, EmailSettingsViewModel email,
        ILabelService labels, CustomerDisplay customerDisplay)
    {
        _labels = labels;
        _customerDisplay = customerDisplay;
        _canPrintLabels = session.HasPermission(Permissions.InventoryPrintLabels);
        ArgumentNullException.ThrowIfNull(email);
        MailAccount = email;
        _profileService = profileService;
        _systemSettings = systemSettings;
        _printerCatalog = printerCatalog;
        _deviceTester = deviceTester;
        _dialogs = dialogs;
        _timeZone = timeZone;
        _paths = paths;
        CanEdit = session.HasPermission(Permissions.SettingsManage);
        _selectedTaxStatus = TaxStatuses[0];
        _selectedFinancialYear = Choices.Find(FinancialYears, BusinessProfile.DefaultFinancialYearStartMonth);
        _selectedReceiptPrinter = Printers[0];
        _selectedLabelPrinter = Printers[0];
    }

    public override string Title => "Settings";
    public override string Subtitle => "Business details printed on receipts, the logo, the devices connected to this computer and sign-in options.";

    public override bool HasUnsavedChanges => CanEdit &&
        ((_saved is not null && CurrentDetails() != _saved) || (_savedHardware is not null && CurrentHardware() != _savedHardware) || HasUnsavedSecurity || HasUnsavedTill || HasUnsavedReceipts || HasUnsavedReturns || HasUnsavedCash || HasUnsavedExpenses || MailAccount.HasUnsavedChanges);

    public bool HasUnsavedDetails => CanEdit && _saved is not null && CurrentDetails() != _saved;
    public bool HasUnsavedHardware => CanEdit && _savedHardware is not null && (CurrentHardware() != _savedHardware || AutoPrintReceipts != (_savedTill.ReceiptPrinting == ReceiptPrinting.Always));

    public bool CanEdit { get; }
    public bool IsReadOnly => !CanEdit;
    public string DataFolder => _paths.DataRoot;

    /// <summary>The mail account receipts are sent from.</summary>
    public EmailSettingsViewModel MailAccount { get; }

    public override void OnNavigatedFrom() => MailAccount.Password = string.Empty;
    public string TimeZoneText => $"Pakistan time ({_timeZone.TimeZone.Id}, UTC{_timeZone.TimeZone.BaseUtcOffset:\\+hh\\:mm})";
    public string DeveloperSupport => $"{ProductInfo.DeveloperName} · WhatsApp {ProductInfo.DeveloperWhatsApp}";

    public IReadOnlyList<Choice<TaxRegistrationStatus>> TaxStatuses => Choices.TaxStatuses;
    public IReadOnlyList<Choice<int>> FinancialYears => Choices.FinancialYears;
    public ObservableCollection<Choice<string?>> Printers { get; } = [new(null, "None")];

    // ---------- Business details ----------

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [Required(ErrorMessage = "Enter the business name.")]
    [MaxLength(BusinessProfile.NameMaxLength, ErrorMessage = "Use at most 150 characters.")]
    private string _businessName = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [Required(ErrorMessage = "Enter a name for this shop location, for example Main Branch.")]
    [MaxLength(BusinessProfile.BranchNameMaxLength, ErrorMessage = "Use at most 100 characters.")]
    private string _branchName = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [Required(ErrorMessage = "Enter the shop's address.")]
    [MaxLength(BusinessProfile.AddressMaxLength, ErrorMessage = "Use at most 300 characters.")]
    private string _address = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.Phone))]
    private string? _phone;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.WhatsApp))]
    private string? _whatsApp;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.Email))]
    private string? _email;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails), nameof(NeedsNtn), nameof(NeedsStrn))]
    private Choice<TaxRegistrationStatus> _selectedTaxStatus;

    public bool NeedsNtn => SelectedTaxStatus.Value != TaxRegistrationStatus.NotRegistered;
    public bool NeedsStrn => SelectedTaxStatus.Value == TaxRegistrationStatus.SalesTax;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateNtn))]
    private string? _taxNumber;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateStrn))]
    private string? _salesTaxNumber;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [MaxLength(BusinessProfile.ExchangePolicyMaxLength, ErrorMessage = "Use at most 500 characters.")]
    private string? _exchangePolicy;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [MaxLength(BusinessProfile.ReceiptFooterMaxLength, ErrorMessage = "Use at most 500 characters.")]
    private string? _receiptFooter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    private Choice<int> _selectedFinancialYear;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedDetails))]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.InvoicePrefix))]
    private string _invoicePrefix = BusinessProfile.DefaultInvoicePrefix;

    public static ValidationResult? ValidateNtn(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (SettingsViewModel)context.ObjectInstance;
        return vm.NeedsNtn && string.IsNullOrWhiteSpace(value)
            ? new ValidationResult("Enter the NTN, or choose 'Not registered for tax'.")
            : value?.Trim().Length > BusinessProfile.TaxNumberMaxLength ? new ValidationResult("Use at most 50 characters.") : ValidationResult.Success;
    }

    public static ValidationResult? ValidateStrn(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (SettingsViewModel)context.ObjectInstance;
        return vm.NeedsStrn && string.IsNullOrWhiteSpace(value)
            ? new ValidationResult("Enter the sales tax registration number (STRN).")
            : value?.Trim().Length > BusinessProfile.TaxNumberMaxLength ? new ValidationResult("Use at most 50 characters.") : ValidationResult.Success;
    }

    partial void OnSelectedTaxStatusChanged(Choice<TaxRegistrationStatus> value)
    {
        if (HasErrors)
        {
            ValidateProperty(TaxNumber, nameof(TaxNumber));
            ValidateProperty(SalesTaxNumber, nameof(SalesTaxNumber));
        }
    }

    // ---------- Logo ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoText))]
    private bool _hasCustomLogo;

    public string LogoText => HasCustomLogo ? "Your own logo is used." : "The official logo is used.";

    public ImageSource? LogoPreview => System.Windows.Application.Current?.Resources[LogoResources.BusinessLogoKey] as ImageSource;

    // ---------- Devices ----------
    // Every device is optional and off until switched on here; nothing on this card is needed to sell.

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware), nameof(HasReceiptPrinter))]
    [NotifyCanExecuteChangedFor(nameof(PrintReceiptTestCommand), nameof(PrintEscPosTestCommand), nameof(OpenDrawerTestCommand))]
    private bool _useReceiptPrinter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware), nameof(HasReceiptPrinter))]
    [NotifyCanExecuteChangedFor(nameof(PrintReceiptTestCommand), nameof(PrintEscPosTestCommand), nameof(OpenDrawerTestCommand))]
    private Choice<string?> _selectedReceiptPrinter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware), nameof(HasLabelPrinter))]
    [NotifyCanExecuteChangedFor(nameof(PrintLabelTestCommand))]
    private bool _useLabelPrinter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware), nameof(HasLabelPrinter))]
    [NotifyCanExecuteChangedFor(nameof(PrintLabelTestCommand))]
    private Choice<string?> _selectedLabelPrinter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware))]
    [NotifyCanExecuteChangedFor(nameof(OpenDrawerTestCommand))]
    private bool _cashDrawer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware))]
    private Choice<CashDrawerCommand> _selectedDrawerCommand = DrawerCommands[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware))]
    private bool _barcodeScanner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware))]
    private bool _customerDisplayOn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(HasUnsavedHardware))]
    private Choice<string?> _selectedDisplayScreen = new(null, FirstOtherScreen);

    [ObservableProperty]
    private string? _scannerTestText;

    [ObservableProperty]
    private string? _scannerTestResult;

    [ObservableProperty]
    private bool _scannerTestPassed;

    [ObservableProperty]
    private string? _displayTestResult;

    private const string FirstOtherScreen = "The first screen that is not the main one";

    public static IReadOnlyList<Choice<CashDrawerCommand>> DrawerCommands { get; } =
    [
        new(CashDrawerCommand.Pin2, "Standard (ESC p, pin 2): most printers"),
        new(CashDrawerCommand.Pin5, "Second connector (ESC p, pin 5)"),
        new(CashDrawerCommand.RealTimePulse, "Real-time pulse (DLE DC4): if the others do not work"),
    ];

    /// <summary>Screens for the customer display: "first other screen" and every screen that is not the main one.</summary>
    public ObservableCollection<Choice<string?>> DisplayScreens { get; } = [];

    public bool HasReceiptPrinter => UseReceiptPrinter && SelectedReceiptPrinter?.Value is not null;
    public bool HasLabelPrinter => UseLabelPrinter && SelectedLabelPrinter?.Value is not null;

    /// <summary>"Print every receipt automatically" (the same choice as on the Till card; saved by either button).</summary>
    public bool AutoPrintReceipts
    {
        get => SelectedReceiptPrinting.Value == ReceiptPrinting.Always;
        set
        {
            if (value != AutoPrintReceipts)
            {
                SelectedReceiptPrinting = Choices.Find(ReceiptPrintingChoices, value ? ReceiptPrinting.Always : ReceiptPrinting.Ask);
            }
        }
    }

    partial void OnUseReceiptPrinterChanged(bool value)
    {
        if (value && SelectedReceiptPrinter.Value is null)
        {
            SelectedReceiptPrinter = Printers.FirstOrDefault(p => p.Value is not null) ?? Printers[0];
        }

        if (!value)
        {
            CashDrawer = false;
        }
    }

    partial void OnUseLabelPrinterChanged(bool value)
    {
        if (value && SelectedLabelPrinter.Value is null)
        {
            SelectedLabelPrinter = Printers.FirstOrDefault(p => p.Value is not null) ?? Printers[0];
        }
    }

    partial void OnSelectedReceiptPrinterChanged(Choice<string?> value)
    {
        // The drop-down passes null while its list is filled again: nobody chose "no printer" then.
        if (value is { Value: null })
        {
            CashDrawer = false;
        }
    }

    /// <summary>The scanner test box: the code arrived (Enter). Shows what was read and whether it came fast enough to be a scanner.</summary>
    public void ScannerTestCharacter(char character, TimeSpan at) => _scanTest.Push(character, at);

    public void ScannerTestEnter(TimeSpan at)
    {
        var typed = ScannerTestText?.Trim();
        var scan = _scanTest.Enter(at);
        ScannerTestText = string.Empty;
        if (string.IsNullOrEmpty(typed))
        {
            ScannerTestResult = null;
            return;
        }

        ScannerTestPassed = scan is not null;
        ScannerTestResult = scan is not null
            ? $"The scanner works: it read \"{scan.Code}\" ({scan.Code.Length} characters, {scan.AverageGapMs:0.#} ms per character) and pressed Enter."
            : $"\"{typed}\" looks typed by hand, not scanned. Scan a barcode into this box: the scanner must be in keyboard (HID) mode and send Enter after each code.";
    }

    // ---------- Sign-in ----------

    [ObservableProperty] private bool _pinSignInEnabled;

    // ---------- Screen lock and sessions ----------

    private SecurityPolicy _savedSecurity = SecurityPolicy.Default;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedSecurity))]
    private string _autoLockMinutesText = SecurityPolicy.DefaultAutoLockMinutes.ToString(CultureInfo.CurrentCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedSecurity))]
    private string _sessionHoursText = SecurityPolicy.DefaultSessionHours.ToString(CultureInfo.CurrentCulture);

    public string AutoLockHint => $"From {SecurityPolicy.MinAutoLockMinutes} to {SecurityPolicy.MaxAutoLockMinutes} minutes without use. Open work stays; the person unlocks with their password or PIN.";
    public string SessionHoursHint => $"From {SecurityPolicy.MinSessionHours} to {SecurityPolicy.MaxSessionHours} hours. After that the person signs in again.";

    public bool HasUnsavedSecurity => CanEdit &&
        (AutoLockMinutesText.Trim() != _savedSecurity.AutoLockMinutes.ToString(CultureInfo.CurrentCulture) ||
        SessionHoursText.Trim() != _savedSecurity.SessionHours.ToString(CultureInfo.CurrentCulture));

    private void ShowSecurity(SecurityPolicy policy)
    {
        _savedSecurity = policy;
        AutoLockMinutesText = policy.AutoLockMinutes.ToString(CultureInfo.CurrentCulture);
        SessionHoursText = policy.SessionHours.ToString(CultureInfo.CurrentCulture);
    }

    [RelayCommand]
    private async Task SaveSecurityAsync()
    {
        if (!int.TryParse(AutoLockMinutesText.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var minutes) ||
            !int.TryParse(SessionHoursText.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var hours))
        {
            ErrorMessage = "Enter whole numbers for the minutes and hours.";
            return;
        }

        var policy = new SecurityPolicy(minutes, hours);
        if (policy.Check() is { } error)
        {
            ErrorMessage = error;
            return;
        }

        if (await RunAsync(() => _systemSettings.SaveSecurityPolicyAsync(policy),
                $"Saved. Screens lock after {Plural(minutes, "minute")} without use; sessions end after {Plural(hours, "hour")}. New sessions use the new length."))
        {
            ShowSecurity(policy);
        }
    }

    // ---------- Till ----------

    private SalesSettings _savedTill = SalesSettings.Default;

    public static IReadOnlyList<Choice<ReceiptPrinting>> ReceiptPrintingChoices { get; } =
    [
        new(ReceiptPrinting.Ask, "Offer a Print receipt button after each sale"),
        new(ReceiptPrinting.Always, "Print every receipt automatically"),
        new(ReceiptPrinting.Never, "Do not print (print only when asked, F9)"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedTill))]
    private string _maxDiscountText = SalesSettings.DefaultMaxDiscountPercent.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedTill), nameof(AutoPrintReceipts), nameof(HasUnsavedHardware), nameof(HasUnsavedChanges))]
    private Choice<ReceiptPrinting> _selectedReceiptPrinting = ReceiptPrintingChoices[0];

    public bool HasUnsavedTill => CanEdit &&
        (MaxDiscountText.Trim() != _savedTill.MaxDiscountPercent.ToString("0.##", CultureInfo.InvariantCulture) ||
        SelectedReceiptPrinting.Value != _savedTill.ReceiptPrinting);

    private void ShowTill(SalesSettings settings)
    {
        _savedTill = settings;
        MaxDiscountText = settings.MaxDiscountPercent.ToString("0.##", CultureInfo.InvariantCulture);
        SelectedReceiptPrinting = Choices.Find(ReceiptPrintingChoices, settings.ReceiptPrinting);
    }

    [RelayCommand]
    private async Task SaveTillAsync()
    {
        if (!decimal.TryParse(MaxDiscountText.Trim().TrimEnd('%'), NumberStyles.Number, CultureInfo.InvariantCulture, out var percent))
        {
            ErrorMessage = "Type the largest discount as a percentage, for example 10.";
            return;
        }

        var settings = new SalesSettings(percent, SelectedReceiptPrinting.Value);
        if (settings.Check() is { } error)
        {
            ErrorMessage = error;
            return;
        }

        if (await RunAsync(() => _systemSettings.SaveSalesAsync(settings), "Till settings saved."))
        {
            ShowTill(settings);
            OnPropertyChanged(nameof(HasUnsavedHardware));
        }
    }

    // ---------- Receipts and invoices ----------

    private Application.Receipts.ReceiptSettings _savedReceipts = Application.Receipts.ReceiptSettings.Default;

    public static IReadOnlyList<Choice<Application.Receipts.ReceiptPaper>> PaperChoices { get; } =
        [.. Enum.GetValues<Application.Receipts.ReceiptPaper>().Select(p => new Choice<Application.Receipts.ReceiptPaper>(p, Application.Receipts.ReceiptSettings.Describe(p)))];

    public static IReadOnlyList<Choice<Application.Receipts.ReceiptCode>> CodeChoices { get; } =
    [
        new(Application.Receipts.ReceiptCode.Barcode, "Barcode of the invoice number"),
        new(Application.Receipts.ReceiptCode.QrCode, "QR code of the invoice number"),
        new(Application.Receipts.ReceiptCode.None, "No code"),
    ];

    public static IReadOnlyList<int> CopyChoices { get; } = [.. Enumerable.Range(1, Application.Receipts.ReceiptSettings.MaxCopies)];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReceipts), nameof(HasUnsavedChanges))]
    private Choice<Application.Receipts.ReceiptPaper> _selectedPaper = PaperChoices[1];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReceipts), nameof(HasUnsavedChanges))]
    private string _fontSizeText = "9";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReceipts), nameof(HasUnsavedChanges))]
    private string _rollMarginText = "2";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReceipts), nameof(HasUnsavedChanges))]
    private string _sheetMarginText = "12";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReceipts), nameof(HasUnsavedChanges))]
    private int _copies = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReceipts), nameof(HasUnsavedChanges))]
    private Choice<Application.Receipts.ReceiptCode> _selectedCode = CodeChoices[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReceipts), nameof(HasUnsavedChanges))]
    private Choice<string?>? _selectedDocumentPrinter;

    public bool HasUnsavedReceipts => CanEdit && CurrentReceipts() is var current && (current is null || current != _savedReceipts);

    private static string Number(decimal value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    private Application.Receipts.ReceiptSettings? CurrentReceipts()
    {
        static decimal? Parse(string text) =>
            decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
        return Parse(FontSizeText) is { } font && Parse(RollMarginText) is { } roll && Parse(SheetMarginText) is { } sheet
            ? new Application.Receipts.ReceiptSettings(SelectedPaper.Value, font, roll, sheet, Copies, SelectedCode.Value, SelectedDocumentPrinter?.Value)
            : null;
    }

    private void ShowReceipts(Application.Receipts.ReceiptSettings settings)
    {
        _savedReceipts = settings;
        SelectedPaper = Choices.Find(PaperChoices, settings.Paper);
        (FontSizeText, RollMarginText, SheetMarginText) = (Number(settings.FontSize), Number(settings.RollMarginMm), Number(settings.SheetMarginMm));
        Copies = settings.Copies;
        SelectedCode = Choices.Find(CodeChoices, settings.Code);
        SelectedDocumentPrinter = Printers.FirstOrDefault(p => string.Equals(p.Value, settings.DocumentPrinter, StringComparison.OrdinalIgnoreCase)) ?? Printers.FirstOrDefault();
        OnPropertyChanged(nameof(HasUnsavedReceipts));
    }

    [RelayCommand]
    private async Task SaveReceiptsAsync()
    {
        if (CurrentReceipts() is not { } settings)
        {
            ErrorMessage = "Type the letter size and margins as numbers, for example 9 and 2.";
            return;
        }

        if (settings.Check() is { } error)
        {
            ErrorMessage = error;
            return;
        }

        if (await RunAsync(() => _systemSettings.SaveReceiptsAsync(settings), "Receipt settings saved."))
        {
            ShowReceipts(settings);
        }
    }

    // ---------- Returns ----------

    private ReturnPolicy _savedReturns = ReturnPolicy.Default;

    /// <summary>"Counter's own location" (null) or an active stock location for damaged returns.</summary>
    public ObservableCollection<Choice<Guid?>> DamagedLocations { get; } = [new(null, "The counter's location (damaged stock)")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReturns))]
    private string _returnDaysText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReturns))]
    private string _exchangeDaysText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReturns))]
    private string _refundLimitText = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReturns))]
    private bool _moneyRefunds = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedReturns))]
    private Choice<Guid?>? _selectedDamagedLocation;

    public bool HasUnsavedReturns => CanEdit && ReadReturnPolicy(out _) is { } policy && policy != _savedReturns;

    private void ShowReturns(ReturnPolicy policy, IReadOnlyList<(Guid Id, string Name)> locations)
    {
        _savedReturns = policy;
        while (DamagedLocations.Count > 1)
        {
            DamagedLocations.RemoveAt(1);
        }

        foreach (var (id, name) in locations)
        {
            DamagedLocations.Add(new Choice<Guid?>(id, name));
        }

        ReturnDaysText = policy.ReturnDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ExchangeDaysText = policy.ExchangeDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        RefundLimitText = policy.RefundApprovalLimit.ToString("0.##", CultureInfo.InvariantCulture);
        MoneyRefunds = policy.MoneyRefunds;
        SelectedDamagedLocation = DamagedLocations.FirstOrDefault(l => l.Value == policy.DamagedReturnsLocationId) ?? DamagedLocations[0];
        OnPropertyChanged(nameof(HasUnsavedReturns));
    }

    /// <summary>The policy as typed; empty days mean "not set" (the shop's period is never assumed).</summary>
    private ReturnPolicy? ReadReturnPolicy(out string? error)
    {
        error = null;
        int? Days(string text, string what, ref string? problem)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days))
            {
                return days;
            }

            problem ??= $"Type the {what} as a number of days, or leave it empty if the shop has none.";
            return null;
        }

        var returnDays = Days(ReturnDaysText, "refund period", ref error);
        var exchangeDays = Days(ExchangeDaysText, "exchange period", ref error);
        var limit = string.IsNullOrWhiteSpace(RefundLimitText) ? 0m : TillMath.Amount(RefundLimitText);
        if (limit is null)
        {
            error ??= "Type the refund amount a manager must approve, for example 5000 (0 means every refund).";
        }

        if (error is not null)
        {
            return null;
        }

        var policy = new ReturnPolicy(returnDays, exchangeDays, limit!.Value, MoneyRefunds, SelectedDamagedLocation?.Value);
        error = policy.Check();
        return error is null ? policy : null;
    }

    [RelayCommand]
    private async Task SaveReturnsAsync()
    {
        if (ReadReturnPolicy(out var error) is not { } policy)
        {
            ErrorMessage = error;
            return;
        }

        if (await RunAsync(() => _systemSettings.SaveReturnPolicyAsync(policy), "Return policy saved."))
        {
            _savedReturns = policy;
            OnPropertyChanged(nameof(HasUnsavedReturns));
        }
    }

    // ---------- Cash and shifts ----------

    private CashPolicy _savedCash = CashPolicy.Default;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedCash))]
    private bool _shiftRequired = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedCash))]
    private string _denominationsText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedCash))]
    private string _differenceLimitText = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedCash))]
    private string _expenseLimitText = "0";

    public bool HasUnsavedCash => CanEdit && ReadCashPolicy(out _) is { } policy && !SameCash(policy, _savedCash);

    private static bool SameCash(CashPolicy a, CashPolicy b) =>
        a.ShiftRequired == b.ShiftRequired && a.DifferenceLimit == b.DifferenceLimit && a.ExpenseApprovalLimit == b.ExpenseApprovalLimit
        && a.Denominations.SequenceEqual(b.Denominations);

    private void ShowCash(CashPolicy policy)
    {
        _savedCash = policy;
        ShiftRequired = policy.ShiftRequired;
        DenominationsText = string.Join(", ", policy.Denominations.Select(d => d.ToString("0.##", CultureInfo.InvariantCulture)));
        DifferenceLimitText = policy.DifferenceLimit.ToString("0.##", CultureInfo.InvariantCulture);
        ExpenseLimitText = policy.ExpenseApprovalLimit.ToString("0.##", CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(HasUnsavedCash));
    }

    /// <summary>The cash rules as typed: note values separated by commas, limits in rupees (0 = a manager approves every one).</summary>
    private CashPolicy? ReadCashPolicy(out string? error)
    {
        error = null;
        var values = new List<decimal>();
        foreach (var part in DenominationsText.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (TillMath.Amount(part) is { } value)
            {
                values.Add(value);
            }
            else
            {
                error = $"'{part}' is not a note value. Type the values separated by commas, for example 5000, 1000, 500.";
                return null;
            }
        }

        var (normalized, problem) = CashDenominations.Normalize(values);
        if (normalized is null)
        {
            error = problem;
            return null;
        }

        var difference = string.IsNullOrWhiteSpace(DifferenceLimitText) ? 0m : TillMath.Amount(DifferenceLimitText);
        var expense = string.IsNullOrWhiteSpace(ExpenseLimitText) ? 0m : TillMath.Amount(ExpenseLimitText);
        if (difference is null || expense is null)
        {
            error = "Type the limits in rupees, for example 100 (0 means a manager approves every one).";
            return null;
        }

        var policy = new CashPolicy(ShiftRequired, normalized, difference.Value, expense.Value);
        error = policy.Check();
        return error is null ? policy : null;
    }

    [RelayCommand]
    private async Task SaveCashAsync()
    {
        if (ReadCashPolicy(out var error) is not { } policy)
        {
            ErrorMessage = error;
            return;
        }

        if (await RunAsync(() => _systemSettings.SaveCashPolicyAsync(policy), "Cash and shift rules saved."))
        {
            ShowCash(policy);
        }
    }

    // ---------- Expenses ----------

    private decimal _savedVoucherLimit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedExpenses))]
    private string _voucherLimitText = "0";

    public bool HasUnsavedExpenses => CanEdit && VoucherLimitText.Trim() != VoucherLimit(_savedVoucherLimit);

    private static string VoucherLimit(decimal limit) => limit.ToString("0.##", CultureInfo.InvariantCulture);

    private void ShowExpenses(decimal limit)
    {
        _savedVoucherLimit = limit;
        VoucherLimitText = VoucherLimit(limit);
        OnPropertyChanged(nameof(HasUnsavedExpenses));
    }

    [RelayCommand]
    private async Task SaveExpensesAsync()
    {
        var limit = string.IsNullOrWhiteSpace(VoucherLimitText) ? 0m : TillMath.Amount(VoucherLimitText);
        if (limit is null)
        {
            ErrorMessage = "Type the limit in rupees, for example 2000 (0 means every expense is approved).";
            return;
        }

        if (await RunAsync(() => _systemSettings.SaveExpenseApprovalLimitAsync(limit.Value), "Expense rule saved."))
        {
            ShowExpenses(limit.Value);
        }
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    // ---------- Loading and saving ----------

    public override Task LoadAsync() => RunAsync(async () =>
    {
        // Never overwrite changes the user has typed but not saved.
        if (!HasUnsavedDetails && await _profileService.GetAsync() is { } profile)
        {
            Show(profile.Details);
            HasCustomLogo = profile.HasCustomLogo;
            OnPropertyChanged(nameof(LogoPreview));
        }

        var installed = await Task.Run(_printerCatalog.GetInstalledPrinters);
        if (!HasUnsavedHardware)
        {
            var hardware = await _systemSettings.GetHardwareAsync();
            FillPrinters(installed, hardware.ReceiptPrinter, hardware.LabelPrinter);
            ShowHardware(hardware);
        }
        else
        {
            FillPrinters(installed, SelectedReceiptPrinter.Value, SelectedLabelPrinter.Value);
        }

        PinSignInEnabled = await _systemSettings.GetPinSignInEnabledAsync();
        var regional = await _systemSettings.GetRegionalAsync();
        _savedLanguage = regional.Language;
        Language = Languages.First(l => l.Value == regional.Language);
        if (!HasUnsavedTill)
        {
            ShowTill(await _systemSettings.GetSalesAsync());
        }

        if (!HasUnsavedReceipts)
        {
            var receipts = await _systemSettings.GetReceiptsAsync();
            if (receipts.DocumentPrinter is { } documentPrinter && !Printers.Any(p => string.Equals(p.Value, documentPrinter, StringComparison.OrdinalIgnoreCase)))
            {
                Printers.Add(new Choice<string?>(documentPrinter, $"{documentPrinter} (not found)"));
            }

            ShowReceipts(receipts);
        }

        if (!HasUnsavedSecurity)
        {
            ShowSecurity(await _systemSettings.GetSecurityPolicyAsync());
        }

        if (!HasUnsavedReturns)
        {
            ShowReturns(await _systemSettings.GetReturnPolicyAsync(), await _systemSettings.GetReturnLocationsAsync());
        }

        if (!HasUnsavedCash)
        {
            ShowCash(await _systemSettings.GetCashPolicyAsync());
        }

        if (!HasUnsavedExpenses)
        {
            ShowExpenses(await _systemSettings.GetExpenseApprovalLimitAsync());
        }

        await MailAccount.LoadAsync();
    });

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (!ValidateFields(nameof(BusinessName), nameof(BranchName), nameof(Address), nameof(Phone), nameof(WhatsApp), nameof(Email),
                nameof(TaxNumber), nameof(SalesTaxNumber), nameof(ExchangePolicy), nameof(ReceiptFooter), nameof(InvoicePrefix)))
        {
            return;
        }

        var details = CurrentDetails();
        if (await RunAsync(() => _profileService.UpdateAsync(details), "Business details saved."))
        {
            if (await _profileService.GetAsync() is { } saved)
            {
                Show(saved.Details);
            }

            WeakReferenceMessenger.Default.Send(new BusinessProfileChangedMessage());
        }
    }

    [RelayCommand]
    private void DiscardChanges()
    {
        if (_saved is not null)
        {
            Show(_saved);
        }

        if (_savedHardware is not null)
        {
            ShowHardware(_savedHardware);
        }

        ErrorMessage = null;
        StatusMessage = "Changes discarded.";
    }

    [RelayCommand]
    private async Task ChooseLogoAsync()
    {
        var file = _dialogs.PickImageFile("Choose the business logo");
        if (file is null)
        {
            return;
        }

        byte[]? data = null;
        var ok = await RunAsync(async () =>
        {
            if (new FileInfo(file).Length > BusinessLogo.MaxBytes)
            {
                throw new AppValidationException("This image is larger than 2 MB. Choose a smaller PNG or JPEG file.");
            }

            data = await File.ReadAllBytesAsync(file);
            if (LogoResources.TryLoad(data) is null)
            {
                throw new AppValidationException("This file is not a PNG or JPEG image that can be shown. Choose another file.");
            }

            await _profileService.SetLogoAsync(data);
        }, "The new logo is saved.");
        if (ok)
        {
            LogoResources.Apply(data);
            HasCustomLogo = true;
            OnPropertyChanged(nameof(LogoPreview));
        }
    }

    [RelayCommand]
    private async Task UseOfficialLogoAsync()
    {
        if (await RunAsync(() => _profileService.SetLogoAsync(null), "The official logo is used again."))
        {
            LogoResources.Apply(null);
            HasCustomLogo = false;
            OnPropertyChanged(nameof(LogoPreview));
        }
    }

    // ---- Regional ---------------------------------------------------------------------------------------------------

    public IReadOnlyList<Choice<Application.Localization.AppLanguage>> Languages { get; } =
    [
        new(Application.Localization.AppLanguage.English, "English"),
        new(Application.Localization.AppLanguage.Urdu, "اردو  Urdu (right to left)"),
    ];

    private Application.Localization.AppLanguage _savedLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedLanguage))]
    private Choice<Application.Localization.AppLanguage>? _language;

    public bool HasUnsavedLanguage => Language is { } chosen && chosen.Value != _savedLanguage;

    public string RegionalText =>
        $"Currency {Application.Localization.RegionalSettings.Currency} (Rs) · Country {Application.Localization.RegionalSettings.Country} · Time zone {TimeZoneText} · "
        + $"Dates {Application.Localization.RegionalSettings.DateFormat} (for example 22-Dec-2026)";

    [RelayCommand]
    private async Task SaveLanguageAsync()
    {
        if (Language is not { } chosen)
        {
            return;
        }

        if (await RunAsync(() => _systemSettings.SaveRegionalAsync(new Application.Localization.RegionalSettings(chosen.Value)),
                chosen.Value == Application.Localization.AppLanguage.Urdu
                    ? "Urdu is on: the menu, page titles, till totals, customer display and receipt headings are in Urdu, and the layout is right to left."
                    : "English is on."))
        {
            _savedLanguage = chosen.Value;
            OnPropertyChanged(nameof(HasUnsavedLanguage));
            WeakReferenceMessenger.Default.Send(new BusinessProfileChangedMessage());
        }
    }

    [RelayCommand]
    private async Task SaveHardwareAsync()
    {
        if (UseReceiptPrinter && SelectedReceiptPrinter.Value is null)
        {
            ErrorMessage = "Choose the receipt printer, or switch the receipt printer off.";
            return;
        }

        if (UseLabelPrinter && SelectedLabelPrinter.Value is null)
        {
            ErrorMessage = "Choose the label printer, or switch the label printer off.";
            return;
        }

        var hardware = CurrentHardware();
        var printing = AutoPrintReceipts ? ReceiptPrinting.Always : _savedTill.ReceiptPrinting == ReceiptPrinting.Always ? ReceiptPrinting.Ask : _savedTill.ReceiptPrinting;
        var till = _savedTill with { ReceiptPrinting = printing };
        if (await RunAsync(async () =>
            {
                await _systemSettings.SaveHardwareAsync(hardware);
                if (till != _savedTill)
                {
                    await _systemSettings.SaveSalesAsync(till);
                }
            }, "Device settings saved. They apply on this computer the next time the till is opened."))
        {
            _savedTill = till;
            OnPropertyChanged(nameof(HasUnsavedTill));
            ShowHardware(hardware);
            _customerDisplay.Configure(hardware, BusinessName);
        }
    }

    [RelayCommand]
    private async Task SetPinSignInAsync(bool enabled)
    {
        if (!await RunAsync(() => _systemSettings.SetPinSignInEnabledAsync(enabled),
                enabled ? "PIN sign-in is on. Staff can now set a PIN under 'Change password'. Anyone who manages users, roles, settings or restores backups always uses their password."
                        : "PIN sign-in is off. Everyone signs in with their password."))
        {
            PinSignInEnabled = !enabled;
        }
    }

    [RelayCommand(CanExecute = nameof(HasReceiptPrinter))]
    private Task PrintReceiptTestAsync() => RunAsync(() =>
    {
        DeviceErrors.Test(() => _deviceTester.PrintTestPage(SelectedReceiptPrinter.Value!, BusinessName, narrow: true));
        return Task.CompletedTask;
    }, "Test page sent to the receipt printer through its Windows driver.");

    /// <summary>Optional: a few lines in raw ESC/POS and a paper cut, for printers that understand it.</summary>
    [RelayCommand(CanExecute = nameof(HasReceiptPrinter))]
    private Task PrintEscPosTestAsync() => RunAsync(() =>
    {
        DeviceErrors.Test(() => _deviceTester.PrintEscPosTest(SelectedReceiptPrinter.Value!, BusinessName));
        return Task.CompletedTask;
    }, "ESC/POS test sent. If the printer printed strange characters or nothing, it does not use ESC/POS: receipts still print through the Windows driver.");

    [RelayCommand(CanExecute = nameof(HasLabelPrinter))]
    private async Task PrintLabelTestAsync()
    {
        var settings = LabelSettings.Default;
        if (_canPrintLabels && !await RunAsync(async () => settings = (await _labels.GetSetupAsync()).Settings))
        {
            return;
        }

        await RunAsync(() =>
        {
            DeviceErrors.Test(() => DeviceTester.PrintTestLabel(SelectedLabelPrinter.Value!, settings, BusinessName));
            return Task.CompletedTask;
        }, $"A sample label ({settings.Describe()}) was sent to the label printer. Scan its barcode to check it.");
    }

    private bool CanOpenDrawer() => HasReceiptPrinter && CashDrawer;

    [RelayCommand(CanExecute = nameof(CanOpenDrawer))]
    private Task OpenDrawerTestAsync() => RunAsync(() =>
    {
        DeviceErrors.Test(() => DeviceTester.OpenCashDrawer(SelectedReceiptPrinter.Value!, SelectedDrawerCommand.Value));
        return Task.CompletedTask;
    }, "Open command sent. If the drawer did not open, check its cable to the receipt printer, or try another opening command.");

    [RelayCommand]
    private void TestCustomerDisplay()
    {
        FillScreens(SelectedDisplayScreen.Value);
        DisplayTestResult = _customerDisplay.Test(SelectedDisplayScreen.Value, BusinessName);
    }

    private void FillScreens(string? selected)
    {
        DisplayScreens.Clear();
        DisplayScreens.Add(new Choice<string?>(null, FirstOtherScreen));
        foreach (var screen in Screens.All().Where(s => !s.IsPrimary))
        {
            DisplayScreens.Add(new Choice<string?>(screen.DeviceName, screen.Text));
        }

        if (selected is not null && !DisplayScreens.Any(s => string.Equals(s.Value, selected, StringComparison.OrdinalIgnoreCase)))
        {
            DisplayScreens.Add(new Choice<string?>(selected, "A screen that is not connected now"));
        }

        SelectedDisplayScreen = DisplayScreens.FirstOrDefault(s => string.Equals(s.Value, selected, StringComparison.OrdinalIgnoreCase)) ?? DisplayScreens[0];
    }

    [RelayCommand]
    private void OpenDataFolder() => DialogService.OpenFolder(_paths.DataRoot);

    private void Show(BusinessDetails details)
    {
        _saved = null; // no "unsaved" flicker while the fields are filled
        BusinessName = details.BusinessName;
        BranchName = details.BranchName;
        Address = details.Address;
        Phone = details.Phone;
        WhatsApp = details.WhatsApp;
        Email = details.Email;
        SelectedTaxStatus = Choices.Find(TaxStatuses, details.TaxStatus);
        TaxNumber = details.TaxNumber;
        SalesTaxNumber = details.SalesTaxNumber;
        ExchangePolicy = details.ExchangePolicy;
        ReceiptFooter = details.ReceiptFooter;
        SelectedFinancialYear = Choices.Find(FinancialYears, details.FinancialYearStartMonth);
        InvoicePrefix = details.InvoicePrefix;
        _saved = CurrentDetails();
        ClearErrors();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(HasUnsavedDetails));
    }

    private void ShowHardware(HardwareSettings hardware)
    {
        _savedHardware = null;
        SelectedReceiptPrinter = Printers.FirstOrDefault(p => string.Equals(p.Value, hardware.ReceiptPrinter, StringComparison.OrdinalIgnoreCase)) ?? Printers[0];
        SelectedLabelPrinter = Printers.FirstOrDefault(p => string.Equals(p.Value, hardware.LabelPrinter, StringComparison.OrdinalIgnoreCase)) ?? Printers[0];
        UseReceiptPrinter = SelectedReceiptPrinter.Value is not null;
        UseLabelPrinter = SelectedLabelPrinter.Value is not null;
        BarcodeScanner = hardware.BarcodeScanner;
        CashDrawer = hardware.CashDrawer && HasReceiptPrinter;
        SelectedDrawerCommand = Choices.Find(DrawerCommands, hardware.DrawerCommand);
        CustomerDisplayOn = hardware.CustomerDisplay;
        FillScreens(hardware.CustomerDisplayScreen);
        _savedHardware = CurrentHardware();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(HasUnsavedHardware));
    }

    private void FillPrinters(IReadOnlyList<InstalledPrinter> installed, params string?[] saved)
    {
        var receipt = SelectedReceiptPrinter.Value;
        var label = SelectedLabelPrinter.Value;
        var document = SelectedDocumentPrinter?.Value;
        Printers.Clear();
        foreach (var choice in Choices.Printers(installed, saved))
        {
            Printers.Add(choice);
        }

        SelectedReceiptPrinter = Printers.FirstOrDefault(p => p.Value == receipt) ?? Printers[0];
        SelectedLabelPrinter = Printers.FirstOrDefault(p => p.Value == label) ?? Printers[0];
        SelectedDocumentPrinter = Printers.FirstOrDefault(p => p.Value == document) ?? Printers[0];
    }

    private BusinessDetails CurrentDetails() => new(
        BusinessName.Trim(), BranchName.Trim(), Address.Trim(), Normalize(Phone), Normalize(WhatsApp), Normalize(Email), SelectedTaxStatus.Value,
        NeedsNtn ? Normalize(TaxNumber) : null, NeedsStrn ? Normalize(SalesTaxNumber) : null, Normalize(ExchangePolicy), Normalize(ReceiptFooter),
        SelectedFinancialYear.Value, InvoicePrefix.Trim().ToUpperInvariant());

    private HardwareSettings CurrentHardware() =>
        new(UseReceiptPrinter ? SelectedReceiptPrinter?.Value : null, UseLabelPrinter ? SelectedLabelPrinter?.Value : null, BarcodeScanner, CashDrawer && HasReceiptPrinter)
        {
            DrawerCommand = SelectedDrawerCommand.Value,
            CustomerDisplay = CustomerDisplayOn,
            CustomerDisplayScreen = SelectedDisplayScreen.Value,
        };

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

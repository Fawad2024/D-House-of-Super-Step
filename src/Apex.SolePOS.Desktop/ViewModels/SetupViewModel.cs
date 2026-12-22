using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Hardware.Printing;
using Apex.SolePOS.Infrastructure.Environment;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed partial class WizardStepItem(int index, string title) : ObservableObject
{
    public int Index { get; } = index;
    public int Number => Index + 1;
    public string Title { get; } = title;

    [ObservableProperty] private bool _isCurrent;
    [ObservableProperty] private bool _isDone;
}

/// <summary>
/// First-run setup wizard in 8 steps: welcome, installation mode, business information, administrator account,
/// opening business setup, devices, backup and completion. Each step is checked before moving on; nothing is saved
/// until "Finish setup", which saves everything in one transaction and then shows the owner recovery key once.
/// </summary>
public sealed partial class SetupViewModel : ViewModelBase
{
    public const int WelcomeStep = 0;
    public const int ModeStep = 1;
    public const int BusinessStep = 2;
    public const int AdministratorStep = 3;
    public const int OpeningStep = 4;
    public const int HardwareStep = 5;
    public const int BackupStep = 6;
    public const int FinishStep = 7;

    private readonly ISetupService _setupService;
    private readonly WindowsPrinterCatalog _printerCatalog;
    private readonly DeviceTester _deviceTester;
    private readonly DialogService _dialogs;
    private readonly AppPaths _paths;
    private bool _printersLoaded;
    private readonly DesktopDeployment _deployment;

    public SetupViewModel(ISetupService setupService, WindowsPrinterCatalog printerCatalog, DeviceTester deviceTester, DialogService dialogs,
        AppPaths paths, BrandingOptions branding, DisplayTimeZone displayTimeZone, DesktopDeployment deployment)
    {
        _deployment = deployment;
        _setupService = setupService;
        _printerCatalog = printerCatalog;
        _deviceTester = deviceTester;
        _dialogs = dialogs;
        _paths = paths;
        ApplicationName = branding.ApplicationName;
        _businessName = string.IsNullOrWhiteSpace(branding.DefaultBusinessName) ? "D House of Super Steps" : branding.DefaultBusinessName;
        _address = string.IsNullOrWhiteSpace(branding.DefaultBusinessAddress) ? "BA Mall, Airport Road, Quetta" : branding.DefaultBusinessAddress;
        TimeZoneText = $"{displayTimeZone.TimeZone.Id} — {displayTimeZone.TimeZone.StandardName}";
        _backupFolder = paths.BackupsDirectory;
        _selectedTaxStatus = TaxStatuses[0];
        _selectedFinancialYear = Choices.Find(FinancialYears, BusinessProfile.DefaultFinancialYearStartMonth);
        _selectedBackupTime = Choices.Find(BackupTimes, BackupSettings.DefaultTime);
        _selectedRetention = Choices.Find(RetentionChoices, BackupSettings.DefaultRetentionCount);
        _selectedReceiptPrinter = Printers[0];
        _selectedLabelPrinter = Printers[0];
        UpdateSteps();
    }

    public event EventHandler? Completed;

    /// <summary>The person wants this computer to be a counter of the shop server instead (the connection window).</summary>
    public event EventHandler? ConnectionRequested;

    /// <summary>Network mode: the shop is set up on the server this computer is connected to.</summary>
    public bool IsNetworkSetup => _deployment.IsNetwork;
    public bool IsStandaloneSetup => !IsNetworkSetup;
    public string ServerText => $"This computer is connected to the shop server at {_deployment.Settings.ServerAddress}. The shop is set up on the server, " +
        "and every counter connected to it shares the same stock and accounts. After setup, this computer becomes Counter 1.";
    public string WelcomeDataText => IsNetworkSetup
        ? "The shop's data is kept on the shop server. This computer keeps no database of its own."
        : "All data stays on this computer. The system works without internet.";

    [RelayCommand]
    private void OpenConnection() => ConnectionRequested?.Invoke(this, EventArgs.Empty);

    public string ApplicationName { get; }
    public string EngineText => $"{ProductInfo.EngineName} {ProductInfo.Version}";
    public string DeveloperName => ProductInfo.DeveloperName;
    public string DeveloperWhatsApp => ProductInfo.DeveloperWhatsApp;
    public string CurrencyText => $"{Domain.Common.Money.CurrencyCode} — Pakistani Rupee";
    public string TimeZoneText { get; }
    public string PasswordRequirements => PasswordPolicy.Requirements;

    public IReadOnlyList<Choice<TaxRegistrationStatus>> TaxStatuses => Choices.TaxStatuses;
    public IReadOnlyList<Choice<int>> FinancialYears => Choices.FinancialYears;
    public IReadOnlyList<Choice<TimeOnly>> BackupTimes => Choices.BackupTimes;
    public IReadOnlyList<Choice<int>> RetentionChoices => Choices.BackupRetention;
    public ObservableCollection<Choice<string?>> Printers { get; } = [new(null, "None")];

    public ObservableCollection<WizardStepItem> Steps { get; } =
    [
        new(WelcomeStep, "Welcome"),
        new(ModeStep, "Installation"),
        new(BusinessStep, "Business"),
        new(AdministratorStep, "Administrator"),
        new(OpeningStep, "Opening setup"),
        new(HardwareStep, "Devices"),
        new(BackupStep, "Backup"),
        new(FinishStep, "Finish"),
    ];

    // ---------- Navigation ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcomeStep), nameof(IsModeStep), nameof(IsBusinessStep), nameof(IsAdministratorStep),
        nameof(IsOpeningStep), nameof(IsHardwareStep), nameof(IsBackupStep), nameof(IsFinishStep), nameof(CanGoBack), nameof(PrimaryText),
        nameof(StepCaption))]
    private int _stepIndex;

    public bool IsWelcomeStep => StepIndex == WelcomeStep;
    public bool IsModeStep => StepIndex == ModeStep;
    public bool IsBusinessStep => StepIndex == BusinessStep;
    public bool IsAdministratorStep => StepIndex == AdministratorStep;
    public bool IsOpeningStep => StepIndex == OpeningStep;
    public bool IsHardwareStep => StepIndex == HardwareStep;
    public bool IsBackupStep => StepIndex == BackupStep;
    public bool IsFinishStep => StepIndex == FinishStep;
    public bool CanGoBack => StepIndex > WelcomeStep && !IsSaved;
    public string StepCaption => $"Step {StepIndex + 1} of {Steps.Count}";

    public string PrimaryText => StepIndex switch
    {
        WelcomeStep => "Get started",
        FinishStep when IsSaved => "Open sign-in",
        FinishStep => "Finish setup",
        _ => "Next",
    };

    /// <summary>True when closing the window would lose something: typed details, or a recovery key not yet confirmed.</summary>
    public bool HasUnsavedChanges => IsSaved ? !RecoveryKeyConfirmed : StepIndex > WelcomeStep;

    // ---------- Step 3: business information ----------

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter the business name.")]
    [MaxLength(BusinessProfile.NameMaxLength, ErrorMessage = "Use at most 150 characters.")]
    private string _businessName;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter the shop's address.")]
    [MaxLength(BusinessProfile.AddressMaxLength, ErrorMessage = "Use at most 300 characters.")]
    private string _address;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.Phone))]
    private string? _shopPhone;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.WhatsApp))]
    private string? _shopWhatsApp;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.Email))]
    private string? _shopEmail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsNtn), nameof(NeedsStrn))]
    private Choice<TaxRegistrationStatus> _selectedTaxStatus;

    public bool NeedsNtn => SelectedTaxStatus.Value != TaxRegistrationStatus.NotRegistered;
    public bool NeedsStrn => SelectedTaxStatus.Value == TaxRegistrationStatus.SalesTax;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SetupViewModel), nameof(ValidateNtn))]
    private string? _taxNumber;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SetupViewModel), nameof(ValidateStrn))]
    private string? _salesTaxNumber;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [MaxLength(BusinessProfile.ExchangePolicyMaxLength, ErrorMessage = "Use at most 500 characters.")]
    private string? _exchangePolicy;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [MaxLength(BusinessProfile.ReceiptFooterMaxLength, ErrorMessage = "Use at most 500 characters.")]
    private string? _receiptFooter = "Thank you for shopping with us!";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomLogo), nameof(LogoText))]
    private byte[]? _logoData;

    [ObservableProperty] private ImageSource? _customLogoPreview;

    public bool HasCustomLogo => LogoData is not null;
    public string LogoText => HasCustomLogo ? "Your own logo" : "The official D House of Super Steps logo";

    partial void OnSelectedTaxStatusChanged(Choice<TaxRegistrationStatus> value)
    {
        if (HasErrors)
        {
            ValidateProperty(TaxNumber, nameof(TaxNumber));
            ValidateProperty(SalesTaxNumber, nameof(SalesTaxNumber));
        }
    }

    public static ValidationResult? ValidateNtn(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (SetupViewModel)context.ObjectInstance;
        if (vm.NeedsNtn && string.IsNullOrWhiteSpace(value))
        {
            return new ValidationResult("Enter the NTN, or choose 'Not registered for tax'.");
        }

        return value?.Trim().Length > BusinessProfile.TaxNumberMaxLength ? new ValidationResult("Use at most 50 characters.") : ValidationResult.Success;
    }

    public static ValidationResult? ValidateStrn(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (SetupViewModel)context.ObjectInstance;
        if (vm.NeedsStrn && string.IsNullOrWhiteSpace(value))
        {
            return new ValidationResult("Enter the sales tax registration number (STRN).");
        }

        return value?.Trim().Length > BusinessProfile.TaxNumberMaxLength ? new ValidationResult("Use at most 50 characters.") : ValidationResult.Success;
    }

    [RelayCommand]
    private void ChooseLogo()
    {
        var file = _dialogs.PickImageFile("Choose the business logo");
        if (file is null)
        {
            return;
        }

        ErrorMessage = null;
        byte[] data;
        try
        {
            if (new FileInfo(file).Length > BusinessLogo.MaxBytes)
            {
                ErrorMessage = "This image is larger than 2 MB. Choose a smaller PNG or JPEG file.";
                return;
            }

            data = File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = "The image could not be opened. Choose another file.";
            return;
        }

        var preview = BusinessLogo.DetectContentType(data) is null ? null : LogoResources.TryLoad(data);
        if (preview is null)
        {
            ErrorMessage = "This file is not a PNG or JPEG image. Choose another file.";
            return;
        }

        LogoData = data;
        CustomLogoPreview = preview;
    }

    [RelayCommand]
    private void UseOfficialLogo()
    {
        LogoData = null;
        CustomLogoPreview = null;
    }

    // ---------- Step 4: administrator ----------

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter the owner's full name.")]
    [MaxLength(User.DisplayNameMaxLength, ErrorMessage = "Use at most 100 characters.")]
    private string _ownerName = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(FieldRules), nameof(FieldRules.Username))]
    private string _adminUsername = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SetupViewModel), nameof(ValidatePassword))]
    private string _password = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SetupViewModel), nameof(ValidateConfirmPassword))]
    private string _confirmPassword = string.Empty;

    public static ValidationResult? ValidatePassword(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (SetupViewModel)context.ObjectInstance;
        return PasswordPolicy.Check(value, vm.AdminUsername) is { } error ? new ValidationResult(error) : ValidationResult.Success;
    }

    public static ValidationResult? ValidateConfirmPassword(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (SetupViewModel)context.ObjectInstance;
        return value == vm.Password ? ValidationResult.Success : new ValidationResult("The two passwords are not the same.");
    }

    partial void OnPasswordChanged(string value)
    {
        if (!string.IsNullOrEmpty(ConfirmPassword))
        {
            ValidateProperty(ConfirmPassword, nameof(ConfirmPassword));
        }
    }

    partial void OnAdminUsernameChanged(string value)
    {
        if (!string.IsNullOrEmpty(Password))
        {
            ValidateProperty(Password, nameof(Password));
        }
    }

    // ---------- Step 5: opening business setup ----------

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter a name for this shop location, for example Main Branch.")]
    [MaxLength(BusinessProfile.BranchNameMaxLength, ErrorMessage = "Use at most 100 characters.")]
    private string _branchName = BusinessProfile.DefaultBranchName;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter a name for the stock location, for example Main Store.")]
    [MaxLength(Warehouse.NameMaxLength, ErrorMessage = "Use at most 100 characters.")]
    private string _warehouseName = Warehouse.DefaultName;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(AmountText), nameof(AmountText.Validate))]
    private string _openingCash = "0";

    [ObservableProperty] private bool _addBankAccount;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SetupViewModel), nameof(ValidateBankField))]
    private string? _bankName;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SetupViewModel), nameof(ValidateBankField))]
    private string? _accountTitle;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SetupViewModel), nameof(ValidateBankField))]
    private string? _accountNumber;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(AmountText), nameof(AmountText.Validate))]
    private string _bankOpeningBalance = "0";

    [ObservableProperty] private Choice<int> _selectedFinancialYear;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(InvoicePrefixPreview))]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.InvoicePrefix))]
    private string _invoicePrefix = BusinessProfile.DefaultInvoicePrefix;

    public string InvoicePrefixPreview => $"Invoice numbers will start with {InvoicePrefix?.Trim().ToUpperInvariant()}";

    public static ValidationResult? ValidateBankField(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (SetupViewModel)context.ObjectInstance;
        if (!vm.AddBankAccount)
        {
            return ValidationResult.Success;
        }

        return context.MemberName switch
        {
            nameof(BankName) when string.IsNullOrWhiteSpace(value) => new ValidationResult("Enter the bank's name."),
            nameof(BankName) when value!.Trim().Length > BankAccount.BankNameMaxLength => new ValidationResult("Use at most 100 characters."),
            nameof(AccountTitle) when string.IsNullOrWhiteSpace(value) => new ValidationResult("Enter the account title (the name on the account)."),
            nameof(AccountTitle) when value!.Trim().Length > BankAccount.AccountTitleMaxLength => new ValidationResult("Use at most 150 characters."),
            nameof(AccountNumber) when string.IsNullOrWhiteSpace(value) => new ValidationResult("Enter the account number or IBAN."),
            nameof(AccountNumber) when value!.Replace(" ", string.Empty, StringComparison.Ordinal).Length > BankAccount.AccountNumberMaxLength
                => new ValidationResult("An account number or IBAN has at most 34 characters."),
            _ => ValidationResult.Success,
        };
    }

    partial void OnAddBankAccountChanged(bool value)
    {
        if (!value)
        {
            ClearErrors(nameof(BankName));
            ClearErrors(nameof(AccountTitle));
            ClearErrors(nameof(AccountNumber));
            ClearErrors(nameof(BankOpeningBalance));
        }
    }

    // ---------- Step 6: devices ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetUpDevices))]
    private bool _skipHardware;

    public bool SetUpDevices
    {
        get => !SkipHardware;
        set => SkipHardware = !value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReceiptPrinter))]
    [NotifyCanExecuteChangedFor(nameof(PrintReceiptTestCommand), nameof(OpenDrawerTestCommand))]
    private Choice<string?> _selectedReceiptPrinter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLabelPrinter))]
    [NotifyCanExecuteChangedFor(nameof(PrintLabelTestCommand))]
    private Choice<string?> _selectedLabelPrinter;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenDrawerTestCommand))]
    private bool _cashDrawer;

    [ObservableProperty] private bool _barcodeScanner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScannerTestResult))]
    private string? _scannerTestText;

    [ObservableProperty] private string? _deviceMessage;

    public bool HasReceiptPrinter => SelectedReceiptPrinter.Value is not null;
    public bool HasLabelPrinter => SelectedLabelPrinter.Value is not null;
    public bool NoPrintersFound => _printersLoaded && Printers.Count == 1;

    public string? ScannerTestResult => string.IsNullOrWhiteSpace(ScannerTestText)
        ? null
        : $"The scanner works: it read \"{ScannerTestText.Trim()}\" ({ScannerTestText.Trim().Length} characters).";

    partial void OnSelectedReceiptPrinterChanged(Choice<string?> value)
    {
        if (value.Value is null)
        {
            CashDrawer = false;
        }
    }

    private async Task LoadPrintersAsync()
    {
        if (_printersLoaded)
        {
            return;
        }

        var installed = await Task.Run(_printerCatalog.GetInstalledPrinters);
        var receipt = SelectedReceiptPrinter.Value;
        var label = SelectedLabelPrinter.Value;
        Printers.Clear();
        foreach (var choice in Choices.Printers(installed, receipt, label))
        {
            Printers.Add(choice);
        }

        SelectedReceiptPrinter = Printers.First(p => p.Value == receipt);
        SelectedLabelPrinter = Printers.First(p => p.Value == label);
        _printersLoaded = true;
        OnPropertyChanged(nameof(NoPrintersFound));
    }

    [RelayCommand(CanExecute = nameof(HasReceiptPrinter))]
    private Task PrintReceiptTestAsync() => TestDeviceAsync(
        () => _deviceTester.PrintTestPage(SelectedReceiptPrinter.Value!, BusinessName, narrow: true),
        "Test page sent to the receipt printer. Check that it printed clearly.");

    [RelayCommand(CanExecute = nameof(HasLabelPrinter))]
    private Task PrintLabelTestAsync() => TestDeviceAsync(
        () => _deviceTester.PrintTestPage(SelectedLabelPrinter.Value!, BusinessName, narrow: true),
        "Test page sent to the label printer.");

    private bool CanOpenDrawer() => HasReceiptPrinter && CashDrawer;

    [RelayCommand(CanExecute = nameof(CanOpenDrawer))]
    private Task OpenDrawerTestAsync() => TestDeviceAsync(
        () => DeviceTester.OpenCashDrawer(SelectedReceiptPrinter.Value!),
        "Open command sent. If the drawer did not open, check its cable to the receipt printer.");

    private async Task TestDeviceAsync(Action test, string success)
    {
        DeviceMessage = null;
        if (await RunAsync(() => { test(); return Task.CompletedTask; }))
        {
            DeviceMessage = success;
        }
    }

    // ---------- Step 7: backup ----------

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [NotifyPropertyChangedFor(nameof(BackupOnDatabaseDrive))]
    [CustomValidation(typeof(ContactRules), nameof(ContactRules.BackupFolder))]
    private string _backupFolder;

    [ObservableProperty] private bool _automaticBackup = true;
    [ObservableProperty] private Choice<TimeOnly> _selectedBackupTime;
    [ObservableProperty] private Choice<int> _selectedRetention;

    /// <summary>A backup on the same drive as the database is lost together with it if the drive fails.</summary>
    public bool BackupOnDatabaseDrive =>
        IsStandaloneSetup && Path.IsPathFullyQualified(BackupFolder) &&
        string.Equals(Path.GetPathRoot(BackupFolder), Path.GetPathRoot(_paths.DatabaseFile), StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void BrowseBackupFolder()
    {
        if (_dialogs.PickFolder("Choose where backups are saved", BackupFolder) is { } folder)
        {
            BackupFolder = folder;
        }
    }

    // ---------- Step 8: completion ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack), nameof(PrimaryText), nameof(HasUnsavedChanges))]
    private bool _isSaved;

    [ObservableProperty] private string? _recoveryKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private bool _recoveryKeyConfirmed;

    public string HardwareSummary => SkipHardware
        ? "Skipped. You can set up devices later in Settings."
        : string.Join(Environment.NewLine, new[]
        {
            $"Receipt printer: {SelectedReceiptPrinter.Text}",
            $"Label printer: {SelectedLabelPrinter.Text}",
            $"Barcode scanner: {(BarcodeScanner ? "yes" : "no")}",
            $"Cash drawer: {(CashDrawer ? "yes" : "no")}",
        });

    public string BackupSummary => (AutomaticBackup
            ? $"Every day at {SelectedBackupTime.Text}, {SelectedRetention.Text.ToLowerInvariant()}."
            : "Automatic backups are off. Make backups yourself from the Backup page.")
        + Environment.NewLine + $"Folder: {BackupFolder}";

    public string OpeningSummary
    {
        get
        {
            var cash = AmountText.ParseOrZero(OpeningCash);
            var text = $"Branch: {BranchName}{Environment.NewLine}Stock location: {WarehouseName}{Environment.NewLine}Opening cash: PKR {AmountText.Format(cash)}";
            if (AddBankAccount)
            {
                var bank = AmountText.ParseOrZero(BankOpeningBalance);
                text += $"{Environment.NewLine}Bank: {BankName}, {AccountTitle} — opening balance PKR {AmountText.Format(bank)}";
            }

            return text + $"{Environment.NewLine}Financial year: {SelectedFinancialYear.Text}{Environment.NewLine}{InvoicePrefixPreview}";
        }
    }

    partial void OnStepIndexChanged(int value)
    {
        UpdateSteps();
        if (value == HardwareStep)
        {
            _ = RunAsync(LoadPrintersAsync);
        }

        if (value == FinishStep)
        {
            OnPropertyChanged(nameof(HardwareSummary));
            OnPropertyChanged(nameof(BackupSummary));
            OnPropertyChanged(nameof(OpeningSummary));
        }
    }

    private bool CanGoNext() => !IsSaved || RecoveryKeyConfirmed;

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        DeviceMessage = null;
        if (!ValidateStep(StepIndex))
        {
            return;
        }

        if (StepIndex == FinishStep)
        {
            if (IsSaved)
            {
                RecoveryKey = null;
                Completed?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                await FinishAsync();
            }

            return;
        }

        ErrorMessage = null;
        StepIndex++;
    }

    [RelayCommand]
    private void Back()
    {
        if (CanGoBack)
        {
            ErrorMessage = null;
            DeviceMessage = null;
            StepIndex--;
        }
    }

    /// <summary>Jumps back to an earlier step from the completion page ("Change").</summary>
    [RelayCommand]
    private void GoToStep(string step)
    {
        var index = int.Parse(step, System.Globalization.CultureInfo.InvariantCulture);
        if (index < StepIndex && !IsSaved)
        {
            ErrorMessage = null;
            StepIndex = index;
        }
    }

    private bool ValidateStep(int step) => step switch
    {
        BusinessStep => ValidateFields(nameof(BusinessName), nameof(Address), nameof(ShopPhone), nameof(ShopWhatsApp), nameof(ShopEmail),
            nameof(TaxNumber), nameof(SalesTaxNumber), nameof(ExchangePolicy), nameof(ReceiptFooter)),
        AdministratorStep => ValidateFields(nameof(OwnerName), nameof(AdminUsername), nameof(Password), nameof(ConfirmPassword)),
        OpeningStep => AddBankAccount
            ? ValidateFields(nameof(BranchName), nameof(WarehouseName), nameof(OpeningCash), nameof(InvoicePrefix), nameof(BankName),
                nameof(AccountTitle), nameof(AccountNumber), nameof(BankOpeningBalance))
            : ValidateFields(nameof(BranchName), nameof(WarehouseName), nameof(OpeningCash), nameof(InvoicePrefix)),
        BackupStep => ValidateFields(nameof(BackupFolder)),
        _ => true,
    };

    /// <summary>The request built from everything entered (also used by tests of the wizard's mapping).</summary>
    public SetupRequest BuildRequest()
    {
        var cash = AmountText.ParseOrZero(OpeningCash);
        var bankBalance = AmountText.ParseOrZero(BankOpeningBalance);
        var details = new BusinessDetails(
            BusinessName, BranchName, Address, ShopPhone, ShopWhatsApp, ShopEmail, SelectedTaxStatus.Value,
            NeedsNtn ? TaxNumber : null, NeedsStrn ? SalesTaxNumber : null, ExchangePolicy, ReceiptFooter,
            SelectedFinancialYear.Value, InvoicePrefix);
        var bank = AddBankAccount ? new BankAccountSetup(BankName ?? string.Empty, AccountTitle ?? string.Empty, AccountNumber ?? string.Empty, bankBalance) : null;
        var hardware = SkipHardware
            ? HardwareSettings.None
            : new HardwareSettings(SelectedReceiptPrinter.Value, SelectedLabelPrinter.Value, BarcodeScanner, CashDrawer && HasReceiptPrinter);
        var backup = new BackupSettings(BackupFolder.Trim(), AutomaticBackup ? BackupSchedule.Daily : BackupSchedule.Off,
            SelectedBackupTime.Value, SelectedRetention.Value);
        return new SetupRequest(IsNetworkSetup ? InstallationMode.NetworkServer : InstallationMode.Standalone, details, LogoData,
            new AdministratorAccount(OwnerName, AdminUsername, Password, ConfirmPassword),
            new OpeningSetup(WarehouseName, cash, bank), hardware, backup);
    }

    private async Task FinishAsync()
    {
        // Check every step again: a field may have been changed after its step was passed.
        foreach (var step in new[] { BusinessStep, AdministratorStep, OpeningStep, BackupStep })
        {
            if (!ValidateStep(step))
            {
                StepIndex = step;
                return;
            }
        }

        SetupResult? result = null;
        var request = BuildRequest();
        var ok = await RunAsync(async () =>
        {
            SetupService.Validate(request);
            result = await _setupService.CompleteSetupAsync(request);
        });
        if (!ok || result is null)
        {
            return;
        }

        Password = string.Empty;
        ConfirmPassword = string.Empty;
        ResetValidation();
        LogoResources.Apply(LogoData);
        RecoveryKey = result.RecoveryKey;
        IsSaved = true;
        NextCommand.NotifyCanExecuteChanged();
    }

    private void UpdateSteps()
    {
        foreach (var step in Steps)
        {
            step.IsCurrent = step.Index == StepIndex;
            step.IsDone = step.Index < StepIndex;
        }
    }
}

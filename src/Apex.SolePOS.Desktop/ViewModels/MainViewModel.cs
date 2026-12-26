using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Desktop.Controls;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>One entry of the sidebar menu.</summary>
public sealed class NavItemViewModel(NavigationEntry entry, int? number)
{
    public NavigationEntry Entry { get; } = entry;
    public string Key => Entry.Key;
    public string Title { get; } = UiLanguage.Current.T(entry.Title);
    public string Glyph { get; } = Icons.ForModule(entry.Key);
    public bool IsAvailable => Entry.IsAvailable;
    public int? Number { get; } = number;
    public string? Shortcut => Number is { } n ? $"Ctrl+{n}" : null;

    public string ToolTipText => !IsAvailable
        ? $"{Entry.Description}. This module is planned and arrives in a future update."
        : Shortcut is null ? Entry.Description : $"{Entry.Description}  ({Shortcut})";

    public string AutomationName => IsAvailable ? Title : $"{Title}, coming soon";
}

public sealed partial class MainViewModel : ViewModelBase, IDisposable, IRecipient<BusinessProfileChangedMessage>, IRecipient<UpdateAvailableMessage>
{
    public const string ChangePasswordKey = "change-password";

    /// <summary>The page shown for each module that exists today.</summary>
    private static readonly IReadOnlyDictionary<string, Type> PageTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        [ModuleKeys.Dashboard] = typeof(DashboardViewModel),
        [ModuleKeys.PointOfSale] = typeof(PointOfSaleViewModel),
        [ModuleKeys.SalesHistory] = typeof(SalesHistoryViewModel),
        [ModuleKeys.Returns] = typeof(ReturnsViewModel),
        [ModuleKeys.Cash] = typeof(CashViewModel),
        [ModuleKeys.Customers] = typeof(CustomersViewModel),
        [ModuleKeys.Promotions] = typeof(PromotionsViewModel),
        [ModuleKeys.Employees] = typeof(EmployeesViewModel),
        [ModuleKeys.Expenses] = typeof(ExpensesViewModel),
        [ModuleKeys.Accounts] = typeof(AccountsViewModel),
        [ModuleKeys.Users] = typeof(UsersViewModel),
        [ModuleKeys.Products] = typeof(ProductsViewModel),
        [ModuleKeys.CategoriesAndBrands] = typeof(CategoriesViewModel),
        [ModuleKeys.Inventory] = typeof(StockViewModel),
        [ModuleKeys.StockAdjustments] = typeof(StockAdjustmentsViewModel),
        [ModuleKeys.StockTransfers] = typeof(StockTransfersViewModel),
        [ModuleKeys.StockCounts] = typeof(StockCountsViewModel),
        [ModuleKeys.Barcodes] = typeof(LabelsViewModel),
        [ModuleKeys.Tax] = typeof(TaxViewModel),
        [ModuleKeys.Purchases] = typeof(PurchasesViewModel),
        [ModuleKeys.Suppliers] = typeof(SuppliersViewModel),
        [ModuleKeys.Reports] = typeof(ReportsViewModel),
        [ModuleKeys.AuditLogs] = typeof(AuditLogViewModel),
        [ModuleKeys.Counters] = typeof(CountersViewModel),
        [ModuleKeys.Backup] = typeof(BackupViewModel),
        [ModuleKeys.Settings] = typeof(SettingsViewModel),
        [ModuleKeys.Help] = typeof(HelpViewModel),
        [ChangePasswordKey] = typeof(ChangePasswordViewModel),
    };

    private readonly IServiceProvider _services;
    private readonly CurrentSession _session;
    private readonly IAuthenticationService _authenticationService;
    private readonly IUserPreferencesService _preferencesService;
    private readonly IBusinessProfileService _businessProfileService;
    private readonly ThemeService _themes;
    private readonly DialogService _dialogs;
    private readonly ShellNavigator _navigator;
    private readonly ISystemSettingsService _settingsService;
    private readonly TimeProvider _clock;
    private readonly DispatcherTimer _securityTimer;
    private readonly Dictionary<string, PageViewModel> _pages = new(StringComparer.Ordinal);
    private TimeSpan _autoLockAfter = TimeSpan.FromMinutes(SecurityPolicy.DefaultAutoLockMinutes);
    private DateTimeOffset _lastInput;
    private DateTimeOffset _lastSessionCheck;
    private bool _checkingSession;
    private readonly UiLanguage _language;
    private readonly Application.Licensing.ILicenseService _licenses;
    private string? _currentKey;
    private bool _syncingSelection;
    private bool _disposed;

    public MainViewModel(IServiceProvider services, CurrentSession session, IAuthenticationService authenticationService,
        IUserPreferencesService preferencesService, IBusinessProfileService businessProfileService, ThemeService themes,
        DialogService dialogs, ShellNavigator navigator, StatusBarViewModel statusBar, BrandingOptions branding,
        ISystemSettingsService settingsService, TimeProvider clock, UiLanguage language, Application.Licensing.ILicenseService licenses)
    {
        _language = language;
        _licenses = licenses;
        HelpViewModel.LicenseInstalled += OnLicenseInstalled;
        _services = services;
        _settingsService = settingsService;
        _clock = clock;
        _lastInput = clock.GetUtcNow();
        _lastSessionCheck = _lastInput;
        _securityTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _securityTimer.Tick += OnSecurityTimerTick;
        _session = session;
        _authenticationService = authenticationService;
        _preferencesService = preferencesService;
        _businessProfileService = businessProfileService;
        _themes = themes;
        _dialogs = dialogs;
        _navigator = navigator;
        StatusBar = statusBar;
        ApplicationName = branding.ApplicationName;
        _businessName = branding.DefaultBusinessName;
        _navigator.NavigationRequested += OnNavigationRequested;
        WeakReferenceMessenger.Default.RegisterAll(this);
    }

    public event EventHandler? LoggedOut;

    /// <summary>Why the session ended when it was not the user's own choice (shown on the sign-in screen).</summary>
    public string? SignOutReason { get; private set; }

    /// <summary>How often the session is checked against the database (ended elsewhere, expired, access changed).</summary>
    public static readonly TimeSpan SessionCheckInterval = TimeSpan.FromSeconds(15);

    public string ApplicationName { get; }
    public string PoweredBy => $"Powered by {Application.Common.ProductInfo.EngineName}";
    public StatusBarViewModel StatusBar { get; }
    public ObservableCollection<NavItemViewModel> NavItems { get; } = [];

    [ObservableProperty] private string _businessName;
    [ObservableProperty] private string _branchName = string.Empty;
    [ObservableProperty] private string _userDisplayName = string.Empty;
    [ObservableProperty] private string _roleName = string.Empty;
    [ObservableProperty] private string _userInitials = string.Empty;
    [ObservableProperty] private bool _isNavigationEnabled = true;
    [ObservableProperty] private bool _isAccountMenuOpen;
    [ObservableProperty] private NavItemViewModel? _selectedNavItem;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle), nameof(PageSubtitle))]
    private PageViewModel? _currentPage;

    /// <summary>The page title in the language in use (Urdu titles keep the English subtitle).</summary>
    public string PageTitle => CurrentPage is { } page ? _language.T(page.Title) : string.Empty;

    public string PageSubtitle => CurrentPage?.Subtitle ?? string.Empty;

    /// <summary>Right to left when Urdu is on.</summary>
    public System.Windows.FlowDirection FlowDirection => _language.FlowDirection;

    public string SimpleText => _language.T("Simple");
    public string AdvancedText => _language.T("Advanced");

    /// <summary>Reads the language after sign-in or a change in Settings, and redraws the menu, titles and layout direction.</summary>
    public async Task ApplyLanguageAsync()
    {
        try
        {
            _language.Apply((await _settingsService.GetRegionalAsync()).Language);
        }
        catch (Application.Common.PermissionDeniedException)
        {
            return;
        }

        OnPropertyChanged(nameof(FlowDirection));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(SimpleText));
        OnPropertyChanged(nameof(AdvancedText));
        if (IsNavigationEnabled && _session.CurrentUser is not null && _currentKey != ChangePasswordKey)
        {
            BuildNavigation();
        }
    }

    // ---------- Screen lock ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnlocked))]
    private bool _isLocked;

    [ObservableProperty] private string _unlockSecret = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnlockPrompt), nameof(UnlockSwitchText))]
    private bool _unlockWithPin;

    [ObservableProperty] private string? _unlockError;
    [ObservableProperty] private bool _isUnlocking;

    public bool IsUnlocked => !IsLocked;
    public bool CanUnlockWithPin => _session.CurrentUser is { HasPin: true, CanUsePin: true };
    public string UnlockPrompt => UnlockWithPin ? "Enter your 6-digit PIN to continue." : "Enter your password to continue.";
    public string UnlockSwitchText => UnlockWithPin ? "Use my password instead" : "Use my PIN instead";
    public string LockedUserText => _session.CurrentUser is { } user ? $"Signed in as {user.DisplayName} ({user.Username})" : string.Empty;

    /// <summary>Asks the window to put the cursor in the unlock box.</summary>
    public event EventHandler? UnlockFocusRequested;

    /// <summary>Raised when F3 opened Products for a search; the window focuses the search box.</summary>
    public event EventHandler? SearchFocusRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSimpleMode), nameof(IsAdvancedMode))]
    private NavigationMode _mode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeGlyph), nameof(ThemeToolTip))]
    private bool _isDarkTheme;

    public bool CanSwitchMode => _session.CurrentUser?.CanUseAdvancedNavigation == true;

    public bool IsSimpleMode
    {
        get => Mode == NavigationMode.Simple;
        set
        {
            if (value && Mode != NavigationMode.Simple)
            {
                _ = SetModeAsync(NavigationMode.Simple);
            }
        }
    }

    public bool IsAdvancedMode
    {
        get => Mode == NavigationMode.Advanced;
        set
        {
            if (value && Mode != NavigationMode.Advanced)
            {
                _ = SetModeAsync(NavigationMode.Advanced);
            }
        }
    }

    public string ThemeGlyph => IsDarkTheme ? Icons.Sun : Icons.Moon;
    public string ThemeToolTip => IsDarkTheme ? "Switch to the light theme (Ctrl+Shift+T)" : "Switch to the dark theme (Ctrl+Shift+T)";

    public async Task InitializeAsync()
    {
        var user = _session.CurrentUser ?? throw new InvalidOperationException("No user is signed in.");
        UserDisplayName = user.DisplayName;
        RoleName = user.RoleName;
        UserInitials = Initials(user.DisplayName);
        Mode = user.EffectiveNavigationMode;
        IsDarkTheme = _themes.Current == UiTheme.Dark;
        OnPropertyChanged(nameof(CanSwitchMode));
        StatusBar.Start();
        await LoadBusinessAsync();
        await ApplyLanguageAsync();
        await LoadSecurityPolicyAsync();
        await LoadLicenseAsync();
        ShowUpdate(_services.GetRequiredService<UpdateCheckScheduler>().Available);
        _securityTimer.Start();

        if (user.MustChangePassword)
        {
            // A temporary password set by an administrator must be replaced before anything else.
            IsNavigationEnabled = false;
            NavItems.Clear();
            var page = _services.GetRequiredService<ChangePasswordViewModel>();
            page.PasswordChanged += OnForcedPasswordChanged;
            _currentKey = ChangePasswordKey;
            CurrentPage = page;
            return;
        }

        BuildNavigation();
        await OpenAsync(FirstPage());
    }

    public void Receive(BusinessProfileChangedMessage message)
    {
        _ = LoadBusinessAsync();
        _ = ApplyLanguageAsync();
    }

    /// <summary>
    /// Asks before discarding unsaved changes. Returns true when there are none or the user agrees to lose them.
    /// </summary>
    public bool ConfirmDiscardUnsavedChanges(string action)
    {
        var dirty = _pages.Values.Where(p => p.HasUnsavedChanges).Select(p => p.Title).ToList();
        return dirty.Count == 0 || _dialogs.Confirm(
            "Unsaved changes",
            $"Changes on {string.Join(", ", dirty)} have not been saved.\n\n{action} anyway? Those changes will be lost.",
            confirmText: $"{action} without saving",
            cancelText: "Keep editing",
            destructive: true);
    }

    partial void OnSelectedNavItemChanged(NavItemViewModel? value)
    {
        if (!_syncingSelection && value is { IsAvailable: true })
        {
            _ = OpenAsync(value.Key);
        }
    }

    /// <summary>Called by the window on every key press, click or mouse move: the screen locks after a quiet period.</summary>
    public void NoteUserActivity()
    {
        if (!IsLocked)
        {
            _lastInput = _clock.GetUtcNow();
        }
    }

    private async Task LoadSecurityPolicyAsync()
    {
        try
        {
            _autoLockAfter = (await _settingsService.GetSecurityPolicyAsync()).AutoLockAfter;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the security settings; using the defaults");
        }
    }

    private async void OnSecurityTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _session.CurrentUser is null)
        {
            return;
        }

        var now = _clock.GetUtcNow();
        if (!IsLocked && now - _lastInput >= _autoLockAfter)
        {
            await LockAsync(automatic: true);
        }

        if (!_checkingSession && now - _lastSessionCheck >= SessionCheckInterval)
        {
            _checkingSession = true;
            _lastSessionCheck = now;
            try
            {
                var check = await _authenticationService.CheckSessionAsync();
                if (!check.IsActive)
                {
                    await EndSessionAsync(check.Message);
                }
                else
                {
                    await LoadSecurityPolicyAsync(); // an administrator may have changed the lock time
                }
            }
            catch (Exception ex)
            {
                // A busy or unreachable database must not throw the user out; the next check tries again.
                Log.Warning(ex, "Checking the session failed");
            }
            finally
            {
                _checkingSession = false;
            }
        }
    }

    /// <summary>Locks the screen (Ctrl+L or the account menu). Unsaved drafts stay; typed passwords are cleared.</summary>
    [RelayCommand]
    private Task LockScreenAsync() => LockAsync(automatic: false);

    private async Task LockAsync(bool automatic)
    {
        if (IsLocked || _session.CurrentUser is null)
        {
            return;
        }

        IsAccountMenuOpen = false;
        CurrentPage?.OnNavigatedFrom();
        UnlockSecret = string.Empty;
        UnlockError = null;
        UnlockWithPin = false;
        OnPropertyChanged(nameof(CanUnlockWithPin));
        OnPropertyChanged(nameof(LockedUserText));
        IsLocked = true;
        UnlockFocusRequested?.Invoke(this, EventArgs.Empty);
        try
        {
            await _authenticationService.RecordScreenLockedAsync(automatic);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Recording the screen lock failed");
        }
    }

    [RelayCommand]
    private void ToggleUnlockMethod()
    {
        UnlockWithPin = !UnlockWithPin && CanUnlockWithPin;
        UnlockSecret = string.Empty;
        UnlockError = null;
        UnlockFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        if (string.IsNullOrEmpty(UnlockSecret))
        {
            UnlockError = UnlockWithPin ? "Enter your PIN." : "Enter your password.";
            return;
        }

        LoginResult result;
        IsUnlocking = true;
        try
        {
            result = await _authenticationService.UnlockScreenAsync(UnlockSecret, UnlockWithPin);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unlocking the screen failed");
            UnlockError = UserMessages.UnexpectedError;
            return;
        }
        finally
        {
            IsUnlocking = false;
            UnlockSecret = string.Empty;
        }

        switch (result.Status)
        {
            case LoginStatus.Success:
                if (result.User is not null)
                {
                    _session.SignIn(result.User);
                }

                UnlockError = null;
                IsLocked = false;
                _lastInput = _clock.GetUtcNow();
                break;
            case LoginStatus.SessionEnded:
            case LoginStatus.LockedOut:
            case LoginStatus.Inactive:
                await EndSessionAsync(result.Message);
                break;
            default:
                UnlockError = result.Message;
                UnlockFocusRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    /// <summary>Sign out from the lock screen (another person wants to use the till).</summary>
    [RelayCommand]
    private async Task SignOutFromLockAsync()
    {
        if (!_dialogs.Confirm("Sign out?",
                "Sign out and return to the sign-in screen? Anything not saved on the open pages is lost.",
                confirmText: "Sign out", cancelText: "Stay locked", destructive: true))
        {
            return;
        }

        await SignOutAsync();
    }

    /// <summary>The session ended without the user signing out: back to sign-in with the reason.</summary>
    private async Task EndSessionAsync(string? reason)
    {
        if (_disposed)
        {
            return;
        }

        SignOutReason = reason ?? "Your session has ended. Please sign in again.";
        Log.Information("Session ended: {Reason}", SignOutReason);
        await SignOutAsync();
    }

    [RelayCommand]
    private Task OpenModuleAsync(string key) => OpenAsync(key);

    /// <summary>Ctrl+1 … Ctrl+9: the n-th module of the menu that can be opened.</summary>
    [RelayCommand]
    private Task OpenByNumberAsync(string number)
    {
        var n = int.Parse(number, CultureInfo.InvariantCulture);
        return NavItems.FirstOrDefault(i => i.Number == n) is { } item ? OpenAsync(item.Key) : Task.CompletedTask;
    }

    [RelayCommand]
    private Task OpenHelpAsync() => OpenAsync(ModuleKeys.Help);

    [RelayCommand]
    private Task OpenLicenseAsync() => OpenHelpTabAsync(HelpViewModel.LicenseTab);

    [RelayCommand]
    private Task OpenUpdatesAsync() => OpenHelpTabAsync(HelpViewModel.UpdatesTab);

    private async Task OpenHelpTabAsync(int tab)
    {
        await OpenAsync(ModuleKeys.Help);
        if (CurrentPage is HelpViewModel help)
        {
            help.SelectedTab = tab;
        }
    }

    /// <summary>"A new version is available", for people who may install it (null: nothing to say).</summary>
    [ObservableProperty] private string? _updateBanner;

    /// <summary>The new version is downloaded and checked: "Update now" can be pressed.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(UpdateNowCommand))] private bool _isUpdateReady;

    public void Receive(UpdateAvailableMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ShowUpdate(message.Update);
    }

    private void ShowUpdate(PreparedUpdate? update)
    {
        var shown = update is not null && _session.HasPermission(Permissions.UpdatesManage);
        IsUpdateReady = shown && update!.Ready;
        UpdateBanner = !shown ? null
            : IsUpdateReady ? $"Version {update!.Offer.Manifest.Version} of the program is ready to install."
            : $"Version {update!.Offer.Manifest.Version} of the program is available.";
    }

    /// <summary>Installs the downloaded version: open work is asked about first, then the Updates page confirms and installs.</summary>
    [RelayCommand(CanExecute = nameof(IsUpdateReady))]
    private async Task UpdateNowAsync()
    {
        if (_services.GetRequiredService<UpdateCheckScheduler>().Available is not { Ready: true } update || !ConfirmDiscardUnsavedChanges("Update"))
        {
            return;
        }

        await OpenUpdatesAsync();
        if (CurrentPage is HelpViewModel { Updates: { } updates })
        {
            await updates.InstallReadyAsync(update.Offer);
        }
    }

    [RelayCommand]
    private void DismissUpdateBanner() => UpdateBanner = null;

    /// <summary>A licence reminder or the read-only notice (null: nothing to show, e.g. an authorised perpetual deployment).</summary>
    [ObservableProperty] private string? _licenseBanner;

    [ObservableProperty] private bool _licenseIsReadOnly;

    private void OnLicenseInstalled(object? sender, EventArgs e) => _ = LoadLicenseAsync();

    private async Task LoadLicenseAsync()
    {
        try
        {
            var status = await _licenses.GetStatusAsync();
            LicenseIsReadOnly = status.IsReadOnly;
            LicenseBanner = status.NeedsAttention ? $"{status.Title}: {status.Message}" : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The banner is a reminder; the rule itself is applied when saving. Never stop the shop over it.
            Serilog.Log.Warning(ex, "Could not read the licence state");
            LicenseBanner = null;
        }
    }

    /// <summary>F3: find an article from any page (opens Products with the search box ready).</summary>
    [RelayCommand]
    private async Task FindArticleAsync()
    {
        await OpenAsync(ModuleKeys.Products);
        if (CurrentPage is ProductsViewModel products)
        {
            products.ShowSearch();
            SearchFocusRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private Task OpenChangePasswordAsync() => OpenAsync(ChangePasswordKey);

    [RelayCommand]
    private Task RefreshPageAsync() => CurrentPage?.LoadAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task ToggleModeAsync() =>
        CanSwitchMode && IsNavigationEnabled
            ? SetModeAsync(Mode == NavigationMode.Advanced ? NavigationMode.Simple : NavigationMode.Advanced)
            : Task.CompletedTask;

    [RelayCommand]
    private Task ToggleThemeAsync() => SetThemeAsync(IsDarkTheme ? UiTheme.Light : UiTheme.Dark);

    [RelayCommand]
    private async Task LogoutAsync()
    {
        IsAccountMenuOpen = false;
        if (!ConfirmDiscardUnsavedChanges("Sign out"))
        {
            return;
        }

        await SignOutAsync();
    }

    /// <summary>
    /// Records the sign-out in the audit log and ends the session; returns to the sign-in screen unless the
    /// application is closing.
    /// </summary>
    public async Task SignOutAsync(bool returnToSignIn = true)
    {
        try
        {
            await _authenticationService.LogoutAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Recording sign-out failed");
        }

        Dispose();
        _session.SignOut();
        if (returnToSignIn)
        {
            LoggedOut?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task OpenAsync(string key)
    {
        IsAccountMenuOpen = false;
        var user = _session.CurrentUser;
        if (user is null || IsLocked || !IsNavigationEnabled || !PageTypes.ContainsKey(key))
        {
            return;
        }

        if (key != ChangePasswordKey && !NavigationCatalog.CanOpen(key, user.HasPermission))
        {
            ErrorMessage = "Your role does not include that part of the system. Ask an administrator if you need it.";
            return;
        }

        ErrorMessage = null;
        if (_currentKey != key)
        {
            if (CurrentPage is { } left)
            {
                left.OnNavigatedFrom();
                left.StatusMessage = null; // "Saved" is old news when the page is opened again
            }
        }

        if (!_pages.TryGetValue(key, out var page))
        {
            page = (PageViewModel)_services.GetRequiredService(PageTypes[key]);
            _pages[key] = page;
        }

        _currentKey = key;
        CurrentPage = page;
        SyncSelection();
        try
        {
            await page.LoadAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Opening {Page} failed", key);
            ErrorMessage = UserMessages.UnexpectedError;
        }
    }

    private void BuildNavigation()
    {
        var user = _session.CurrentUser;
        NavItems.Clear();
        if (user is null)
        {
            return;
        }

        var number = 0;
        foreach (var entry in NavigationCatalog.VisibleTo(Mode, user.HasPermission))
        {
            int? itemNumber = entry.IsAvailable && number < 9 ? ++number : null;
            NavItems.Add(new NavItemViewModel(entry, itemNumber));
        }

        SyncSelection();
    }

    private void SyncSelection()
    {
        _syncingSelection = true;
        try
        {
            SelectedNavItem = NavItems.FirstOrDefault(i => i.Key == _currentKey);
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private string FirstPage() =>
        NavItems.FirstOrDefault(i => i.IsAvailable)?.Key ?? ModuleKeys.Help;

    private async Task SetModeAsync(NavigationMode mode)
    {
        if (await RunAsync(async () => _session.SignIn(await _preferencesService.SaveAsync(_themes.Current, mode))))
        {
            Mode = _session.CurrentUser?.EffectiveNavigationMode ?? NavigationMode.Simple;
            BuildNavigation();
        }
        else
        {
            OnPropertyChanged(nameof(IsSimpleMode));
            OnPropertyChanged(nameof(IsAdvancedMode));
        }
    }

    private async Task SetThemeAsync(UiTheme theme)
    {
        _themes.Apply(theme);
        IsDarkTheme = theme == UiTheme.Dark;
        await RunAsync(async () => _session.SignIn(await _preferencesService.SaveAsync(theme, Mode)));
    }

    private async Task LoadBusinessAsync()
    {
        try
        {
            if (await _businessProfileService.GetAsync() is { } profile)
            {
                BusinessName = profile.BusinessName;
                BranchName = profile.BranchName;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the business profile");
        }
    }

    private void OnNavigationRequested(object? sender, string key) => _ = OpenAsync(key);

    private async void OnForcedPasswordChanged(object? sender, EventArgs e)
    {
        if (sender is ChangePasswordViewModel page)
        {
            page.PasswordChanged -= OnForcedPasswordChanged;
        }

        if (_session.CurrentUser is not null)
        {
            IsNavigationEnabled = true;
            BuildNavigation();
            await OpenAsync(FirstPage());
        }
    }

    internal static string Initials(string displayName)
    {
        var parts = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => string.Concat(parts[0][..1], parts[^1][..1]).ToUpperInvariant(),
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _securityTimer.Stop();
        _securityTimer.Tick -= OnSecurityTimerTick;
        StatusBar.Stop();
        _navigator.NavigationRequested -= OnNavigationRequested;
        HelpViewModel.LicenseInstalled -= OnLicenseInstalled;
        WeakReferenceMessenger.Default.UnregisterAll(this);
        foreach (var page in _pages.Values.OfType<IDisposable>())
        {
            page.Dispose();
        }
    }
}

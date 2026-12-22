using System.ComponentModel.DataAnnotations;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Infrastructure.Environment;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public enum LoginMode
{
    Password,
    Pin,
    Recovery,
    RecoveryDone,
    ManagerUnlock,
}

/// <summary>
/// The sign-in screen: username and password (or a cashier PIN when an administrator turned PIN sign-in on),
/// show/hide password, "remember my username" (the username only, never the password), and owner recovery with the
/// recovery key written down at setup. Wrong attempts are counted by the service and lock the account for a while;
/// a manager can lift such a lock at once by entering their own password (recorded as a manager approval).
/// </summary>
public sealed partial class LoginViewModel : ViewModelBase
{
    private readonly IAuthenticationService _authenticationService;
    private readonly IBusinessProfileService _businessProfileService;
    private readonly LoginPreferencesStore _loginPreferences;
    private readonly CurrentSession _session;

    public LoginViewModel(IAuthenticationService authenticationService, IBusinessProfileService businessProfileService,
        LoginPreferencesStore loginPreferences, CurrentSession session, BrandingOptions branding, DesktopDeployment deployment)
    {
        DataLocationText = $"Data: {deployment.DataLocationText}";
        _authenticationService = authenticationService;
        _businessProfileService = businessProfileService;
        _loginPreferences = loginPreferences;
        _session = session;
        ApplicationName = branding.ApplicationName;
        _businessName = branding.DefaultBusinessName;
        _businessAddress = branding.DefaultBusinessAddress;
    }

    public event EventHandler? LoggedIn;

    /// <summary>The person wants to change how this computer connects (on its own, or to the shop server).</summary>
    public event EventHandler? ConnectionRequested;

    public string DataLocationText { get; }

    [RelayCommand]
    private void OpenConnection() => ConnectionRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Asks the window to put keyboard focus on the named field ("UsernameBox", "PasswordInput", …).</summary>
    public event EventHandler<string>? FocusRequested;

    public string ApplicationName { get; }
    public string VersionText => $"{ProductInfo.EngineName} {ProductInfo.Version}";
    public string DeveloperText => $"Developed by {ProductInfo.DeveloperName}";
    public string SupportText => $"Software support (WhatsApp): {ProductInfo.DeveloperWhatsApp}";
    public string PasswordRequirements => PasswordPolicy.Requirements;

    [ObservableProperty] private string _businessName;
    [ObservableProperty] private string _businessAddress;
    [ObservableProperty] private string _branchName = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPinLink))]
    private bool _isPinSignInEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPasswordMode), nameof(IsPinMode), nameof(IsRecoveryMode), nameof(IsRecoveryDone), nameof(IsSignInMode),
        nameof(IsManagerUnlockMode), nameof(Heading), nameof(Instructions), nameof(ShowPinLink))]
    private LoginMode _mode = LoginMode.Password;

    public bool IsPasswordMode => Mode == LoginMode.Password;
    public bool IsPinMode => Mode == LoginMode.Pin;
    public bool IsSignInMode => Mode is LoginMode.Password or LoginMode.Pin;
    public bool IsRecoveryMode => Mode == LoginMode.Recovery;
    public bool IsRecoveryDone => Mode == LoginMode.RecoveryDone;
    public bool IsManagerUnlockMode => Mode == LoginMode.ManagerUnlock;

    /// <summary>Shown after an attempt on a locked account: a manager can unlock it here.</summary>
    [ObservableProperty] private bool _showManagerUnlockLink;
    public bool ShowPinLink => IsPinSignInEnabled && IsPasswordMode;

    public string Heading => Mode switch
    {
        LoginMode.Recovery => "Forgot password",
        LoginMode.RecoveryDone => "New password set",
        LoginMode.ManagerUnlock => "Unlock an account",
        _ => "Sign in",
    };

    public string Instructions => Mode switch
    {
        LoginMode.Pin => "Enter your username and your 6-digit PIN.",
        LoginMode.Recovery => "Staff members: ask the shop's administrator to reset your password. The owner can set a new password with the recovery key written down at setup.",
        LoginMode.RecoveryDone => "Your password has been changed and your old recovery key no longer works.",
        LoginMode.ManagerUnlock => "A manager who may unlock accounts enters their own username and password. The approval is recorded with both names.",
        _ => "Welcome. Enter your own username and password.",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignInText))]
    private bool _isSigningIn;

    public string SignInText => IsSigningIn ? "Signing in…" : "Sign in";

    // ---------- Sign in ----------

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter your username.")]
    private string _username = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter your password.")]
    private string _password = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter your PIN.")]
    private string _pin = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPasswordGlyph), nameof(ShowPasswordText))]
    private bool _showPassword;

    [ObservableProperty] private bool _rememberUsername;

    public string ShowPasswordGlyph => ShowPassword ? Controls.Icons.EyeHidden : Controls.Icons.Eye;
    public string ShowPasswordText => ShowPassword ? "Hide password" : "Show password";

    // A new attempt starts with a clean message: an old error must not look like the result of what is typed now.
    partial void OnUsernameChanged(string value) => ClearAuthenticationError();
    partial void OnPasswordChanged(string value) => ClearAuthenticationError();
    partial void OnPinChanged(string value) => ClearAuthenticationError();

    private void ClearAuthenticationError()
    {
        if (!IsBusy)
        {
            ErrorMessage = null;
        }
    }

    public async Task LoadAsync()
    {
        var remembered = _loginPreferences.GetRememberedUsername();
        if (remembered is not null)
        {
            Username = remembered;
            RememberUsername = true;
        }

        await RunAsync(async () =>
        {
            var profile = await _businessProfileService.GetPublicAsync();
            if (profile is not null)
            {
                BusinessName = profile.BusinessName;
                BusinessAddress = profile.Address;
                BranchName = profile.BranchName;
            }

            LogoResources.Apply(profile?.HasCustomLogo == true ? await _businessProfileService.GetLogoAsync() : null);
            IsPinSignInEnabled = await _authenticationService.IsPinSignInEnabledAsync();
        });
        FocusRequested?.Invoke(this, remembered is null ? "UsernameBox" : "PasswordInput");
    }

    [RelayCommand]
    private void ToggleShowPassword() => ShowPassword = !ShowPassword;

    [RelayCommand]
    private async Task SignInAsync()
    {
        var secretField = IsPinMode ? nameof(Pin) : nameof(Password);
        if (!ValidateFields(nameof(Username), secretField))
        {
            ErrorMessage = null; // the fields themselves say what is missing
            FocusRequested?.Invoke(this, string.IsNullOrWhiteSpace(Username) ? "UsernameBox" : IsPinMode ? "PinInput" : "PasswordInput");
            return;
        }

        LoginResult? result = null;
        IsSigningIn = true;
        try
        {
            await RunAsync(async () => result = IsPinMode
                ? await _authenticationService.LoginWithPinAsync(Username, Pin)
                : await _authenticationService.LoginAsync(Username, Password));
        }
        finally
        {
            IsSigningIn = false;
        }

        Password = string.Empty;
        Pin = string.Empty;
        ShowPassword = false;
        ResetValidation();
        if (result is null)
        {
            return;
        }

        if (!result.Succeeded || result.User is null)
        {
            ErrorMessage = result.Message;
            ShowManagerUnlockLink = result.Status == LoginStatus.LockedOut;
            if (result.Status == LoginStatus.PinNotAvailable)
            {
                IsPinSignInEnabled = false;
                Mode = LoginMode.Password;
            }

            FocusRequested?.Invoke(this, IsPinMode ? "PinInput" : "PasswordInput");
            return;
        }

        // Only the username is remembered, and only when asked. Passwords are never stored.
        _loginPreferences.SetRememberedUsername(RememberUsername ? result.User.Username : null);
        _session.SignIn(result.User);
        LoggedIn?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows why the previous session ended (expired, ended by an administrator, access changed).</summary>
    public void ShowSignedOutReason(string message) => ErrorMessage = message;

    [RelayCommand]
    private void UsePin() => SwitchTo(LoginMode.Pin, "PinInput");

    [RelayCommand]
    private void UsePassword() => SwitchTo(LoginMode.Password, "PasswordInput");

    [RelayCommand]
    private void ForgotPassword()
    {
        RecoveryUsername = Username;
        SwitchTo(LoginMode.Recovery, string.IsNullOrWhiteSpace(Username) ? "RecoveryUsernameBox" : "RecoveryKeyBox");
    }

    [RelayCommand]
    private void BackToSignIn()
    {
        RecoveryKeyInput = string.Empty;
        ManagerPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmNewPassword = string.Empty;
        NewRecoveryKey = null;
        NewKeyConfirmed = false;
        SwitchTo(LoginMode.Password, string.IsNullOrWhiteSpace(Username) ? "UsernameBox" : "PasswordInput");
    }

    // ---------- Manager unlocks a locked account ----------

    [ObservableProperty] private string _lockedUsername = string.Empty;
    [ObservableProperty] private string _managerUsername = string.Empty;
    [ObservableProperty] private string _managerPassword = string.Empty;
    [ObservableProperty] private string _unlockReason = string.Empty;

    [RelayCommand]
    private void AskManagerToUnlock()
    {
        LockedUsername = Username;
        ManagerUsername = string.Empty;
        ManagerPassword = string.Empty;
        UnlockReason = string.Empty;
        SwitchTo(LoginMode.ManagerUnlock, "ManagerUsernameBox");
    }

    [RelayCommand]
    private async Task UnlockWithManagerAsync()
    {
        if (string.IsNullOrWhiteSpace(LockedUsername) || string.IsNullOrWhiteSpace(ManagerUsername) || string.IsNullOrEmpty(ManagerPassword))
        {
            ErrorMessage = "Enter the locked username, and the manager's username and password.";
            return;
        }

        var locked = LockedUsername.Trim();
        var ok = await RunAsync(() => _authenticationService.UnlockAccountWithApprovalAsync(locked, ManagerUsername, ManagerPassword,
            string.IsNullOrWhiteSpace(UnlockReason) ? null : UnlockReason));
        ManagerPassword = string.Empty;
        if (!ok)
        {
            FocusRequested?.Invoke(this, "ManagerPasswordInput");
            return;
        }

        Username = locked;
        ShowManagerUnlockLink = false;
        SwitchTo(LoginMode.Password, "PasswordInput");
        StatusMessage = $"'{locked}' is unlocked. Enter the password carefully.";
    }

    private void SwitchTo(LoginMode mode, string focus)
    {
        ErrorMessage = null;
        StatusMessage = null;
        Password = string.Empty;
        Pin = string.Empty;
        ShowPassword = false;
        ResetValidation();
        Mode = mode;
        FocusRequested?.Invoke(this, focus);
    }

    // ---------- Owner recovery ----------

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter the administrator's username.")]
    private string _recoveryUsername = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter the recovery key, for example ABCDE-12345-…")]
    private string _recoveryKeyInput = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(LoginViewModel), nameof(ValidateNewPassword))]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(LoginViewModel), nameof(ValidateConfirmNewPassword))]
    private string _confirmNewPassword = string.Empty;

    [ObservableProperty] private string? _newRecoveryKey;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FinishRecoveryCommand))]
    private bool _newKeyConfirmed;

    public static ValidationResult? ValidateNewPassword(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (LoginViewModel)context.ObjectInstance;
        return PasswordPolicy.Check(value, vm.RecoveryUsername) is { } error ? new ValidationResult(error) : ValidationResult.Success;
    }

    public static ValidationResult? ValidateConfirmNewPassword(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (LoginViewModel)context.ObjectInstance;
        return value == vm.NewPassword ? ValidationResult.Success : new ValidationResult("The two passwords are not the same.");
    }

    partial void OnNewPasswordChanged(string value)
    {
        if (!string.IsNullOrEmpty(ConfirmNewPassword))
        {
            ValidateProperty(ConfirmNewPassword, nameof(ConfirmNewPassword));
        }
    }

    [RelayCommand]
    private async Task RecoverAsync()
    {
        if (!ValidateFields(nameof(RecoveryUsername), nameof(RecoveryKeyInput), nameof(NewPassword), nameof(ConfirmNewPassword)))
        {
            return;
        }

        string? newKey = null;
        var ok = await RunAsync(async () => newKey = await _authenticationService.RecoverAccountAsync(
            RecoveryUsername, RecoveryKeyInput, NewPassword, ConfirmNewPassword));
        NewPassword = string.Empty;
        ConfirmNewPassword = string.Empty;
        ResetValidation();
        if (!ok || newKey is null)
        {
            return;
        }

        RecoveryKeyInput = string.Empty;
        Username = RecoveryUsername.Trim();
        NewRecoveryKey = newKey;
        NewKeyConfirmed = false;
        Mode = LoginMode.RecoveryDone;
    }

    private bool CanFinishRecovery() => NewKeyConfirmed;

    [RelayCommand(CanExecute = nameof(CanFinishRecovery))]
    private void FinishRecovery()
    {
        BackToSignIn();
        StatusMessage = "Sign in with your new password.";
    }
}

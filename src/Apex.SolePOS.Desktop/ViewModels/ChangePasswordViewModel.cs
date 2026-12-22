using System.ComponentModel.DataAnnotations;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// The signed-in user's own sign-in details: password, an optional 6-digit PIN (when an administrator turned PIN sign-in
/// on, and never for administrators) and, for administrators, a new owner recovery key.
/// </summary>
public sealed partial class ChangePasswordViewModel(IAuthenticationService authenticationService, ISystemSettingsService systemSettings,
    CurrentSession session) : PageViewModel
{
    public event EventHandler? PasswordChanged;

    public override string Title => "Change Password";
    public override string Subtitle => "Choose a password only you know. Do not share it with other staff.";
    public bool IsForced => session.CurrentUser?.MustChangePassword == true;
    public string PinRequirements => PinPolicy.Requirements;

    /// <summary>The PIN card is shown to users whose role may use a PIN; it explains when PIN sign-in is turned off.</summary>
    public bool ShowPinCard => !IsForced && session.CurrentUser?.CanUsePin == true;
    public bool HasPin => session.CurrentUser?.HasPin == true;
    public string PinStatus => HasPin ? "You have a sign-in PIN." : "You have no sign-in PIN.";

    /// <summary>Administrators can replace the owner recovery key.</summary>
    public bool ShowRecoveryKeyCard => !IsForced && session.CurrentUser?.HasPermission(Domain.Identity.Permissions.UsersManage) == true;
    public string RecoveryKeyStatus => session.CurrentUser?.HasRecoveryKey == true
        ? "Your account has a recovery key. Create a new one if the old key was lost or seen by someone else; the old key then stops working."
        : "Your account has no recovery key. Create one so a forgotten password can be reset without help.";

    [ObservableProperty] private bool _isPinSignInEnabled;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter your current password.")]
    private string _pinCurrentPassword = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ChangePasswordViewModel), nameof(ValidatePin))]
    private string _newPin = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ChangePasswordViewModel), nameof(ValidateConfirmPin))]
    private string _confirmPin = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter your current password.")]
    private string _keyCurrentPassword = string.Empty;

    [ObservableProperty] private string? _newRecoveryKey;

    public static ValidationResult? ValidatePin(string? value, ValidationContext context) =>
        PinPolicy.Check(value) is { } error ? new ValidationResult(error) : ValidationResult.Success;

    public static ValidationResult? ValidateConfirmPin(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (ChangePasswordViewModel)context.ObjectInstance;
        return value == vm.NewPin ? ValidationResult.Success : new ValidationResult("The two PINs are not the same.");
    }

    public override async Task LoadAsync()
    {
        RefreshAccountState();
        if (ShowPinCard)
        {
            await RunAsync(async () => IsPinSignInEnabled = await systemSettings.GetPinSignInEnabledAsync());
        }
    }

    [RelayCommand]
    private async Task SetPinAsync()
    {
        if (!ValidateFields(nameof(PinCurrentPassword), nameof(NewPin), nameof(ConfirmPin)))
        {
            return;
        }

        var ok = await RunAsync(async () => session.SignIn(await authenticationService.SetPinAsync(PinCurrentPassword, NewPin, ConfirmPin)),
            "Your PIN is set. On the sign-in screen choose 'Sign in with a PIN'.");
        ClearSecrets();
        if (ok)
        {
            RefreshAccountState();
        }
    }

    [RelayCommand]
    private async Task RemovePinAsync()
    {
        var ok = await RunAsync(async () => session.SignIn(await authenticationService.RemovePinAsync()),
            "Your PIN has been removed. Sign in with your password.");
        ClearSecrets();
        if (ok)
        {
            RefreshAccountState();
        }
    }

    [RelayCommand]
    private async Task CreateRecoveryKeyAsync()
    {
        if (!ValidateFields(nameof(KeyCurrentPassword)))
        {
            return;
        }

        string? key = null;
        var ok = await RunAsync(async () => key = await authenticationService.CreateRecoveryKeyAsync(KeyCurrentPassword),
            "A new recovery key was created. Write it down now; it is shown only once.");
        ClearSecrets();
        if (ok)
        {
            NewRecoveryKey = key;
            if (session.CurrentUser is { } user)
            {
                session.SignIn(user with { HasRecoveryKey = true });
            }

            RefreshAccountState();
        }
    }

    private void RefreshAccountState()
    {
        OnPropertyChanged(nameof(IsForced));
        OnPropertyChanged(nameof(ShowPinCard));
        OnPropertyChanged(nameof(HasPin));
        OnPropertyChanged(nameof(PinStatus));
        OnPropertyChanged(nameof(ShowRecoveryKeyCard));
        OnPropertyChanged(nameof(RecoveryKeyStatus));
    }
    public string PasswordRequirements => PasswordPolicy.Requirements;
    public string? CurrentUsername => session.CurrentUser?.Username;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter your current password.")]
    private string _currentPassword = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ChangePasswordViewModel), nameof(ValidateNewPassword))]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ChangePasswordViewModel), nameof(ValidateConfirmPassword))]
    private string _confirmPassword = string.Empty;

    public static ValidationResult? ValidateNewPassword(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (ChangePasswordViewModel)context.ObjectInstance;
        return PasswordPolicy.Check(value, vm.CurrentUsername) is { } error ? new ValidationResult(error) : ValidationResult.Success;
    }

    public static ValidationResult? ValidateConfirmPassword(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var vm = (ChangePasswordViewModel)context.ObjectInstance;
        return value == vm.NewPassword ? ValidationResult.Success : new ValidationResult("The two passwords are not the same.");
    }

    partial void OnNewPasswordChanged(string value)
    {
        if (!string.IsNullOrEmpty(ConfirmPassword))
        {
            ValidateProperty(ConfirmPassword, nameof(ConfirmPassword));
        }
    }

    public override void OnNavigatedFrom()
    {
        ClearPasswords();
        ClearSecrets();
        NewRecoveryKey = null; // a recovery key is shown once and never again
    }

    [RelayCommand]
    private async Task ChangeAsync()
    {
        if (!ValidateFields(nameof(CurrentPassword), nameof(NewPassword), nameof(ConfirmPassword)))
        {
            return;
        }

        var ok = await RunAsync(async () =>
        {
            var updated = await authenticationService.ChangePasswordAsync(CurrentPassword, NewPassword, ConfirmPassword);
            session.SignIn(updated);
        }, "Your password has been changed. Use the new password from now on.");

        ClearPasswords();
        if (ok)
        {
            RefreshAccountState();
            PasswordChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ClearSecrets()
    {
        PinCurrentPassword = string.Empty;
        NewPin = string.Empty;
        ConfirmPin = string.Empty;
        KeyCurrentPassword = string.Empty;
        ResetValidation();
    }

    private void ClearPasswords()
    {
        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
        ResetValidation();
    }
}

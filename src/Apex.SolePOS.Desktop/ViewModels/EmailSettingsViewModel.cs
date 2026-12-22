using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>The mail account in Settings. The saved password is never read back; an empty box keeps it.</summary>
public sealed partial class EmailSettingsViewModel(IEmailSettingsService mail, CurrentSession session, DialogService dialogs) : ViewModelBase
{
    private EmailSettings _saved = EmailSettings.None;

    public bool CanEdit { get; } = session.HasPermission(Permissions.SettingsManage);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _server = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _port = EmailSettings.DefaultPort.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _user = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _from = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _password = string.Empty;

    public bool IsConfigured => _saved.IsConfigured;
    public string PasswordHint => _saved.HasPassword ? "Saved. Leave empty to keep it." : "Kept encrypted on this computer.";

    public bool HasUnsavedChanges => CanEdit && (Password.Length > 0 || Server.Trim() != (_saved.Server ?? string.Empty) || User.Trim() != (_saved.User ?? string.Empty)
        || From.Trim() != (_saved.From ?? string.Empty) || Port.Trim() != _saved.Port.ToString(CultureInfo.InvariantCulture));

    public async Task LoadAsync()
    {
        if (!HasUnsavedChanges)
        {
            Show(await mail.GetAsync());
        }
    }

    private void Show(EmailSettings settings)
    {
        _saved = settings;
        (Server, Port, User, From, Password) = (settings.Server ?? string.Empty, settings.Port.ToString(CultureInfo.InvariantCulture), settings.User ?? string.Empty, settings.From ?? string.Empty,
            string.Empty);
        OnPropertyChanged(nameof(IsConfigured));
        OnPropertyChanged(nameof(PasswordHint));
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(Server))
        {
            throw new AppValidationException("Type the name of the mail server (for example smtp.example.com).");
        }

        if (!int.TryParse(Port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            throw new AppValidationException("Type the port of the mail server (usually 587).");
        }

        await mail.SaveAsync(new EmailSettings(Server, port, User, From, false), Password);
        Password = string.Empty;
        Show(await mail.GetAsync());
    }, "Mail account saved. Send a receipt to yourself to check it.");

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (dialogs.Confirm("Stop using e-mail?", "The mail account and its password are removed. Receipts can still be printed, saved as PDF and shared through WhatsApp.", "Remove it", "Keep it"))
        {
            await RunAsync(async () =>
            {
                await mail.SaveAsync(EmailSettings.None, null);
                Show(await mail.GetAsync());
            }, "E-mail is not used any more.");
        }
    }
}

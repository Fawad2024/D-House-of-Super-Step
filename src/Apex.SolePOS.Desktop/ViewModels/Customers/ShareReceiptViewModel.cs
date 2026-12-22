using System.IO;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// Giving the customer their receipt another way than on paper: as a PDF file, through WhatsApp (which only opens with
/// the message; a person attaches the PDF and presses Send there) or by e-mail. Nothing is sent by itself, and nothing
/// here says that a message arrived, because that is not known.
/// </summary>
public sealed partial class ShareReceiptViewModel(IReceiptSharingService sharing, ISystemSettingsService settings, ReceiptOutput receipts, DialogService dialogs) : ViewModelBase
{
    private Guid _saleId;
    private ReceiptShare? _share;

    /// <summary>Raised when the user is done.</summary>
    public event EventHandler? Closed;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _heading = string.Empty;
    [ObservableProperty] private string _number = string.Empty;
    [ObservableProperty] private string _email = string.Empty;
    [ObservableProperty] private string _text = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenWhatsAppCommand), nameof(SendEmailCommand))]
    private bool _customerAsked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmailHint))]
    [NotifyCanExecuteChangedFor(nameof(SendEmailCommand))]
    private bool _emailReady;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedFile))]
    [NotifyCanExecuteChangedFor(nameof(ShowFileCommand))]
    private string? _savedFile;

    public bool HasSavedFile => SavedFile is not null;
    public string EmailHint => EmailReady ? "The receipt is attached as a PDF." : "No mail account is set up. The owner can enter one in Settings.";

    /// <summary>Opens the panel for a sale. Messages about problems appear in the panel.</summary>
    public async Task OpenAsync(Guid saleId)
    {
        ReceiptShare? share = null;
        IsOpen = true;
        _share = null;
        SavedFile = null;
        (Heading, Number, Email, Text, CustomerAsked, EmailReady) = ("Share the receipt", string.Empty, string.Empty, string.Empty, false, false);
        if (await RunAsync(async () => share = await sharing.PrepareAsync(saleId)))
        {
            (_saleId, _share) = (saleId, share);
            Heading = $"Share receipt {share!.Receipt.Number}";
            (Number, Email, Text, CustomerAsked, EmailReady) = (share.Number ?? string.Empty, share.Email ?? string.Empty, share.Text, share.CustomerAgreed, share.EmailReady);
        }
    }

    internal async Task<byte[]> PdfAsync()
    {
        var share = _share ?? throw new AppValidationException("Choose the sale first.");
        // The paper chosen for receipts, the logo in colour and a link to software support.
        var receiptSettings = await settings.GetReceiptsAsync();
        var receipt = receipts.Sale(share.Receipt);
        return ReceiptOutput.Pdf(receipt, receiptSettings, ReceiptOutput.PaperFor(receipt, receiptSettings));
    }

    [RelayCommand]
    private async Task SavePdfAsync()
    {
        byte[]? pdf = null;
        if (!await RunAsync(async () => pdf = await PdfAsync()) || dialogs.PickPdfToSave("Save the receipt", _share!.FileName) is not { } path)
        {
            return;
        }

        if (await RunAsync(() => File.WriteAllBytesAsync(path, pdf!), $"Saved to {path}"))
        {
            SavedFile = path;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSavedFile))]
    private Task ShowFileAsync() => RunAsync(() =>
    {
        DialogService.ShowInFolder(SavedFile!);
        return Task.CompletedTask;
    }, StatusMessage);

    [RelayCommand(CanExecute = nameof(CustomerAsked))]
    private Task OpenWhatsAppAsync() => RunAsync(async () => DialogService.OpenUrl(await sharing.OpenWhatsAppAsync(_saleId, Number, Text, CustomerAsked)),
        "WhatsApp is opening with the message. Attach the PDF if the customer wants it, then press Send in WhatsApp.");

    private bool CanSendEmail() => CustomerAsked && EmailReady;

    [RelayCommand(CanExecute = nameof(CanSendEmail))]
    private Task SendEmailAsync() => RunAsync(async () => await sharing.SendEmailAsync(_saleId, Email, Text, await PdfAsync(), CustomerAsked),
        $"The mail server accepted the e-mail to {Email.Trim()}. Whether it arrived is not known.");

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        Closed?.Invoke(this, EventArgs.Empty);
    }
}

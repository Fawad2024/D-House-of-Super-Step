using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Customers;

/// <summary>What is needed to share a receipt.</summary>
/// <param name="Number">The customer's WhatsApp number with its country code, when known.</param>
/// <param name="CustomerAgreed">The customer agreed to receive messages (recorded in their details).</param>
/// <param name="EmailReady">A mail account is set up in Settings.</param>
public sealed record ReceiptShare(ReceiptData Receipt, string? Number, string? Email, bool CustomerAgreed, string Text, string FileName, bool EmailReady);

/// <summary>The operations of <see cref="ReceiptSharingService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IReceiptSharingService
{
    Task<ReceiptShare> PrepareAsync(Guid saleId, CancellationToken cancellationToken = default);
    Task<Uri> OpenWhatsAppAsync(Guid saleId, string? number, string? text, bool customerAsked, CancellationToken cancellationToken = default);
    Task SendEmailAsync(Guid saleId, string? email, string? text, byte[] pdf, bool customerAsked, CancellationToken cancellationToken = default);
}

/// <summary>
/// Sharing a receipt with the customer who asked for it. WhatsApp only opens with the text (a person attaches the PDF
/// and sends it); an e-mail goes out only when somebody presses the button, and "sent" means the mail server took it.
/// </summary>
public sealed class ReceiptSharingService(
    IAppDbContextFactory dbFactory,
    SaleService sales,
    TimeProvider timeProvider,
    IUserContext userContext,
    IEmailSender emailSender,
    ISecretProtector protector,
    ILogger<ReceiptSharingService> logger) : IReceiptSharingService
{
    public const int MaxAttachmentBytes = 10 * 1024 * 1024;

    /// <summary>The receipt and how to reach its customer. The rules for printing a receipt again also apply here.</summary>
    public async Task<ReceiptShare> PrepareAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var receipt = await sales.GetReceiptAsync(saleId, again: false, cancellationToken);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var customer = await db.Customers.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Id == db.Sales.Where(s => s.Id == saleId).Select(s => s.CustomerId).FirstOrDefault()).FirstOrDefaultAsync(cancellationToken);
        var text = (customer is null ? "Assalam-o-Alaikum," : $"Assalam-o-Alaikum {customer.Name},")
            + $"\n\nThank you for shopping at {context.Organization.Name}. Your receipt {receipt.Number} is for {Ledger.Rs(receipt.Total)}.\n\n"
            + "Please keep it for returns and exchanges.";
        return new ReceiptShare(receipt, PhoneNumbers.ForWhatsApp(customer?.WhatsApp), customer?.Email, customer?.AllowsMessages == true, text, $"Receipt {receipt.Number}.pdf",
            (await EmailSettingsService.ReadAsync(db, cancellationToken)).IsConfigured);
    }

    /// <summary>
    /// Checks the number and the customer's consent, records that WhatsApp is opened, and returns the link. Nothing is
    /// sent by the system.
    /// </summary>
    /// <param name="customerAsked">The cashier confirms that the customer asked for the receipt this way.</param>
    public async Task<Uri> OpenWhatsAppAsync(Guid saleId, string? number, string? text, bool customerAsked, CancellationToken cancellationToken = default)
    {
        var share = await PrepareAsync(saleId, cancellationToken);
        CheckConsent(share, customerAsked);
        var to = PhoneNumbers.ForWhatsApp(number) ?? throw new AppValidationException("Type the WhatsApp number with all its digits (for example 0300 1234567).");
        var message = CustomerEntry.Clean(text) ?? throw new AppValidationException("Type the message.");
        await RecordAsync(saleId, AuditActions.MessagePrepared, $"Receipt {share.Receipt.Number} opened in WhatsApp for {Mask(to)}.", cancellationToken);
        return PhoneNumbers.WhatsAppLink(to, message);
    }

    /// <summary>Hands the receipt to the shop's mail server. Throws a message for the user when the server does not take it.</summary>
    public async Task SendEmailAsync(Guid saleId, string? email, string? text, byte[] pdf, bool customerAsked, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        var share = await PrepareAsync(saleId, cancellationToken);
        CheckConsent(share, customerAsked);
        var to = CustomerEntry.CheckEmail(email) ?? throw new AppValidationException("Type the customer's e-mail address.");
        var message = CustomerEntry.Clean(text) ?? throw new AppValidationException("Type the message.");
        if (pdf.Length is 0 or > MaxAttachmentBytes)
        {
            throw new AppValidationException("The receipt is too large to send by e-mail. Save it as a PDF instead.");
        }

        EmailAccount account;
        await using (var db = dbFactory.CreateDbContext())
        {
            var shop = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Name;
            account = await EmailSettingsService.AccountAsync(db, protector, shop, cancellationToken);
        }

        try
        {
            await emailSender.SendAsync(account, new EmailMessage(to, $"Receipt {share.Receipt.Number} from {account.FromName}", message, share.FileName, pdf), cancellationToken);
        }
        catch (EmailException ex)
        {
            logger.LogWarning(ex, "Receipt {Number} could not be handed to the mail server", share.Receipt.Number);
            await RecordAsync(saleId, AuditActions.EmailFailed, $"Receipt {share.Receipt.Number} to {Mask(to)} was not sent.", CancellationToken.None);
            throw new AppValidationException(ex.Message, ex);
        }

        await RecordAsync(saleId, AuditActions.EmailSent, $"Receipt {share.Receipt.Number} to {Mask(to)}: accepted by {account.Server}.", CancellationToken.None);
    }

    private static void CheckConsent(ReceiptShare share, bool customerAsked)
    {
        if (!share.CustomerAgreed && !customerAsked)
        {
            throw new AppValidationException("Ask the customer first, then tick that they asked for the receipt this way.");
        }
    }

    private async Task RecordAsync(Guid saleId, string action, string details, CancellationToken cancellationToken)
    {
        await using var db = dbFactory.CreateDbContext();
        AuditTrail.Record(db, timeProvider.GetUtcNow().UtcDateTime, userContext.CurrentUser, action, nameof(Sale), saleId.ToString(), details);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Enough to recognise the address in the audit log without copying it there.</summary>
    internal static string Mask(string address)
    {
        var at = address.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? address[0] + "…" + address[at..] : "…" + address[^Math.Min(4, address.Length)..];
    }
}

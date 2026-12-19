using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Apex.SolePOS.Application.Abstractions;

namespace Apex.SolePOS.Infrastructure.Email;

/// <summary>
/// Hands one message to the mail server over an encrypted connection (STARTTLS; a mail server on this same computer
/// may be used without). Every failure becomes an <see cref="EmailException"/> with a message for the user.
/// </summary>
public sealed class SmtpEmailSender : IEmailSender
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    public async Task SendAsync(EmailAccount account, EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(message);
        using var mail = new MailMessage(new MailAddress(account.From, account.FromName, Encoding.UTF8), new MailAddress(message.To))
        {
            Subject = message.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = message.Body,
            BodyEncoding = Encoding.UTF8,
        };
        if (message.Attachment is { } bytes)
        {
            mail.Attachments.Add(new Attachment(new MemoryStream(bytes, writable: false), message.AttachmentName ?? "receipt.pdf", MediaTypeNames.Application.Pdf));
        }

        using var client = new SmtpClient(account.Server, account.Port);
        client.EnableSsl = !IsThisComputer(account.Server);
        client.UseDefaultCredentials = false;
        client.Credentials = account.User is null ? null : new NetworkCredential(account.User, account.Password);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        try
        {
            await client.SendMailAsync(mail, limit.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EmailException("The mail server did not answer in time. Nothing was sent; check the internet connection and try again.", ex);
        }
        catch (SmtpException ex)
        {
            throw new EmailException(Explain(ex), ex);
        }
    }

    private static bool IsThisComputer(string server) =>
        string.Equals(server, "localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(server, out var address) && IPAddress.IsLoopback(address));

    private static string Explain(SmtpException ex) => ex switch
    {
        SmtpFailedRecipientException => "The mail server refused the customer's address. Check it and try again.",
        { InnerException: AuthenticationException } => "A safe connection to the mail server was not possible. Check the server name and port in Settings.",
        { InnerException: SocketException or IOException } or { StatusCode: SmtpStatusCode.ServiceNotAvailable }
            => "The mail server could not be reached. Nothing was sent; check the internet connection, and the server in Settings.",
        { StatusCode: SmtpStatusCode.MustIssueStartTlsFirst or SmtpStatusCode.ClientNotPermitted } or { StatusCode: (SmtpStatusCode)535 or (SmtpStatusCode)534 }
            => "The mail server did not accept the user name or password. Check them in Settings (some providers need an app password).",
        _ => "The mail server did not take the message. Nothing was sent; check the mail account in Settings.",
    };
}

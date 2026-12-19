namespace Apex.SolePOS.Application.Abstractions;

/// <summary>An e-mail account to send receipts from. <paramref name="Password"/> is readable only while sending.</summary>
public sealed record EmailAccount(string Server, int Port, string? User, string? Password, string From, string FromName);

public sealed record EmailMessage(string To, string Subject, string Body, string? AttachmentName = null, byte[]? Attachment = null);

/// <summary>The mail server could not be reached or refused the message. The message is safe to show to the user.</summary>
public sealed class EmailException : Exception
{
    public EmailException() { }
    public EmailException(string message) : base(message) { }
    public EmailException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Hands an e-mail to the configured mail server (implemented in Infrastructure). When it returns, the server accepted
/// the message; whether it reaches the customer is not known.
/// </summary>
public interface IEmailSender
{
    Task SendAsync(EmailAccount account, EmailMessage message, CancellationToken cancellationToken = default);
}

/// <summary>Encrypts secrets kept in the database (the mail password) so that only this computer can read them.</summary>
public interface ISecretProtector
{
    string Protect(string secret);

    /// <summary>Null when the text was encrypted on another computer or is damaged.</summary>
    string? Unprotect(string protectedSecret);
}

using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Application.Remote;

/// <summary>
/// An error of a network call. The server sends the kind and the user's message (never internal details); the desktop
/// turns it back into the same exception type, so every screen reacts exactly as on a standalone PC.
/// </summary>
public sealed record RemoteFault(string Kind, string Message, string? Permission = null)
{
    public const string Unexpected = "Unexpected";
    public const string SignedOut = "SignedOut";
    public const string GenericMessage = "Something went wrong on the server. Please try again; if it keeps happening, contact support.";

    /// <summary>The fault for an exception thrown on the server; null kind details are never sent for unexpected errors.</summary>
    public static RemoteFault From(Exception exception) => exception switch
    {
        ManagerApprovalRequiredException e => new(nameof(ManagerApprovalRequiredException), e.Message, e.Permission),
        BillChangedException e => new(nameof(BillChangedException), e.Message),
        PossibleDuplicateExpenseException e => new(nameof(PossibleDuplicateExpenseException), e.Message),
        PermissionDeniedException e => new(nameof(PermissionDeniedException), e.Message, e.Permission),
        NotFoundException e => new(nameof(NotFoundException), e.Message),
        EmailException e => new(nameof(EmailException), e.Message),
        AppValidationException e => new(nameof(AppValidationException), e.Message),
        DomainException e => new(nameof(DomainException), e.Message),
        _ => new(Unexpected, GenericMessage),
    };

    /// <summary>The exception the desktop throws for this fault.</summary>
    public Exception ToException() => Kind switch
    {
        nameof(ManagerApprovalRequiredException) when Permission is not null => new ManagerApprovalRequiredException(Message, Permission),
        nameof(ManagerApprovalRequiredException) => new ManagerApprovalRequiredException(Message),
        nameof(BillChangedException) => new BillChangedException(Message),
        nameof(PossibleDuplicateExpenseException) => new PossibleDuplicateExpenseException(Message),
        nameof(PermissionDeniedException) => new PermissionDeniedException(Message) { Permission = Permission },
        SignedOut => new PermissionDeniedException(Message),
        nameof(NotFoundException) => new NotFoundException(Message),
        nameof(EmailException) => new EmailException(Message),
        nameof(AppValidationException) => new AppValidationException(Message),
        nameof(DomainException) => new DomainException(Message),
        _ => new RemoteServerException(Message),
    };
}

/// <summary>The server failed unexpectedly (it logged the details). The message is safe to show.</summary>
public sealed class RemoteServerException : Exception
{
    public RemoteServerException() { }
    public RemoteServerException(string message) : base(message) { }
    public RemoteServerException(string message, Exception innerException) : base(message, innerException) { }
}

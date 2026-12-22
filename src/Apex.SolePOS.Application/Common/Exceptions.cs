namespace Apex.SolePOS.Application.Common;

/// <summary>Input was rejected. The message is safe to show to the user.</summary>
public class AppValidationException : Exception
{
    public AppValidationException() { }
    public AppValidationException(string message) : base(message) { }
    public AppValidationException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>The current user lacks the permission required by an operation.</summary>
public class PermissionDeniedException : Exception
{
    public PermissionDeniedException() { }
    public PermissionDeniedException(string message) : base(message) { }
    public PermissionDeniedException(string message, Exception innerException) : base(message, innerException) { }

    public string? Permission { get; init; }
}

/// <summary>A requested record does not exist.</summary>
public class NotFoundException : Exception
{
    public NotFoundException() { }
    public NotFoundException(string message) : base(message) { }
    public NotFoundException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// The action is allowed only with a manager's approval: the screen asks for a manager's username and password and
/// sends the request again with them. The message is safe to show to the user.
/// </summary>
public sealed class ManagerApprovalRequiredException : AppValidationException
{
    public ManagerApprovalRequiredException() { }
    public ManagerApprovalRequiredException(string message) : base(message) { }
    public ManagerApprovalRequiredException(string message, Exception innerException) : base(message, innerException) { }
    public ManagerApprovalRequiredException(string message, string permission) : base(message) => Permission = permission;

    /// <summary>The permission the approving manager must have.</summary>
    public string? Permission { get; }
}

/// <summary>
/// The offers or their limits changed since the bill was shown: the total would differ from what the customer was told.
/// The screen reads the offers again and shows the new total. The message is safe to show to the user.
/// </summary>
public sealed class BillChangedException : AppValidationException
{
    public BillChangedException() { }
    public BillChangedException(string message) : base(message) { }
    public BillChangedException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Network mode: the server could not be reached or did not answer. Nothing is saved anywhere else; the screen keeps
/// what was entered so the person can try again. When <see cref="MayHaveCompleted"/> is true the request reached the
/// server but no answer came back: trying again is safe, because sales and payments carry a key that is posted only once.
/// </summary>
public sealed class ServerUnavailableException : Exception
{
    public ServerUnavailableException() { }
    public ServerUnavailableException(string message) : base(message) { }
    public ServerUnavailableException(string message, Exception innerException) : base(message, innerException) { }

    public ServerUnavailableException(string message, bool mayHaveCompleted, Exception innerException) : base(message, innerException) =>
        MayHaveCompleted = mayHaveCompleted;

    public bool MayHaveCompleted { get; }
}

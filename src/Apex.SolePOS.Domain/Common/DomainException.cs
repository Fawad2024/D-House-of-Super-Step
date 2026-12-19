namespace Apex.SolePOS.Domain.Common;

/// <summary>Raised when an operation would break a business rule of the domain model.</summary>
public class DomainException : Exception
{
    public DomainException() { }
    public DomainException(string message) : base(message) { }
    public DomainException(string message, Exception innerException) : base(message, innerException) { }
}

using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Tax;

/// <summary>Which document is reported to FBR.</summary>
public enum FbrDocumentKind
{
    Sale = 0,
    Return = 1,
}

/// <summary>Where a document stands in the FBR reporting queue.</summary>
public enum FbrSubmissionStatus
{
    /// <summary>Queued: not sent yet, or waiting to be tried again.</summary>
    Waiting = 0,

    /// <summary>FBR accepted it and gave its own invoice number.</summary>
    Accepted = 1,

    /// <summary>FBR refused it for a reason a retry cannot fix (the error history says why); someone has to look at it.</summary>
    Rejected = 2,
}

/// <summary>
/// One sale or return waiting for, or done with, FBR reporting. Only one row per document (a unique index), so a
/// document is never reported twice. <see cref="FbrInvoiceNumber"/> is only ever what FBR answered: the program never
/// makes one up. Each attempt is kept in <see cref="FbrSubmissionAttempt"/> (the error history).
/// </summary>
public sealed class FbrSubmission : Entity
{
    public const int NumberMaxLength = 40;
    public const int FbrNumberMaxLength = 100;
    public const int MessageMaxLength = 500;

    private FbrSubmission()
    {
        DocumentNumber = string.Empty;
    }

    public FbrSubmission(Guid branchId, FbrDocumentKind kind, Guid documentId, string documentNumber, decimal amount, decimal tax, DateTime queuedAtUtc)
    {
        BranchId = Check.Id(branchId, "branch");
        Kind = Check.Defined(kind, "document kind");
        DocumentId = Check.Id(documentId, "document");
        DocumentNumber = Check.Required(documentNumber, NumberMaxLength, "Document number");
        Amount = Check.Amount(amount, "Amount");
        Tax = Check.Amount(tax, "Tax");
        QueuedAtUtc = queuedAtUtc;
        NextAttemptAtUtc = queuedAtUtc;
    }

    public Guid BranchId { get; private set; }
    public FbrDocumentKind Kind { get; private set; }
    public Guid DocumentId { get; private set; }
    public string DocumentNumber { get; private set; }

    /// <summary>The document's total and its sales tax, for the reconciliation report.</summary>
    public decimal Amount { get; private set; }
    public decimal Tax { get; private set; }

    public DateTime QueuedAtUtc { get; private set; }
    public FbrSubmissionStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTime? NextAttemptAtUtc { get; private set; }
    public DateTime? LastAttemptAtUtc { get; private set; }
    public string? LastMessage { get; private set; }

    /// <summary>The invoice number FBR gave (null until FBR accepted the document).</summary>
    public string? FbrInvoiceNumber { get; private set; }
    public DateTime? AcceptedAtUtc { get; private set; }

    /// <summary>FBR accepted the document with <paramref name="fbrInvoiceNumber"/>, taken from its answer.</summary>
    public FbrSubmissionAttempt Accept(string fbrInvoiceNumber, DateTime nowUtc)
    {
        EnsureOpen();
        FbrInvoiceNumber = Check.Required(fbrInvoiceNumber, FbrNumberMaxLength, "FBR invoice number");
        Status = FbrSubmissionStatus.Accepted;
        AcceptedAtUtc = nowUtc;
        NextAttemptAtUtc = null;
        LastMessage = null;
        return Record(nowUtc, FbrAttemptOutcome.Accepted, $"Accepted as {FbrInvoiceNumber}");
    }

    /// <summary>The attempt failed in a way that may pass later (no connection, FBR busy): tried again at <paramref name="retryAtUtc"/>.</summary>
    public FbrSubmissionAttempt Retry(string message, DateTime nowUtc, DateTime retryAtUtc)
    {
        EnsureOpen();
        NextAttemptAtUtc = retryAtUtc;
        return Record(nowUtc, FbrAttemptOutcome.WillRetry, message);
    }

    /// <summary>FBR refused the document; it is not tried again until someone sends it again by hand.</summary>
    public FbrSubmissionAttempt Reject(string message, DateTime nowUtc)
    {
        EnsureOpen();
        Status = FbrSubmissionStatus.Rejected;
        NextAttemptAtUtc = null;
        return Record(nowUtc, FbrAttemptOutcome.Rejected, message);
    }

    /// <summary>A refused document is put back in the queue (after the cause was fixed).</summary>
    public void SendAgain(DateTime nowUtc)
    {
        if (Status != FbrSubmissionStatus.Rejected)
        {
            throw new DomainException("Only a refused document can be sent again.");
        }

        Status = FbrSubmissionStatus.Waiting;
        NextAttemptAtUtc = nowUtc;
    }

    private void EnsureOpen()
    {
        if (Status != FbrSubmissionStatus.Waiting)
        {
            throw new DomainException("This document is not waiting for FBR.");
        }
    }

    private FbrSubmissionAttempt Record(DateTime nowUtc, FbrAttemptOutcome outcome, string message)
    {
        Attempts++;
        LastAttemptAtUtc = nowUtc;
        var text = Truncate(message);
        if (outcome != FbrAttemptOutcome.Accepted)
        {
            LastMessage = text;
        }

        return new FbrSubmissionAttempt(Id, Attempts, nowUtc, outcome, text);
    }

    public static string Truncate(string message)
    {
        var text = string.IsNullOrWhiteSpace(message) ? "No answer." : message.Trim();
        return text.Length <= MessageMaxLength ? text : text[..MessageMaxLength];
    }
}

public enum FbrAttemptOutcome
{
    Accepted = 0,
    WillRetry = 1,
    Rejected = 2,
}

/// <summary>One attempt to report a document to FBR and what came of it. Written once, never changed (the error history).</summary>
public sealed class FbrSubmissionAttempt : Entity, IAppendOnly
{
    private FbrSubmissionAttempt()
    {
        Message = string.Empty;
    }

    internal FbrSubmissionAttempt(Guid submissionId, int number, DateTime attemptedAtUtc, FbrAttemptOutcome outcome, string message)
    {
        FbrSubmissionId = submissionId;
        Number = number;
        AttemptedAtUtc = attemptedAtUtc;
        Outcome = outcome;
        Message = FbrSubmission.Truncate(message);
    }

    public Guid FbrSubmissionId { get; private set; }
    public int Number { get; private set; }
    public DateTime AttemptedAtUtc { get; private set; }
    public FbrAttemptOutcome Outcome { get; private set; }
    public string Message { get; private set; }
}

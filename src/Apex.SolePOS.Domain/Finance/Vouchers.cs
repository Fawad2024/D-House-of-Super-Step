using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Finance;

public enum VoucherKind
{
    /// <summary>Any accounts, entered as debits and credits.</summary>
    Journal = 0,

    /// <summary>Money paid from a bank account, wallet or petty cash.</summary>
    Payment = 1,

    /// <summary>Money received into a bank account, wallet or petty cash.</summary>
    Receipt = 2,

    /// <summary>Money moved between the shop's own cash, wallets and bank accounts.</summary>
    Contra = 3,

    /// <summary>Balances the shop had before it started using the system, against opening balance equity.</summary>
    Opening = 4,
}

/// <summary>
/// An entry typed by the accountant (append-only). Its debits and credits are the linked journal entry, posted in the
/// same transaction. A mistake is corrected with a reversing voucher, at most one for each voucher.
/// </summary>
public sealed class AccountVoucher : Entity, IAppendOnly
{
    public const int NumberMaxLength = PostableDocument.NumberMaxLength;
    public const int DescriptionMaxLength = 250;
    public const int PartyMaxLength = 150;
    public const int ReferenceMaxLength = 100;

    private AccountVoucher()
    {
        Number = string.Empty;
        Description = string.Empty;
    }

    public AccountVoucher(Guid id, Guid branchId, VoucherKind kind, string number, DateOnly date, string description, string? party, string? reference,
        decimal amount, Guid journalEntryId, Guid? reversesVoucherId, DateTime recordedAtUtc, Guid userId, Guid idempotencyKey)
        : this()
    {
        Id = Check.Id(id, "voucher");
        BranchId = Check.Id(branchId, "branch");
        Kind = Check.Defined(kind, "voucher type");
        Number = Check.Required(number, NumberMaxLength, "Voucher number");
        Date = date;
        Description = Check.Required(description, DescriptionMaxLength, "Description");
        Party = Check.Optional(party, PartyMaxLength, "Paid to or received from");
        Reference = Check.Optional(reference, ReferenceMaxLength, "Reference");
        Amount = Check.PositiveAmount(amount, "Amount");
        JournalEntryId = Check.Id(journalEntryId, "journal entry");
        ReversesVoucherId = Check.OptionalId(reversesVoucherId);
        RecordedAtUtc = recordedAtUtc;
        UserId = Check.Id(userId, "user");
        IdempotencyKey = Check.Id(idempotencyKey, "voucher key");
    }

    public Guid BranchId { get; private set; }
    public VoucherKind Kind { get; private set; }
    public string Number { get; private set; }
    public DateOnly Date { get; private set; }
    public string Description { get; private set; }

    /// <summary>Who was paid or who paid.</summary>
    public string? Party { get; private set; }
    public string? Reference { get; private set; }

    /// <summary>The total of the debits (equal to the credits).</summary>
    public decimal Amount { get; private set; }
    public Guid JournalEntryId { get; private set; }
    public Guid? ReversesVoucherId { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }
    public Guid UserId { get; private set; }
    public Guid IdempotencyKey { get; private set; }

    public bool IsReversal => ReversesVoucherId is not null;
}

public enum CustomerEntryKind
{
    /// <summary>What the customer owed (or had in advance) when the shop started using the system.</summary>
    OpeningBalance = 0,

    /// <summary>A payment entered by mistake, taken back: the customer owes the amount again.</summary>
    PaymentReversal = 1,

    /// <summary>An amount the customer will never pay, taken off as an expense.</summary>
    WriteOff = 2,
}

/// <summary>
/// A change of a customer's balance that is not a sale, a return or a payment (append-only), with its journal entry on
/// the Customers account. <see cref="Change"/> above zero means the customer owes more.
/// </summary>
public sealed class CustomerAccountEntry : Entity, IAppendOnly
{
    public const int DescriptionMaxLength = 200;
    public const int JournalNumberMaxLength = PostableDocument.NumberMaxLength;

    private CustomerAccountEntry()
    {
        Description = string.Empty;
        JournalNumber = string.Empty;
    }

    public CustomerAccountEntry(Guid id, Guid branchId, Guid customerId, CustomerEntryKind kind, DateOnly date, decimal change, string description,
        Guid? paymentId, string journalNumber, DateTime recordedAtUtc, Guid userId, Guid idempotencyKey)
        : this()
    {
        Id = Check.Id(id, "entry");
        BranchId = Check.Id(branchId, "branch");
        CustomerId = Check.Id(customerId, "customer");
        Kind = Check.Defined(kind, "entry kind");
        Date = date;
        Change = change == 0 ? throw new DomainException("The amount cannot be zero.") : Check.SignedAmount(change, "Amount");
        Description = Check.Required(description, DescriptionMaxLength, "Description");
        PaymentId = Check.OptionalId(paymentId);
        if ((Kind == CustomerEntryKind.PaymentReversal) != (PaymentId is not null))
        {
            throw new DomainException("Only the correction of a payment names the payment.");
        }

        JournalNumber = Check.Required(journalNumber, JournalNumberMaxLength, "Journal number");
        RecordedAtUtc = recordedAtUtc;
        UserId = Check.Id(userId, "user");
        IdempotencyKey = Check.Id(idempotencyKey, "entry key");
    }

    public Guid BranchId { get; private set; }
    public Guid CustomerId { get; private set; }
    public CustomerEntryKind Kind { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal Change { get; private set; }
    public string Description { get; private set; }

    /// <summary>The payment this entry takes back.</summary>
    public Guid? PaymentId { get; private set; }
    public string JournalNumber { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }
    public Guid UserId { get; private set; }
    public Guid IdempotencyKey { get; private set; }
}

/// <summary>
/// A finished comparison of a bank account with the bank's statement: every entry ticked in it is on the statement.
/// It marks entries and posts nothing, so the latest one may be undone.
/// </summary>
public sealed class BankReconciliation : Entity
{
    public const int NotesMaxLength = 300;
    private readonly List<BankReconciliationLine> _lines = [];

    private BankReconciliation()
    {
    }

    public BankReconciliation(Guid accountId, DateOnly statementDate, decimal statementBalance, decimal bookBalance, string? notes, DateTime completedAtUtc, Guid userId,
        IEnumerable<Guid> journalEntryLineIds)
    {
        ArgumentNullException.ThrowIfNull(journalEntryLineIds);
        AccountId = Check.Id(accountId, "bank account");
        StatementDate = statementDate;
        StatementBalance = Check.SignedAmount(statementBalance, "Statement balance");
        BookBalance = Check.SignedAmount(bookBalance, "Book balance");
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
        CompletedAtUtc = completedAtUtc;
        UserId = Check.Id(userId, "user");
        _lines.AddRange(journalEntryLineIds.Distinct().Select(id => new BankReconciliationLine(Id, id)));
    }

    /// <summary>The bank's account in the chart of accounts.</summary>
    public Guid AccountId { get; private set; }
    public DateOnly StatementDate { get; private set; }
    public decimal StatementBalance { get; private set; }

    /// <summary>The balance in the books on the statement date; the difference is what the bank has not shown yet.</summary>
    public decimal BookBalance { get; private set; }
    public string? Notes { get; private set; }
    public DateTime CompletedAtUtc { get; private set; }
    public Guid UserId { get; private set; }
    public IReadOnlyList<BankReconciliationLine> Lines => _lines;
}

public sealed class BankReconciliationLine : Entity
{
    private BankReconciliationLine()
    {
    }

    internal BankReconciliationLine(Guid bankReconciliationId, Guid journalEntryLineId)
    {
        BankReconciliationId = bankReconciliationId;
        JournalEntryLineId = Check.Id(journalEntryLineId, "journal line");
    }

    public Guid BankReconciliationId { get; private set; }

    /// <summary>An entry is found on one statement only (unique).</summary>
    public Guid JournalEntryLineId { get; private set; }
}

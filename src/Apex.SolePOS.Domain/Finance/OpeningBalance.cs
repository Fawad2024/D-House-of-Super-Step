using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Finance;

public enum OpeningBalanceKind
{
    Cash = 0,
    Bank = 1,
}

/// <summary>
/// The money the business had when it started using the system (cash in the shop, or in a bank account).
/// Posted once with its journal entry (against opening balance equity) and never changed: a mistake is corrected with
/// an adjusting entry. Append-only (database triggers block updates and deletes).
/// </summary>
public sealed class OpeningBalance : Entity, IAppendOnly
{
    /// <summary>Upper limit that catches typing mistakes (an extra zero) before they are posted.</summary>
    public const decimal MaxAmount = 999_999_999.99m;

    private OpeningBalance()
    {
    }

    private OpeningBalance(Guid branchId, OpeningBalanceKind kind, Guid? bankAccountId, decimal amount, DateOnly asOfDate, DateTime recordedAtUtc, Guid? recordedByUserId)
    {
        if (amount < 0)
        {
            throw new DomainException("An opening balance cannot be negative.");
        }

        if (amount > MaxAmount)
        {
            throw new DomainException("The opening balance is too large. Check the amount.");
        }

        if (decimal.Round(amount, Money.AmountDecimals) != amount)
        {
            throw new DomainException("Enter the amount in rupees with at most 2 decimal places.");
        }

        if ((kind == OpeningBalanceKind.Bank) != (bankAccountId is { } id && id != Guid.Empty))
        {
            throw new DomainException("A bank opening balance must name its bank account; a cash opening balance must not.");
        }

        BranchId = Check.Id(branchId, "branch");
        Kind = kind;
        BankAccountId = bankAccountId;
        Amount = Money.Round(amount);
        AsOfDate = asOfDate;
        RecordedAtUtc = recordedAtUtc;
        RecordedByUserId = recordedByUserId;
    }

    /// <summary>The branch whose cash (or bank account) this is.</summary>
    public Guid BranchId { get; private set; }
    public OpeningBalanceKind Kind { get; private set; }
    public Guid? BankAccountId { get; private set; }

    /// <summary>Amount in PKR (2 decimal places).</summary>
    public decimal Amount { get; private set; }

    /// <summary>The business date (Pakistan time) the balance applies to.</summary>
    public DateOnly AsOfDate { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }
    public Guid? RecordedByUserId { get; private set; }

    public static OpeningBalance ForCash(Guid branchId, decimal amount, DateOnly asOfDate, DateTime recordedAtUtc, Guid? recordedByUserId) =>
        new(branchId, OpeningBalanceKind.Cash, null, amount, asOfDate, recordedAtUtc, recordedByUserId);

    public static OpeningBalance ForBank(Guid branchId, Guid bankAccountId, decimal amount, DateOnly asOfDate, DateTime recordedAtUtc, Guid? recordedByUserId) =>
        new(branchId, OpeningBalanceKind.Bank, bankAccountId, amount, asOfDate, recordedAtUtc, recordedByUserId);
}

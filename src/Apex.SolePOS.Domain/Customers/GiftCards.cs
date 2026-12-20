using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Customers;

public enum GiftCardStatus
{
    Active = 0,
    Blocked = 1,
}

/// <summary>A prepaid gift card. The balance is the sum of its <see cref="GiftCardTransaction"/> rows and is kept here for speed.</summary>
public sealed class GiftCard : AuditableEntity
{
    public const int NumberMaxLength = 30;
    public const int CardNumberMaxLength = NumberMaxLength;

    private GiftCard()
    {
        CardNumber = string.Empty;
    }

    public GiftCard(Guid organizationId, string cardNumber, DateOnly issuedOn, DateOnly? expiresOn, Guid? customerId)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        CardNumber = Check.Required(cardNumber, NumberMaxLength, "Gift card number").ToUpperInvariant();
        IssuedOn = issuedOn;
        ExpiresOn = Check.EndNotBeforeStart(issuedOn, expiresOn, "A gift card");
        CustomerId = Check.OptionalId(customerId);
        Status = GiftCardStatus.Active;
    }

    public Guid OrganizationId { get; private set; }
    public string CardNumber { get; private set; }
    public Guid? CustomerId { get; private set; }
    public DateOnly IssuedOn { get; private set; }
    public DateOnly? ExpiresOn { get; private set; }
    public GiftCardStatus Status { get; private set; }
    public decimal Balance { get; private set; }

    /// <summary>Changes the balance together with a ledger row (saved in the same transaction).</summary>
    public GiftCardTransaction Record(GiftCardTransactionType type, decimal amount, DateTime occurredAtUtc, Guid? saleId, Guid? userId, Guid? transactionId = null)
    {
        Check.PositiveAmount(amount, "Amount");
        if (Status != GiftCardStatus.Active)
        {
            throw new DomainException("This gift card is blocked.");
        }

        var change = type is GiftCardTransactionType.Issue or GiftCardTransactionType.TopUp or GiftCardTransactionType.Refund ? amount : -amount;
        if (Balance + change < 0)
        {
            throw new DomainException("The gift card does not have enough balance.");
        }

        Balance += change;
        return new GiftCardTransaction(Id, type, change, Balance, occurredAtUtc, saleId, userId, transactionId);
    }

    public void SetStatus(GiftCardStatus status) => Status = Check.Defined(status, "status");
}

public enum GiftCardTransactionType
{
    Issue = 0,
    TopUp = 1,
    Redeem = 2,
    Refund = 3,
    Expire = 4,
}

/// <summary>A change of a gift card's balance (append-only ledger).</summary>
public sealed class GiftCardTransaction : Entity, IAppendOnly
{
    private GiftCardTransaction()
    {
    }

    internal GiftCardTransaction(Guid giftCardId, GiftCardTransactionType type, decimal amountChange, decimal balanceAfter, DateTime occurredAtUtc, Guid? saleId, Guid? userId,
        Guid? id)
    {
        Id = id ?? Id;
        GiftCardId = giftCardId;
        Type = Check.Defined(type, "type");
        AmountChange = Check.SignedAmount(amountChange, "Amount");
        BalanceAfter = Check.Amount(balanceAfter, "Balance");
        OccurredAtUtc = occurredAtUtc;
        SaleId = Check.OptionalId(saleId);
        UserId = userId;
    }

    public Guid GiftCardId { get; private set; }
    public GiftCardTransactionType Type { get; private set; }

    /// <summary>Added (+) or used (−).</summary>
    public decimal AmountChange { get; private set; }
    public decimal BalanceAfter { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public Guid? SaleId { get; private set; }
    public Guid? UserId { get; private set; }
}

using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Customers;

public enum DiscountType
{
    Percentage = 0,
    FixedAmount = 1,
}

public enum PromotionScope
{
    WholeBill = 0,
    Category = 1,
    Brand = 2,
    Product = 3,
}

/// <summary>A discount campaign (for example 20% off all ladies' sandals during Eid), valid between two dates.</summary>
public sealed class Promotion : SoftDeletableEntity
{
    public const int NameMaxLength = 100;

    private Promotion()
    {
        Name = string.Empty;
    }

    public Promotion(Guid organizationId, string name, DiscountType discountType, decimal discountValue, PromotionScope scope, Guid? scopeTargetId,
        DateOnly startsOn, DateOnly endsOn)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Name = Check.Required(name, NameMaxLength, "Promotion name");
        DiscountType = Check.Defined(discountType, "discount type");
        DiscountValue = discountType == DiscountType.Percentage ? Check.Percent(discountValue, "Discount") : Check.PositiveAmount(discountValue, "Discount");
        Scope = Check.Defined(scope, "scope");
        ScopeTargetId = Check.OptionalId(scopeTargetId);
        if ((Scope == PromotionScope.WholeBill) != (ScopeTargetId is null))
        {
            throw new DomainException("Choose what the promotion applies to.");
        }

        StartsOn = startsOn;
        EndsOn = Check.EndNotBeforeStart(startsOn, endsOn, "A promotion") ?? endsOn;
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public Guid? BranchId { get; private set; }
    public string Name { get; private set; }
    public DiscountType DiscountType { get; private set; }

    /// <summary>Percent (0–100) or a rupee amount, depending on <see cref="DiscountType"/>.</summary>
    public decimal DiscountValue { get; private set; }
    public PromotionScope Scope { get; private set; }

    /// <summary>The category, brand or product, when the scope is not the whole bill.</summary>
    public Guid? ScopeTargetId { get; private set; }
    public decimal MinimumBillAmount { get; private set; }
    public DateOnly StartsOn { get; private set; }
    public DateOnly EndsOn { get; private set; }
    public bool IsActive { get; private set; }

    public void LimitTo(Guid? branchId, decimal minimumBillAmount)
    {
        BranchId = Check.OptionalId(branchId);
        MinimumBillAmount = Check.Amount(minimumBillAmount, "Minimum bill");
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>A coupon code that gives a discount, with an optional usage limit.</summary>
public sealed class Coupon : SoftDeletableEntity
{
    public const int CodeMaxLength = 30;

    private Coupon()
    {
        Code = string.Empty;
        NormalizedCode = string.Empty;
    }

    public Coupon(Guid organizationId, string code, DiscountType discountType, decimal discountValue, DateOnly startsOn, DateOnly endsOn, int? maxUses)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Code = Check.Required(code, CodeMaxLength, "Coupon code").ToUpperInvariant();
        NormalizedCode = Catalog.ArticleNumber.Normalize(Code);
        DiscountType = Check.Defined(discountType, "discount type");
        DiscountValue = discountType == DiscountType.Percentage ? Check.Percent(discountValue, "Discount") : Check.PositiveAmount(discountValue, "Discount");
        StartsOn = startsOn;
        EndsOn = Check.EndNotBeforeStart(startsOn, endsOn, "A coupon") ?? endsOn;
        MaxUses = maxUses is <= 0 ? throw new DomainException("The usage limit must be at least 1.") : maxUses;
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public Guid? PromotionId { get; private set; }
    public string Code { get; private set; }
    public string NormalizedCode { get; private set; }
    public DiscountType DiscountType { get; private set; }
    public decimal DiscountValue { get; private set; }
    public DateOnly StartsOn { get; private set; }
    public DateOnly EndsOn { get; private set; }
    public int? MaxUses { get; private set; }
    public int TimesUsed { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>Counts one use; the row version prevents two tills from using the last remaining use at once.</summary>
    public void Use()
    {
        if (MaxUses is { } max && TimesUsed >= max)
        {
            throw new DomainException("This coupon has already been used the maximum number of times.");
        }

        TimesUsed++;
    }

    public void SetActive(bool active) => IsActive = active;
}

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

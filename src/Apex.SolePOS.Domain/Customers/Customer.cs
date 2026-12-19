using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Customers;

/// <summary>A registered customer (for loyalty points, credit and purchase history). Walk-in sales need no customer.</summary>
public sealed class Customer : SoftDeletableEntity
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 150;
    public const int PhoneMaxLength = 30;
    public const int EmailMaxLength = 150;
    public const int AddressMaxLength = 300;

    private Customer()
    {
        Code = string.Empty;
        NormalizedCode = string.Empty;
        Name = string.Empty;
    }

    public Customer(Guid organizationId, string code, string name, string? phone)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Code = Check.Required(code, CodeMaxLength, "Customer code").ToUpperInvariant();
        NormalizedCode = Check.NormalizeKey(Code);
        Name = Check.Required(name, NameMaxLength, "Customer name");
        SetPhone(phone);
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public string Code { get; private set; }
    public string NormalizedCode { get; private set; }
    public string Name { get; private set; }
    public string? Phone { get; private set; }

    /// <summary>Digits only, for searching by phone ("0300-1234567" = "03001234567").</summary>
    public string? NormalizedPhone { get; private set; }
    public string? Email { get; private set; }
    public string? Address { get; private set; }
    public DateOnly? BirthDate { get; private set; }

    /// <summary>Maximum unpaid balance allowed on account (0 = cash customer).</summary>
    public decimal CreditLimit { get; private set; }

    /// <summary>The ledger account for amounts the customer owes.</summary>
    public Guid? ReceivableAccountId { get; private set; }
    public bool IsActive { get; private set; }

    public void SetPhone(string? phone)
    {
        Phone = Check.Optional(phone, PhoneMaxLength, "Phone");
        var digits = Phone is null ? null : new string(Phone.Where(char.IsAsciiDigit).ToArray());
        NormalizedPhone = string.IsNullOrEmpty(digits) ? null : digits;
    }

    public void SetDetails(string name, string? email, string? address, DateOnly? birthDate)
    {
        Name = Check.Required(name, NameMaxLength, "Customer name");
        Email = Check.Optional(email, EmailMaxLength, "Email");
        Address = Check.Optional(address, AddressMaxLength, "Address");
        BirthDate = birthDate;
    }

    public void SetCredit(decimal creditLimit, Guid? receivableAccountId)
    {
        CreditLimit = Check.Amount(creditLimit, "Credit limit");
        ReceivableAccountId = Check.OptionalId(receivableAccountId);
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>Money received from a customer against their account balance. Unique idempotency key against double posting.</summary>
public sealed class CustomerPayment : PostableDocument
{
    public const int ReferenceMaxLength = 100;

    private CustomerPayment()
    {
    }

    public CustomerPayment(Guid branchId, Guid customerId, Guid paymentMethodId, Guid? cashierShiftId, decimal amount, DateOnly paymentDate, string? reference, Guid idempotencyKey)
        : base(branchId)
    {
        CustomerId = Check.Id(customerId, "customer");
        PaymentMethodId = Check.Id(paymentMethodId, "payment method");
        CashierShiftId = Check.OptionalId(cashierShiftId);
        Amount = Check.PositiveAmount(amount, "Amount");
        PaymentDate = paymentDate;
        Reference = Check.Optional(reference, ReferenceMaxLength, "Reference");
        IdempotencyKey = Check.Id(idempotencyKey, "payment key");
    }

    public Guid CustomerId { get; private set; }
    public Guid PaymentMethodId { get; private set; }
    public Guid? CashierShiftId { get; private set; }
    public decimal Amount { get; private set; }
    public DateOnly PaymentDate { get; private set; }
    public string? Reference { get; private set; }
    public Guid IdempotencyKey { get; private set; }

    /// <summary>The drawer entry of cash put into the till; the payment has the accounts entry, the drawer entry has none.</summary>
    public Guid? CashMovementId { get; private set; }

    public void SetCashMovement(Guid movementId)
    {
        EnsureDraft();
        CashMovementId = Check.Id(movementId, "cash entry");
    }

    protected override void ValidateForPosting()
    {
    }
}

public enum LoyaltyTransactionType
{
    Earned = 0,
    Redeemed = 1,
    Expired = 2,
    Adjusted = 3,
    Reversed = 4,
}

/// <summary>Loyalty points earned or spent (append-only ledger; the balance is the sum).</summary>
public sealed class LoyaltyTransaction : Entity, IAppendOnly
{
    public const int NotesMaxLength = 200;

    private LoyaltyTransaction()
    {
    }

    public LoyaltyTransaction(Guid customerId, LoyaltyTransactionType type, int points, DateTime occurredAtUtc, Guid? saleId, Guid? saleReturnId,
        Guid? userId, string? notes = null)
    {
        CustomerId = Check.Id(customerId, "customer");
        Type = Check.Defined(type, "type");
        Points = points == 0 ? throw new DomainException("Points cannot be zero.") : points;
        OccurredAtUtc = occurredAtUtc;
        SaleId = Check.OptionalId(saleId);
        SaleReturnId = Check.OptionalId(saleReturnId);
        UserId = userId;
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
    }

    public Guid CustomerId { get; private set; }
    public LoyaltyTransactionType Type { get; private set; }

    /// <summary>Points added (+) or used (−).</summary>
    public int Points { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public Guid? SaleId { get; private set; }
    public Guid? SaleReturnId { get; private set; }
    public Guid? UserId { get; private set; }
    public string? Notes { get; private set; }
}

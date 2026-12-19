using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Customers;

/// <summary>How the shop sorts its customers. VIP customers can have a discount of their own (see the loyalty rules).</summary>
public enum CustomerCategory
{
    Regular = 0,
    Vip = 1,
    Wholesale = 2,
    Staff = 3,
}

/// <summary>A registered customer (for loyalty points, credit and purchase history). Walk-in sales need no customer.</summary>
public sealed class Customer : SoftDeletableEntity
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 150;
    public const int PhoneMaxLength = 30;
    public const int WhatsAppNumberMaxLength = PhoneMaxLength;
    public const int EmailMaxLength = 150;
    public const int AddressMaxLength = 300;
    public const int PreferredSizeMaxLength = 20;
    public const int MembershipNumberMaxLength = 30;
    public const int NotesMaxLength = 500;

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

    /// <summary>The WhatsApp number when it is not the phone number.</summary>
    public string? WhatsAppNumber { get; private set; }
    public string? Email { get; private set; }
    public string? Address { get; private set; }
    public DateOnly? BirthDate { get; private set; }

    /// <summary>The shoe size the customer usually takes ("38", "UK 8").</summary>
    public string? PreferredSize { get; private set; }
    public CustomerCategory Category { get; private set; }

    /// <summary>The number on the customer's loyalty card; null for a customer who did not join the loyalty programme.</summary>
    public string? MembershipNumber { get; private set; }
    public DateOnly? MemberSince { get; private set; }
    public string? Notes { get; private set; }

    /// <summary>When the customer agreed to receive messages (reminders); null when they did not.</summary>
    public DateTime? MessagesAllowedAtUtc { get; private set; }

    /// <summary>When a payment reminder was last prepared for the customer (the shop cannot know whether it arrived).</summary>
    public DateTime? LastReminderAtUtc { get; private set; }

    /// <summary>Loyalty points the customer has now: the sum of the <see cref="LoyaltyTransaction"/> rows, kept here for speed.</summary>
    public int PointsBalance { get; private set; }

    /// <summary>Points earned by buying, less those taken back for returned items: decides the membership level.</summary>
    public int PointsEarned { get; private set; }

    /// <summary>Maximum unpaid balance allowed on account (0 = cash customer).</summary>
    public decimal CreditLimit { get; private set; }

    /// <summary>The ledger account for amounts the customer owes.</summary>
    public Guid? ReceivableAccountId { get; private set; }
    public bool IsActive { get; private set; }

    public bool IsMember => MembershipNumber is not null;
    public bool AllowsMessages => MessagesAllowedAtUtc is not null;

    /// <summary>The number for WhatsApp: its own, or the phone number.</summary>
    public string? WhatsApp => WhatsAppNumber ?? Phone;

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

    public void SetProfile(string? whatsAppNumber, string? preferredSize, CustomerCategory category, string? notes)
    {
        WhatsAppNumber = Check.Optional(whatsAppNumber, WhatsAppNumberMaxLength, "WhatsApp number");
        PreferredSize = Check.Optional(preferredSize, PreferredSizeMaxLength, "Shoe size");
        Category = Check.Defined(category, "customer category");
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
    }

    /// <summary>Joins the loyalty programme, changes the card number, or (null) leaves the programme. Points already earned stay.</summary>
    public void SetMembership(string? number, DateOnly today)
    {
        MembershipNumber = Check.Optional(number, MembershipNumberMaxLength, "Membership number")?.ToUpperInvariant();
        MemberSince = MembershipNumber is null ? null : MemberSince ?? today;
    }

    /// <summary>Records that the customer agreed to receive messages, or that they no longer want any.</summary>
    public void AllowMessages(bool allowed, DateTime nowUtc) => MessagesAllowedAtUtc = allowed ? MessagesAllowedAtUtc ?? nowUtc : null;

    public void MarkReminded(DateTime nowUtc) => LastReminderAtUtc = nowUtc;

    /// <summary>
    /// Changes the points together with a ledger row (saved in the same transaction). Points taken back for returned
    /// items can leave the customer below zero when they were already spent; every other use needs enough points.
    /// </summary>
    public LoyaltyTransaction RecordPoints(LoyaltyTransactionType type, int points, DateTime occurredAtUtc, DateOnly? expiresOn, Guid? saleId, Guid? saleReturnId,
        Guid? userId, string? notes, Guid? transactionId = null)
    {
        var balance = checked(PointsBalance + points);
        if (points < 0 && balance < 0 && type != LoyaltyTransactionType.Reversed)
        {
            throw new DomainException($"{Name} does not have enough points.");
        }

        var row = new LoyaltyTransaction(Id, type, points, balance, occurredAtUtc, expiresOn, saleId, saleReturnId, userId, notes, transactionId);
        PointsBalance = balance;
        if (type is LoyaltyTransactionType.Earned or LoyaltyTransactionType.Reversed)
        {
            PointsEarned = Math.Max(PointsEarned + points, 0);
        }

        return row;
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

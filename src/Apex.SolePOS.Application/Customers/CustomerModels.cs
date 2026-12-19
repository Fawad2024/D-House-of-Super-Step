using Apex.SolePOS.Domain.Customers;

namespace Apex.SolePOS.Application.Customers;

public enum CustomerFilter
{
    All = 0,
    Members = 1,
    Vip = 2,
    Wholesale = 3,
    Staff = 4,

    /// <summary>Customers who owe the shop.</summary>
    Owing = 5,

    /// <summary>Customers who owe more than their credit limit.</summary>
    OverLimit = 6,
    SwitchedOff = 7,
}

/// <param name="Balance">What the customer owes; below zero it is credit in hand.</param>
public sealed record CustomerListItem(Guid Id, string Code, string Name, string? Phone, CustomerCategory Category, string? MembershipNumber, string? Level, int Points,
    decimal Balance, decimal CreditLimit, bool IsActive);

/// <param name="Id">Null for a new customer.</param>
/// <param name="MembershipNumber">The number on the card; empty with <paramref name="IsMember"/> = the system makes one up.</param>
/// <param name="OpeningBalance">Only for a new customer: what they owed before the system (below zero: credit in hand).</param>
public sealed record SaveCustomerRequest(
    Guid? Id,
    string? Name,
    string? Phone,
    string? WhatsAppNumber = null,
    string? Email = null,
    string? Address = null,
    string? PreferredSize = null,
    bool IsMember = false,
    string? MembershipNumber = null,
    CustomerCategory Category = CustomerCategory.Regular,
    decimal CreditLimit = 0,
    string? Notes = null,
    bool AllowsMessages = false,
    decimal OpeningBalance = 0);

public sealed record CustomerPurchase(Guid SaleId, DateTime AtUtc, string Number, int Pieces, decimal Total, decimal OnCredit, string Items);

public sealed record CustomerReturn(Guid Id, DateTime AtUtc, string Number, string SaleNumber, int Pieces, decimal Value, string Items);

/// <summary>An article the customer buys; returned pieces are not counted.</summary>
public sealed record FavouriteArticle(Guid ProductId, string ArticleNumber, string Name, int Pieces, string Sizes, DateOnly LastBought);

/// <summary>Everything the shop knows about one customer.</summary>
public sealed record CustomerProfile(
    Guid Id,
    string Code,
    SaveCustomerRequest Details,
    DateOnly? MemberSince,
    MemberBenefit Benefit,
    string? NextLevel,
    int Points,
    decimal PointsValue,
    int UsablePoints,
    int PointsExpiringSoon,
    decimal Balance,
    bool HasOpeningBalance,
    DateTime? LastReminderAtUtc,
    bool IsActive)
{
    public IReadOnlyList<CustomerPurchase> Purchases { get; init; } = [];
    public IReadOnlyList<CustomerReturn> Returns { get; init; } = [];
    public IReadOnlyList<FavouriteArticle> Favourites { get; init; } = [];

    /// <summary>All purchases, also those older than the listed ones.</summary>
    public int PurchaseCount { get; init; }
    public decimal Bought { get; init; }
    public decimal Returned { get; init; }

    /// <summary>The size bought most often.</summary>
    public string? UsualSize { get; init; }

    public decimal AvailableCredit => Math.Max(Details.CreditLimit - Balance, 0);
    public decimal NetSpent => Bought - Returned;
}

/// <summary>
/// A message ready to be sent by a person. Nothing is sent by the system: WhatsApp opens with the text, and whether it
/// was sent or arrived is not known.
/// </summary>
/// <param name="Number">For WhatsApp, with the country code ("923001234567"); null when the customer has no usable number.</param>
public sealed record PreparedMessage(Guid CustomerId, string CustomerName, string? Number, string Text);

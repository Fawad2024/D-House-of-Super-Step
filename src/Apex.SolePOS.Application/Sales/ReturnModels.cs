using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Application.Sales;

/// <summary>
/// What the returns desk needs when it opens: the policy, the ways of paying back, where returned pieces go and what
/// the signed-in person may do (the screen uses the flags only to show or hide buttons; the service checks again).
/// </summary>
public sealed record ReturnDesk(
    ReturnPolicy Policy,
    IReadOnlyList<TillPaymentMethod> RefundMethods,
    IReadOnlyList<TillPaymentMethod> PaymentMethods,
    IReadOnlyList<string> Reasons,
    string LocationName,
    string DamagedLocationName,
    string? ReceiptPrinter)
{
    /// <summary>The shop's tax rules, for the new items of an exchange.</summary>
    public SaleTaxPolicy TaxPolicy { get; init; } = SaleTaxPolicy.Default;

    /// <summary>The offers running today, for the new items of an exchange.</summary>
    public IReadOnlyList<PromotionRule> Offers { get; init; } = [];
    public DateOnly Today { get; init; }
    public bool CanReturn { get; init; }
    public bool CanExchange { get; init; }
    public bool CanApproveRefunds { get; init; }
    public bool CanSeeAll { get; init; }
    public bool CanReprint { get; init; }
}

/// <summary>A sale found by invoice number, article, customer or date.</summary>
public sealed record ReturnSaleMatch(Guid SaleId, string Number, DateTime PostedAtUtc, string? Customer, string? Phone, int Pieces, int ReturnedPieces,
    decimal Total, string Cashier)
{
    public bool FullyReturned => ReturnedPieces >= Pieces;
}

public sealed record ReturnSearch(string? Text = null, DateOnly? From = null, DateOnly? To = null);

/// <summary>
/// One sold item with what is left to return. The value of pieces returned is worked out with
/// <see cref="SaleReturnLine.Share"/> from <see cref="NetAmount"/>, <see cref="ReturnedAmount"/> and the quantities,
/// exactly as the service does when it posts.
/// </summary>
public sealed record ReturnableLine(Guid SaleLineId, Guid VariantId, Guid ProductId, string ArticleNumber, string Name, string Item, int Sold, int Returned,
    decimal UnitPrice, decimal NetAmount, decimal ReturnedAmount, decimal TaxAmount, decimal ReturnedTax)
{
    public int Returnable => Sold - Returned;

    /// <summary>The value of <paramref name="quantity"/> more pieces.</summary>
    public decimal ValueOf(int quantity) => quantity <= 0 ? 0 : SaleReturnLine.Share(NetAmount, Sold, ReturnedAmount, Returned, quantity);

    /// <summary>What was paid for each of <paramref name="quantity"/> more pieces (together <see cref="ValueOf"/>).</summary>
    public IEnumerable<decimal> PiecesOf(int quantity) => PiecesOf(NetAmount, Sold, ReturnedAmount, Returned, quantity);

    internal static IEnumerable<decimal> PiecesOf(decimal netAmount, int sold, decimal returnedAmount, int returned, int quantity)
    {
        var before = 0m;
        for (var i = 1; i <= quantity; i++)
        {
            var until = SaleReturnLine.Share(netAmount, sold, returnedAmount, returned, i);
            yield return until - before;
            before = until;
        }
    }
}

/// <summary>An earlier return or exchange of the same sale.</summary>
public sealed record EarlierReturn(Guid ReturnId, string Number, DateTime PostedAtUtc, int Pieces, decimal Value, string How);

/// <summary>A posted sale with what can still be returned and what the policy says about it.</summary>
public sealed record ReturnableSale(
    Guid SaleId,
    string Number,
    DateTime PostedAtUtc,
    string Cashier,
    TillCustomer? Customer,
    decimal Total,
    IReadOnlyList<string> Payments,
    IReadOnlyList<ReturnableLine> Lines,
    IReadOnlyList<EarlierReturn> EarlierReturns,
    int DaysSinceSale,
    decimal MoneyRefundable,
    string? ReturnPeriodNote,
    string? ExchangePeriodNote)
{
    public bool WithinReturnPeriod => ReturnPeriodNote is null;
    public bool WithinExchangePeriod => ExchangePeriodNote is null;

    /// <summary>The points this sale used and gave, for working out what goes back.</summary>
    public SalePoints Points { get; init; } = SalePoints.None;
    public bool HasReturnable => Lines.Any(l => l.Returnable > 0);
}

/// <summary>Pieces of one sold item brought back.</summary>
public sealed record ReturnLineInput(Guid SaleLineId, int Quantity, ReturnCondition Condition, string? Reason);

/// <summary>
/// A return with a refund. <paramref name="RefundMethodId"/> is how the money goes back (cash, transfer, wallet, card
/// or customer credit); <paramref name="CustomerId"/> is needed for customer credit when the sale had no customer.
/// </summary>
public sealed record ReturnRequest(Guid IdempotencyKey, Guid SaleId, IReadOnlyList<ReturnLineInput> Lines, Guid? RefundMethodId, string? RefundReference,
    Guid? CustomerId, string? Notes)
{
    public ManagerApprovalRequest? Approval { get; init; }
}

/// <summary>
/// An exchange: returned pieces and the new items in one step. The value of the returned pieces pays for the new
/// items; <see cref="CompleteSaleRequest.Payments"/> of <paramref name="NewSale"/> pay any extra; when the new items
/// cost less, the rest goes back with <paramref name="RefundMethodId"/>. The new sale's key is worked out from
/// <paramref name="IdempotencyKey"/>.
/// </summary>
public sealed record ExchangeRequest(Guid IdempotencyKey, Guid SaleId, IReadOnlyList<ReturnLineInput> Lines, CompleteSaleRequest NewSale, Guid? RefundMethodId,
    string? RefundReference, string? Notes)
{
    public ManagerApprovalRequest? Approval { get; init; }
}

/// <summary>What a posted return or exchange did.</summary>
public sealed record ReturnResult(
    Guid ReturnId,
    string Number,
    int Pieces,
    decimal Value,
    decimal RefundPaid,
    string? RefundMethod,
    decimal ExchangeCredit,
    Guid? NewSaleId,
    string? NewSaleNumber,
    string? ExchangeNumber,
    decimal NewSaleTotal,
    decimal CustomerPaid,
    decimal Change,
    bool AlreadyRecorded)
{
    public bool IsExchange => NewSaleId is not null;

    /// <summary>Points given back because they had paid for the returned items, and the value they cover.</summary>
    public int PointsBack { get; init; }
    public decimal PointsBackValue { get; init; }

    /// <summary>Points the returned items had earned.</summary>
    public int PointsTakenBack { get; init; }
}

public sealed record ReturnReceiptLine(string ArticleNumber, string Name, string Item, int Quantity, decimal Amount, string Condition, string? Reason)
{
    public string? Size { get; init; }
    public string? Colour { get; init; }
}

/// <summary>Everything a return or exchange receipt shows. For an exchange <see cref="NewSale"/> holds the new items.</summary>
public sealed record ReturnReceiptData(
    Guid ReturnId,
    string Number,
    string OriginalNumber,
    DateTime OriginalPostedAtUtc,
    DateTime PostedAtUtc,
    string Cashier,
    string? Customer,
    string? CustomerPhone,
    IReadOnlyList<ReturnReceiptLine> Lines,
    decimal Value,
    decimal Tax,
    decimal ExchangeCredit,
    decimal RefundPaid,
    string? RefundMethod,
    string? RefundReference,
    string? ApprovedBy,
    string? Notes,
    string? ExchangeNumber,
    ReceiptData? NewSale,
    bool IsReprint)
{
    public int Pieces => Lines.Sum(l => l.Quantity);

    public int PointsBack { get; init; }
    public decimal PointsBackValue { get; init; }
    public int PointsTakenBack { get; init; }

    /// <summary>The customer's points after the return; null when it moved no points.</summary>
    public int? PointsBalance { get; init; }

    /// <summary>The shop's details printed on the receipt: those of the day of the return (<c>ReceiptSnapshots</c>).</summary>
    public BusinessDetails? Business { get; init; }

    /// <summary>The branch the return was taken at.</summary>
    public string? Branch => Business?.BranchName;

    /// <summary>New items less the returned value: positive when the customer paid more.</summary>
    public decimal Difference => NewSale is null ? -RefundPaid : NewSale.Total - Value;
}

public sealed record ReturnQuery(DateOnly? From = null, DateOnly? To = null, string? Search = null, int Take = 500);

/// <summary>A return or exchange in the history.</summary>
public sealed record ReturnListItem(
    Guid Id,
    string Number,
    DateTime PostedAtUtc,
    string OriginalNumber,
    string? ExchangeNumber,
    string? NewSaleNumber,
    string? Customer,
    string Cashier,
    int Pieces,
    decimal Value,
    decimal RefundPaid,
    decimal ExchangeCredit,
    string How,
    string Reasons,
    string? ApprovedBy);

/// <summary>A total in the returns report (by way of refund, reason, condition or article).</summary>
public sealed record ReturnTotal(string Name, int Count, int Pieces, decimal Amount);

/// <summary>
/// Refund history and the returns report for a period. <see cref="ReturnRatePercent"/> is pieces returned ÷ pieces
/// sold in the period; <see cref="CostReturned"/> only for people who may see costs.
/// </summary>
public sealed record ReturnReport(
    IReadOnlyList<ReturnListItem> Returns,
    bool OnlyOwnToday,
    int Count,
    int Exchanges,
    int Pieces,
    decimal Value,
    decimal RefundedMoney,
    decimal RefundedToAccounts,
    decimal ExchangedValue,
    decimal? ReturnRatePercent,
    decimal? CostReturned,
    IReadOnlyList<ReturnTotal> ByRefund,
    IReadOnlyList<ReturnTotal> ByReason,
    IReadOnlyList<ReturnTotal> ByCondition,
    IReadOnlyList<ReturnTotal> ByArticle);

using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.Application.Sales;

/// <summary>How many notes of one value were counted.</summary>
public sealed record CashNoteCount(decimal Denomination, int Quantity)
{
    public decimal Amount => Domain.Common.Money.Round(Denomination * Quantity);
}

/// <summary>Cash counted by hand: note by note (optional) plus coins and other notes, or just the total in <see cref="OtherAmount"/>.</summary>
public sealed record CashCountInput(IReadOnlyList<CashNoteCount> Notes, decimal OtherAmount)
{
    public static CashCountInput Total(decimal amount) => new([], amount);

    public decimal Sum => (Notes?.Sum(n => n.Amount) ?? 0m) + OtherAmount;
}

public sealed record OpenShiftRequest(CashCountInput Count, string? Notes = null);

public sealed record CloseShiftRequest(Guid ShiftId, CashCountInput Count, string? Notes = null)
{
    /// <summary>A manager's approval of a cash difference above the shop's limit.</summary>
    public ManagerApprovalRequest? Approval { get; init; }
}

/// <summary>
/// The outgoing cashier counts the drawer and hands it to the incoming cashier, who confirms with their own username
/// and password: the shift closes with that count and a new shift opens for them with the same cash.
/// </summary>
public sealed record HandOverShiftRequest(Guid ShiftId, CashCountInput Count, string IncomingUsername, string IncomingPassword, string? Notes = null)
{
    public ManagerApprovalRequest? Approval { get; init; }
}

/// <summary>Cash put into or taken out of the drawer outside a sale. The till creates the key when the form opens.</summary>
public sealed record CashMovementRequest(Guid IdempotencyKey, CashMovementType Type, decimal Amount, string? Reason, string? Reference = null)
{
    public ManagerApprovalRequest? Approval { get; init; }
}

public sealed record ReverseCashMovementRequest(Guid IdempotencyKey, Guid MovementId, string? Reason)
{
    public ManagerApprovalRequest? Approval { get; init; }
}

/// <summary>What the Cash and Shifts page shows for this computer's counter.</summary>
/// <param name="CounterName">Null when this computer is not set up as a counter (no shift can be opened here).</param>
/// <param name="Shift">The shift open on this counter, if any.</param>
/// <param name="SuggestedOpening">The cash counted when the counter's last shift closed (what should still be in the drawer).</param>
public sealed record CashDesk(
    string? CounterName,
    CashPolicy Policy,
    ShiftReport? Shift,
    decimal? SuggestedOpening,
    string? LastShiftNumber,
    Guid? LastShiftId)
{
    public bool CanOpenShift { get; init; }

    /// <summary>The counter this computer can be set up as by the signed-in person; null when it already is one or they may not.</summary>
    public string? CounterToUse { get; init; }
    public bool CanApprove { get; init; }
    public bool CanSeeReports { get; init; }

    /// <summary>True when the signed-in person may close or hand over the open shift (their own, or any with "Approve cash").</summary>
    public bool CanCloseShift { get; init; }

    /// <summary>The receipt printer chosen in Settings (shift reports print there) and whether a cash drawer is connected to it.</summary>
    public string? ReceiptPrinter { get; init; }
    public bool CashDrawer { get; init; }

    /// <summary>The ESC/POS command that opens the drawer.</summary>
    public Hardware.CashDrawerCommand DrawerCommand { get; init; }
}

/// <summary>A shift with its cash arithmetic.</summary>
public sealed record ShiftSummary(
    Guid Id,
    string Number,
    string Counter,
    Guid CashierUserId,
    string Cashier,
    ShiftStatus Status,
    DateOnly BusinessDate,
    DateTime OpenedAtUtc,
    DateTime? ClosedAtUtc,
    DrawerTotals Totals,
    decimal? CountedCash,
    decimal? Difference,
    decimal? OpeningDifference,
    string? ClosedBy,
    string? ApprovedBy,
    string? Notes,
    string? PreviousShift,
    string? NextShift)
{
    public bool IsOpen => Status == ShiftStatus.Open;

    /// <summary>Cash expected now (open shift) or at closing.</summary>
    public decimal Expected => Totals.Expected;
}

/// <summary>Takings of one way of paying: received for sales and paid back for returns.</summary>
public sealed record PaymentMethodLine(string Method, PaymentKind Kind, int Payments, decimal Received, decimal Refunded)
{
    public decimal Net => Received - Refunded;
}

public sealed record CashMovementItem(
    Guid Id,
    DateTime OccurredAtUtc,
    CashMovementType Type,
    decimal Amount,
    decimal DrawerEffect,
    string Reason,
    string? Reference,
    string RecordedBy,
    string? ApprovedBy,
    bool IsReversal,
    bool IsReversed)
{
    public string TypeText => CashText.Of(Type) + (IsReversal ? " (correction)" : string.Empty);
}

public sealed record CashCountView(CashCountPurpose Purpose, DateTime CountedAtUtc, string CountedBy, IReadOnlyList<CashNoteCount> Notes, decimal OtherAmount,
    decimal Total);

/// <summary>The current shift report or, once closed, the final closing report.</summary>
public sealed record ShiftReport(
    ShiftSummary Shift,
    IReadOnlyList<PaymentMethodLine> Payments,
    int Sales,
    int Pieces,
    decimal SalesTotal,
    int Returns,
    decimal ReturnsValue,
    IReadOnlyList<CashMovementItem> Movements,
    CashCountView? OpeningCount,
    CashCountView? ClosingCount);

public sealed record ShiftListItem(
    Guid Id,
    string Number,
    string Counter,
    string Cashier,
    DateOnly BusinessDate,
    DateTime OpenedAtUtc,
    DateTime? ClosedAtUtc,
    ShiftStatus Status,
    decimal Opening,
    decimal Expected,
    decimal? Counted,
    decimal? Difference,
    string? ApprovedBy);

/// <summary>One day of the daily cash collection (shifts by the day they opened).</summary>
public sealed record DailyCashLine(
    DateOnly Date,
    int Shifts,
    int OpenShifts,
    decimal Opening,
    decimal CashSales,
    decimal CashRefunds,
    decimal OtherCashIn,
    decimal OtherCashOut,
    decimal Expected,
    decimal Counted,
    decimal Difference);

public sealed record CashierPerformanceLine(
    Guid UserId,
    string Cashier,
    int Shifts,
    int Sales,
    int Pieces,
    decimal SalesTotal,
    int Returns,
    decimal ReturnsValue,
    decimal Shortages,
    decimal Excesses)
{
    public decimal AverageBill => Sales == 0 ? 0m : Domain.Common.Money.Round(SalesTotal / Sales);
}

/// <summary>A cash difference: at a closing count, or between a closing and the next opening of the same counter.</summary>
public sealed record CashDiscrepancyLine(
    Guid ShiftId,
    string Shift,
    string Counter,
    string Cashier,
    DateTime CountedAtUtc,
    bool AtOpening,
    decimal Expected,
    decimal Counted,
    string? ApprovedBy,
    string? Notes)
{
    public decimal Difference => Counted - Expected;
}

/// <summary>Cash reports for a period (by business date).</summary>
public sealed record CashReport(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<ShiftListItem> Shifts,
    IReadOnlyList<DailyCashLine> Daily,
    IReadOnlyList<PaymentMethodLine> Payments,
    IReadOnlyList<CashierPerformanceLine> Cashiers,
    IReadOnlyList<CashDiscrepancyLine> Discrepancies)
{
    public decimal TotalShortage => Discrepancies.Where(d => d.Difference < 0).Sum(d => d.Difference);
    public decimal TotalExcess => Discrepancies.Where(d => d.Difference > 0).Sum(d => d.Difference);
}

/// <summary>Plain names for the screens and printouts.</summary>
public static class CashText
{
    public static string Of(CashMovementType type) => type switch
    {
        CashMovementType.Deposit => "Cash added",
        CashMovementType.Withdrawal => "Cash taken out",
        CashMovementType.Receipt => "Other cash received",
        CashMovementType.Expense => "Expense paid",
        CashMovementType.PettyCash => "To petty cash",
        CashMovementType.BankDeposit => "Bank deposit",
        CashMovementType.FromAccounts => "Received through Accounts",
        CashMovementType.SupplierPayment => "Paid to a supplier",
        _ => type.ToString(),
    };

    /// <summary>
    /// How the expected cash is made up, line by line, for the screen and the printed report: each line with its effect
    /// on the drawer (negative takes cash out). Cash in and out that did not happen in the shift is left out.
    /// </summary>
    public static IReadOnlyList<(string Label, decimal Amount)> DrawerLines(DrawerTotals totals)
    {
        ArgumentNullException.ThrowIfNull(totals);
        var lines = new List<(string, decimal)> { ("Opening cash", totals.Opening), ("Cash sales (after change)", totals.CashSales) };
        foreach (var (label, amount) in new[]
        {
            ("Cash refunds", -totals.CashRefunds),
            ("Other cash received", totals.Receipts),
            ("Received through Accounts", totals.FromAccounts),
            ("Cash added", totals.Deposits),
            ("Expenses paid", -totals.Expenses),
            ("To petty cash", -totals.PettyCash),
            ("Cash taken out", -totals.Withdrawals),
            ("Bank deposits", -totals.BankDeposits),
            ("Paid to suppliers", -totals.SupplierPayments),
        })
        {
            if (amount != 0)
            {
                lines.Add((label, amount));
            }
        }

        return lines;
    }

    /// <summary>"Exact", "Rs 200 short" or "Rs 50 over".</summary>
    public static string Difference(decimal difference) =>
        difference == 0 ? "Exact" : difference < 0 ? $"{TillMath.Rs(-difference)} short" : $"{TillMath.Rs(difference)} over";

    /// <summary>The reason recorded when none is typed (expenses and other receipts must say what they were for).</summary>
    public static string? DefaultReason(CashMovementType type) => type switch
    {
        CashMovementType.Deposit => "Cash added to the drawer",
        CashMovementType.Withdrawal => "Cash taken out by the owner",
        CashMovementType.PettyCash => "Moved to petty cash",
        CashMovementType.BankDeposit => "Taken to the bank",
        _ => null,
    };
}

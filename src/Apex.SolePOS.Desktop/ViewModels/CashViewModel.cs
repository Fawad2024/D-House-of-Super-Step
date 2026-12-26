using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Sales;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>One note value of a cash count: how many notes were counted.</summary>
public sealed partial class CashCountRow(decimal denomination) : ObservableObject
{
    public decimal Denomination { get; } = denomination;
    public string Label => TillMath.Rs(Denomination);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Quantity), nameof(AmountText), nameof(IsValid))]
    private string _quantityText = string.Empty;

    /// <summary>Null when the text is not a whole number of notes.</summary>
    public int? Quantity => string.IsNullOrWhiteSpace(QuantityText)
        ? 0
        : int.TryParse(QuantityText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) && quantity <= CashCount.MaxPieces ? quantity : null;

    public bool IsValid => Quantity is not null;
    public decimal Amount => (Quantity ?? 0) * Denomination;
    public string AmountText => Quantity is > 0 ? TillMath.Rs(Amount) : string.Empty;
}

public sealed record CashTypeOption(CashMovementType Type, string Text, string Hint);

public sealed record CashSummaryLine(string Label, string Value, bool IsTotal = false);

public sealed record CashMovementRow(CashMovementItem Item, string When)
{
    public string AmountText => (Item.DrawerEffect < 0 ? "− " : "+ ") + TillMath.Rs(Math.Abs(Item.DrawerEffect));
    public string Detail => Item.Reason + (Item.Reference is { } reference ? $" · {reference}" : string.Empty);
    public string ByText => Item.RecordedBy + (Item.ApprovedBy is { } approver ? $" (approved by {approver})" : string.Empty);
    public string StateText => Item.IsReversed ? "Corrected" : string.Empty;
    public bool CanCorrect => !Item.IsReversal && !Item.IsReversed;
}

public sealed record CashPaymentRow(PaymentMethodLine Line)
{
    public string ReceivedText => TillMath.Rs(Line.Received);
    public string RefundedText => Line.Refunded > 0 ? TillMath.Rs(Line.Refunded) : string.Empty;
    public string NetText => TillMath.Rs(Line.Net);
}

public sealed record CashShiftRow(ShiftListItem Item, string Opened, string Closed)
{
    public string OpeningText => TillMath.Rs(Item.Opening);
    public string ExpectedText => TillMath.Rs(Item.Expected);
    public string CountedText => Item.Counted is { } counted ? TillMath.Rs(counted) : "Still open";
    public string DifferenceText => Item.Difference is { } difference ? CashText.Difference(difference) : string.Empty;
}

public sealed record CashDailyRow(DailyCashLine Line)
{
    public string DateText => Line.Date.ToString("ddd dd-MMM-yyyy", CultureInfo.InvariantCulture);
    public string ShiftsText => Line.OpenShifts > 0 ? $"{Line.Shifts} ({Line.OpenShifts} open)" : Line.Shifts.ToString(CultureInfo.InvariantCulture);
    public string OpeningText => TillMath.Rs(Line.Opening);
    public string SalesText => TillMath.Rs(Line.CashSales);
    public string RefundsText => Line.CashRefunds > 0 ? TillMath.Rs(Line.CashRefunds) : string.Empty;
    public string InText => Line.OtherCashIn > 0 ? TillMath.Rs(Line.OtherCashIn) : string.Empty;
    public string OutText => Line.OtherCashOut > 0 ? TillMath.Rs(Line.OtherCashOut) : string.Empty;
    public string ExpectedText => TillMath.Rs(Line.Expected);
    public string CountedText => TillMath.Rs(Line.Counted);
    public string DifferenceText => CashText.Difference(Line.Difference);
}

public sealed record CashierRow(CashierPerformanceLine Line)
{
    public string SalesTotalText => TillMath.Rs(Line.SalesTotal);
    public string AverageText => TillMath.Rs(Line.AverageBill);
    public string ReturnsText => Line.Returns > 0 ? $"{Line.Returns} ({TillMath.Rs(Line.ReturnsValue)})" : string.Empty;
    public string ShortText => Line.Shortages < 0 ? TillMath.Rs(-Line.Shortages) : string.Empty;
    public string OverText => Line.Excesses > 0 ? TillMath.Rs(Line.Excesses) : string.Empty;
}

public sealed record CashDiscrepancyRow(CashDiscrepancyLine Line, string When)
{
    public string KindText => Line.AtOpening ? "At opening" : "At closing";
    public string ExpectedText => TillMath.Rs(Line.Expected);
    public string CountedText => TillMath.Rs(Line.Counted);
    public string DifferenceText => CashText.Difference(Line.Difference);
}

/// <summary>
/// Cash and shifts: open a shift by counting the drawer, record cash put in or taken out (expenses, petty cash, bank
/// deposits, owner's cash), see the cash expected now, close the shift with the counted cash (or hand it over to the next
/// cashier) and print the shift report; the Reports tab gives daily collection, payment methods, cashier performance and
/// cash differences. Everything works by hand: a cash drawer, if one is set up in Settings, is only opened as a help.
/// <see cref="IShiftService"/> checks every rule and permission again.
/// </summary>
public sealed partial class CashViewModel : PageViewModel
{
    private readonly DialogService _dialogs;
    private readonly IShiftService _shifts;
    private readonly ICashReportService _reports;
    private readonly IBusinessProfileService _business;
    private readonly SaleReceipts _receipts;
    private readonly DisplayTimeZone _timeZone;
    private Guid _cashKey = Guid.CreateVersion7();
    private Func<ManagerApprovalRequest?, Task<bool>>? _pending;
    private readonly ShellNavigator _navigator;
    private readonly TimeProvider _timeProvider;

    /// <summary>Opens the page with today's cash report.</summary>
    public const string TodayReportAction = "today";

    private readonly Application.Network.ITerminalService _terminals;
    private readonly DesktopDeployment _deployment;

    public CashViewModel(IShiftService shifts, ICashReportService reports, IBusinessProfileService business, SaleReceipts receipts, DisplayTimeZone timeZone,
        TimeProvider timeProvider, DialogService dialogs, ShellNavigator navigator, Application.Network.ITerminalService terminals, DesktopDeployment deployment)
    {
        _terminals = terminals;
        _deployment = deployment;
        _navigator = navigator;
        _timeProvider = timeProvider;
        _dialogs = dialogs;
        _shifts = shifts;
        _reports = reports;
        _business = business;
        _receipts = receipts;
        _timeZone = timeZone;
        var today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        _reportFrom = today.AddDays(-6);
        _reportTo = today;
        _selectedCashType = CashTypes[0];
    }

    public override string Title => "Cash and Shifts";

    public override string Subtitle => Desk switch
    {
        null => "Open and close shifts, count the cash.",
        { CounterName: null } => "This computer is not set up as a counter: shifts are opened on the counter computer.",
        { Shift: { } shift } => $"{Desk.CounterName} · shift {shift.Shift.Number} open since {_timeZone.Format(shift.Shift.OpenedAtUtc, "hh:mm tt")} ({shift.Shift.Cashier})",
        _ => $"{Desk.CounterName} · no shift open",
    };

    public override bool HasUnsavedChanges => !IsApprovalOpen && (IsClosing || (CashAmountText.Length > 0 && Shift is not null));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(Shift), nameof(Report), nameof(HasCounter), nameof(CanBecomeCounter), nameof(BecomeCounterText), nameof(CanSeeReports), nameof(PolicyText),
        nameof(ShowOpenForm), nameof(ShowCashForm), nameof(ShowCountPanel), nameof(ShowClosingForm), nameof(ShowClosed), nameof(ShowActions), nameof(ShowNoShift), nameof(HasReport),
        nameof(SuggestedText), nameof(NoShiftText), nameof(CanClose))]
    private CashDesk? _desk;

    [ObservableProperty] private int _selectedTab;

    /// <summary>The shift open on this counter.</summary>
    public ShiftReport? Shift => Desk?.Shift;

    /// <summary>The report shown on the left: the open shift, or the shift just closed.</summary>
    public ShiftReport? Report => ClosedReport ?? Shift;

    public bool HasReport => Report is not null;
    public bool HasCounter => Desk?.CounterName is not null;
    public bool CanBecomeCounter => Desk?.CounterToUse is not null;
    public string BecomeCounterText => $"Use this computer as {Desk?.CounterToUse}";
    public bool CanSeeReports => Desk?.CanSeeReports == true;
    public bool CanClose => Desk?.CanCloseShift == true;

    public string PolicyText => Desk?.Policy is not { } policy
        ? string.Empty
        : string.Join(" · ", new[]
        {
            policy.ShiftRequired ? "Sales need an open shift" : "Sales allowed without a shift",
            policy.DifferenceLimit > 0 ? $"differences above {TillMath.Rs(policy.DifferenceLimit)} need a manager" : "every cash difference needs a manager",
            policy.ExpenseApprovalLimit > 0 ? $"expenses above {TillMath.Rs(policy.ExpenseApprovalLimit)} need a manager" : "every expense needs a manager",
        });

    // ------------------------------------------------------------------ what the right-hand panel shows

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpenForm), nameof(ShowCashForm), nameof(ShowCountPanel), nameof(ShowClosingForm), nameof(ShowClosed), nameof(ShowActions), nameof(ShowNoShift))]
    private bool _isApprovalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCashForm), nameof(ShowCountPanel), nameof(ShowClosingForm), nameof(CountTitle), nameof(DifferenceText))]
    private bool _isClosing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Report), nameof(HasReport), nameof(ShowOpenForm), nameof(ShowClosed), nameof(ShowActions), nameof(ShowNoShift), nameof(ReportHeading))]
    private ShiftReport? _closedReport;

    public bool ShowOpenForm => !IsApprovalOpen && ClosedReport is null && Shift is null && Desk?.CanOpenShift == true;
    public bool ShowCashForm => !IsApprovalOpen && Shift is not null && !IsClosing && Desk?.CanOpenShift == true;
    public bool ShowClosingForm => !IsApprovalOpen && Shift is not null && IsClosing;
    public bool ShowCountPanel => ShowOpenForm || ShowClosingForm;
    public bool ShowClosed => !IsApprovalOpen && ClosedReport is not null;

    /// <summary>The right-hand panel is left out when the signed-in person has nothing to do there.</summary>
    public bool ShowActions => IsApprovalOpen || ShowOpenForm || ShowCashForm || ShowClosingForm || ShowClosed;
    public bool ShowNoShift => ClosedReport is null && Shift is null;

    public string NoShiftText => Desk switch
    {
        null => string.Empty,
        { CounterToUse: { } counter } => $"This computer is not set up as a counter yet, so no shift can be opened here. If the cash drawer is at this computer, make it {counter}.",
        { CounterName: null } => "This computer is not set up as a counter, so no shift can be opened here. If the cash drawer is at this computer, ask the owner to set it up on this page.",
        { CanOpenShift: false } => $"No shift is open on {Desk.CounterName}. A cashier opens one by counting the cash in the drawer.",
        _ => $"No shift is open on {Desk.CounterName}. Count the cash in the drawer to open one.",
    };

    public string? SuggestedText => Desk is { SuggestedOpening: { } amount, LastShiftNumber: { } last }
        ? $"Shift {last} closed with {TillMath.Rs(amount)} counted: that should still be in the drawer."
        : null;

    // ------------------------------------------------------------------ counting the cash

    public ObservableCollection<CashCountRow> CountRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountTotalText), nameof(DifferenceText))]
    private string _otherAmountText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountTotalText), nameof(DifferenceText))]
    private decimal _countTotal;

    public string CountTitle => IsClosing ? "Count the cash in the drawer" : "Count the opening cash";
    public string CountTotalText => TillMath.Rs(CountTotal);

    public string? DifferenceText => IsClosing && Shift is { } shift
        ? $"Expected {TillMath.Rs(shift.Shift.Expected)} · counted {TillMath.Rs(CountTotal)} · {CashText.Difference(CountTotal - shift.Shift.Expected)}"
        : null;

    [ObservableProperty] private string _countNotes = string.Empty;

    // ------------------------------------------------------------------ the open shift

    [ObservableProperty] private string _reportHeading = string.Empty;
    [ObservableProperty] private string _reportInfo = string.Empty;
    public ObservableCollection<CashSummaryLine> SummaryLines { get; } = [];
    public ObservableCollection<CashPaymentRow> Payments { get; } = [];
    public ObservableCollection<CashMovementRow> Movements { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CorrectCommand))]
    private CashMovementRow? _selectedMovement;

    [ObservableProperty] private string _correctionReason = string.Empty;

    // ------------------------------------------------------------------ cash in and out

    public IReadOnlyList<CashTypeOption> CashTypes { get; } =
    [
        new(CashMovementType.Expense, "Expense paid", "Tea, cleaning, repairs or other shop costs paid from the till."),
        new(CashMovementType.Receipt, "Other cash received", "Cash taken that is not a sale (for example empty cartons sold)."),
        new(CashMovementType.Deposit, "Cash added", "The owner or manager adds cash to the drawer, for example coins for change. Needs a manager."),
        new(CashMovementType.Withdrawal, "Cash taken out", "The owner takes cash out of the drawer. Needs a manager."),
        new(CashMovementType.PettyCash, "To petty cash", "Cash moved from the drawer to the petty cash box. Needs a manager."),
        new(CashMovementType.BankDeposit, "Bank deposit", "Cash taken to the bank. Type the deposit slip number. Needs a manager."),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CashHint), nameof(ReferenceLabel))]
    private CashTypeOption _selectedCashType;

    public string CashHint => SelectedCashType.Hint + (SelectedCashType.Type == CashMovementType.Expense && Desk?.Policy is { } policy
        ? policy.ExpenseApprovalLimit > 0 ? $" Above {TillMath.Rs(policy.ExpenseApprovalLimit)} a manager approves." : " A manager approves every expense."
        : string.Empty);

    public string ReferenceLabel => SelectedCashType.Type switch
    {
        CashMovementType.BankDeposit => "Deposit slip number",
        CashMovementType.Expense => "Paid to / bill number (optional)",
        _ => "Reference (optional)",
    };

    [ObservableProperty] private string _cashAmountText = string.Empty;
    [ObservableProperty] private string _cashReason = string.Empty;
    [ObservableProperty] private string _cashReference = string.Empty;

    // ------------------------------------------------------------------ hand-over

    [ObservableProperty] private string _incomingUsername = string.Empty;
    [ObservableProperty] private string _incomingPassword = string.Empty;

    // ------------------------------------------------------------------ manager approval

    [ObservableProperty] private string _approvalMessage = string.Empty;
    [ObservableProperty] private string _managerUsername = string.Empty;
    [ObservableProperty] private string _managerPassword = string.Empty;
    [ObservableProperty] private string _approvalReason = string.Empty;

    // ------------------------------------------------------------------ reports

    [ObservableProperty] private DateTime? _reportFrom;
    [ObservableProperty] private DateTime? _reportTo;
    [ObservableProperty] private string _reportSummary = string.Empty;
    public ObservableCollection<CashShiftRow> ReportShifts { get; } = [];
    public ObservableCollection<CashDailyRow> ReportDaily { get; } = [];
    public ObservableCollection<CashPaymentRow> ReportPayments { get; } = [];
    public ObservableCollection<CashierRow> ReportCashiers { get; } = [];
    public ObservableCollection<CashDiscrepancyRow> ReportDiscrepancies { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrintSelectedShiftCommand))]
    private CashShiftRow? _selectedShift;

    // ------------------------------------------------------------------ loading

    public override async Task LoadAsync()
    {
        var todayReport = _navigator.TakeAction(ModuleKeys.Cash) == TodayReportAction;
        await LoadDeskAsync();
        if (todayReport && CanSeeReports)
        {
            ReportFrom = ReportTo = _timeZone.ToLocal(_timeProvider.GetUtcNow().UtcDateTime).Date;
            SelectedTab = 1;
            await ShowReportsAsync();
        }
    }

    private async Task LoadDeskAsync()
    {
        if (HasUnsavedChanges)
        {
            return;
        }

        CashDesk? desk = null;
        if (!await RunAsync(async () => desk = await _shifts.GetDeskAsync(), StatusMessage))
        {
            return;
        }

        ApplyDesk(desk!);
    }

    public override void OnNavigatedFrom()
    {
        ManagerPassword = string.Empty;
        IncomingPassword = string.Empty;
    }

    private void ApplyDesk(CashDesk desk)
    {
        Desk = desk;
        OnPropertyChanged(nameof(CashHint));
        ShowReport(Report);
        if (Shift is null && !IsClosing)
        {
            ResetCount();
        }
    }

    private void ShowReport(ShiftReport? report)
    {
        SummaryLines.Clear();
        Payments.Clear();
        Movements.Clear();
        if (report is null)
        {
            ReportHeading = string.Empty;
            ReportInfo = string.Empty;
            return;
        }

        var shift = report.Shift;
        ReportHeading = shift.IsOpen ? $"Shift {shift.Number} · cash expected now {TillMath.Rs(shift.Expected)}" : $"Shift {shift.Number} closed";
        ReportInfo = $"{shift.Cashier} · opened {_timeZone.Format(shift.OpenedAtUtc, "dd-MMM hh:mm tt")}"
            + (shift.ClosedAtUtc is { } closed ? $" · closed {_timeZone.Format(closed, "dd-MMM hh:mm tt")} by {shift.ClosedBy}" : string.Empty)
            + (shift.PreviousShift is { } previous ? $" · taken over from {previous}" : string.Empty)
            + (shift.NextShift is { } next ? $" · handed over to {next}" : string.Empty)
            + $"\n{report.Sales} {(report.Sales == 1 ? "sale" : "sales")} ({report.Pieces} {(report.Pieces == 1 ? "piece" : "pieces")}) {TillMath.Rs(report.SalesTotal)}"
            + (report.Returns > 0 ? $" · {report.Returns} {(report.Returns == 1 ? "return" : "returns")} {TillMath.Rs(report.ReturnsValue)}" : string.Empty);
        foreach (var (label, amount) in CashText.DrawerLines(shift.Totals))
        {
            SummaryLines.Add(new(label, (amount < 0 ? "− " : string.Empty) + TillMath.Rs(Math.Abs(amount))));
        }

        SummaryLines.Add(new("Cash expected", TillMath.Rs(shift.Expected), IsTotal: true));
        if (shift.CountedCash is { } counted)
        {
            SummaryLines.Add(new("Cash counted", TillMath.Rs(counted), IsTotal: true));
            SummaryLines.Add(new("Difference", CashText.Difference(shift.Difference ?? 0m) + (shift.ApprovedBy is { } approver ? $" (approved by {approver})" : string.Empty)));
        }

        if (shift.OpeningDifference is { } opening and not 0)
        {
            SummaryLines.Add(new("At opening", CashText.Difference(opening) + " against the last closing count"));
        }

        foreach (var payment in report.Payments)
        {
            Payments.Add(new(payment));
        }

        foreach (var movement in report.Movements.OrderByDescending(m => m.OccurredAtUtc))
        {
            Movements.Add(new(movement, _timeZone.Format(movement.OccurredAtUtc, "hh:mm tt")));
        }
    }

    private void ResetCount()
    {
        foreach (var row in CountRows)
        {
            row.PropertyChanged -= OnCountRowChanged;
        }

        CountRows.Clear();
        foreach (var value in Desk?.Policy.Denominations ?? CashDenominations.Default)
        {
            var row = new CashCountRow(value);
            row.PropertyChanged += OnCountRowChanged;
            CountRows.Add(row);
        }

        OtherAmountText = string.Empty;
        CountNotes = string.Empty;
        RecountTotal();
    }

    private void OnCountRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CashCountRow.QuantityText))
        {
            RecountTotal();
        }
    }

    partial void OnOtherAmountTextChanged(string value) => RecountTotal();

    private void RecountTotal() => CountTotal = CountRows.Sum(r => r.Amount) + (TillMath.Amount(OtherAmountText) ?? 0m);

    /// <summary>The count typed in, or null (with the reason shown) when a number is not valid.</summary>
    private CashCountInput? ReadCount()
    {
        if (CountRows.FirstOrDefault(r => !r.IsValid) is { } wrong)
        {
            ErrorMessage = $"Type how many {wrong.Label} notes there are as a whole number (or leave it empty).";
            return null;
        }

        var other = string.IsNullOrWhiteSpace(OtherAmountText) ? 0m : TillMath.Amount(OtherAmountText);
        if (other is null)
        {
            ErrorMessage = "Type the coins and other cash as an amount in rupees, for example 250.";
            return null;
        }

        return new CashCountInput([.. CountRows.Where(r => r.Quantity > 0).Select(r => new CashNoteCount(r.Denomination, r.Quantity!.Value))], other.Value);
    }

    private static string? Optional(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // ------------------------------------------------------------------ opening

    [RelayCommand]
    private async Task BecomeCounterAsync()
    {
        var counter = string.Empty;
        if (Confirm($"{BecomeCounterText}?", $"Do this only on the computer with the cash drawer. If another computer was {Desk?.CounterToUse} before, it no longer is.", "Use this computer")
            && await RunAsync(async () => counter = _deployment.IsNetwork ? await RegisterWithServerAsync() : await _shifts.UseThisComputerAsCounterAsync()))
        {
            await ReloadAsync($"This computer is now {counter}. Count the cash to open a shift.");
        }
    }

    /// <summary>Network mode: registers this computer with the server for the counter offered (it gets its own key).</summary>
    private async Task<string> RegisterWithServerAsync()
    {
        var overview = await _terminals.GetOverviewAsync();
        var counter = overview.Counters.FirstOrDefault(c => c.IsActive && c.Name == Desk?.CounterToUse)
            ?? overview.Counters.FirstOrDefault(c => c.IsActive && c.Computer is null)
            ?? throw new AppValidationException("Every counter already has a computer. Add a counter on the Counters and Computers page.");
        return (await _terminals.RegisterThisComputerAsync(counter.Id)).Counter;
    }

    [RelayCommand]
    private async Task OpenShiftAsync()
    {
        if (ReadCount() is not { } count)
        {
            return;
        }

        if (count.Sum == 0 && !Confirm("Open with an empty drawer?", "You counted no cash. The shift starts with Rs 0 in the drawer.", "Open shift"))
        {
            return;
        }

        ShiftSummary? opened = null;
        if (await RunAsync(async () => opened = await _shifts.OpenShiftAsync(new OpenShiftRequest(count, Optional(CountNotes)))))
        {
            ClosedReport = null;
            await ReloadAsync($"Shift {opened!.Number} is open with {TillMath.Rs(opened.Totals.Opening)} in the drawer.");
        }
    }

    [RelayCommand]
    private void UseSuggested()
    {
        if (Desk?.SuggestedOpening is { } amount)
        {
            foreach (var row in CountRows)
            {
                row.QuantityText = string.Empty;
            }

            OtherAmountText = amount.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    private async Task ReloadAsync(string message)
    {
        IsClosing = false;
        CashDesk? desk = null;
        if (await RunAsync(async () => desk = await _shifts.GetDeskAsync()))
        {
            ApplyDesk(desk!);
        }

        StatusMessage = message;
    }

    // ------------------------------------------------------------------ cash in and out

    [RelayCommand]
    private Task RecordCashAsync()
    {
        var amount = TillMath.Amount(CashAmountText);
        if (amount is not > 0)
        {
            ErrorMessage = "Type the amount in rupees, for example 500.";
            return Task.CompletedTask;
        }

        var type = SelectedCashType.Type;
        var request = new CashMovementRequest(_cashKey, type, amount.Value, Optional(CashReason), Optional(CashReference));
        return SubmitAsync(async approval =>
        {
            CashMovementItem? recorded = null;
            if (!await TryAsync(async () => recorded = await _shifts.RecordMovementAsync(request with { Approval = approval })))
            {
                return false;
            }

            _cashKey = Guid.CreateVersion7();
            CashAmountText = string.Empty;
            CashReason = string.Empty;
            CashReference = string.Empty;
            OpenDrawer();
            await ReloadAsync($"{recorded!.TypeText}: {TillMath.Rs(recorded.Amount)} recorded.");
            return true;
        });
    }

    [RelayCommand(CanExecute = nameof(CanCorrect))]
    private Task CorrectAsync()
    {
        if (SelectedMovement is not { } row)
        {
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(CorrectionReason))
        {
            ErrorMessage = "Say why the entry is corrected (for example: typed twice).";
            return Task.CompletedTask;
        }

        if (!Confirm("Correct this entry?", $"{row.Item.TypeText}, {TillMath.Rs(row.Item.Amount)}. A reversing entry is recorded; the original entry stays in the report.", "Correct it"))
        {
            return Task.CompletedTask;
        }

        var request = new ReverseCashMovementRequest(Guid.CreateVersion7(), row.Item.Id, CorrectionReason.Trim());
        return SubmitAsync(async approval =>
        {
            if (!await TryAsync(() => _shifts.ReverseMovementAsync(request with { Approval = approval })))
            {
                return false;
            }

            CorrectionReason = string.Empty;
            await ReloadAsync($"The entry of {TillMath.Rs(row.Item.Amount)} was corrected.");
            return true;
        });
    }

    private bool CanCorrect() => SelectedMovement?.CanCorrect == true;

    // ------------------------------------------------------------------ closing and hand-over

    [RelayCommand]
    private void StartClosing()
    {
        ResetCount();
        IsClosing = true;
        StatusMessage = null;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void CancelClosing()
    {
        IsClosing = false;
        IncomingPassword = string.Empty;
    }

    [RelayCommand]
    private Task CloseShiftAsync()
    {
        if (Shift is not { } shift || ReadCount() is not { } count)
        {
            return Task.CompletedTask;
        }

        if (!Confirm($"Close shift {shift.Shift.Number}?", $"You counted {TillMath.Rs(count.Sum)}: {(count.Sum == shift.Shift.Expected ? "exactly the cash expected" : CashText.Difference(count.Sum - shift.Shift.Expected))}. A closed shift cannot be opened again.", "Close shift"))
        {
            return Task.CompletedTask;
        }

        var request = new CloseShiftRequest(shift.Shift.Id, count, Optional(CountNotes));
        return SubmitAsync(async approval =>
        {
            ShiftReport? report = null;
            if (!await TryAsync(async () => report = await _shifts.CloseShiftAsync(request with { Approval = approval })))
            {
                return false;
            }

            ClosedReport = report;
            await ReloadAsync($"Shift {report!.Shift.Number} is closed. Print the closing report and keep it with the cash.");
            ShowReport(report);
            return true;
        });
    }

    [RelayCommand]
    private Task HandOverAsync()
    {
        if (Shift is not { } shift || ReadCount() is not { } count)
        {
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(IncomingUsername) || string.IsNullOrEmpty(IncomingPassword))
        {
            ErrorMessage = "The next cashier types their own username and password to take over the drawer.";
            return Task.CompletedTask;
        }

        var request = new HandOverShiftRequest(shift.Shift.Id, count, IncomingUsername.Trim(), IncomingPassword, Optional(CountNotes));
        IncomingPassword = string.Empty;
        return SubmitAsync(async approval =>
        {
            HandOverResult? result = null;
            if (!await TryAsync(async () => result = await _shifts.HandOverAsync(request with { Approval = approval })))
            {
                return false;
            }

            ClosedReport = result!.Closed;
            IncomingUsername = string.Empty;
            await ReloadAsync($"Shift {result.Closed.Shift.Number} was handed over: shift {result.Opened.Number} is open for {result.Opened.Cashier} with "
                + $"{TillMath.Rs(result.Opened.Totals.Opening)}.");
            ShowReport(result.Closed);
            return true;
        });
    }

    [RelayCommand]
    private Task DoneWithClosedAsync()
    {
        ClosedReport = null;
        return LoadAsync();
    }

    // ------------------------------------------------------------------ manager approval

    /// <summary>Runs an action; when it needs a manager, opens the approval panel and runs it again once approved.</summary>
    private async Task SubmitAsync(Func<ManagerApprovalRequest?, Task<bool>> action)
    {
        _pending = action;
        await action(null);
    }

    private ManagerApprovalRequiredException? _approvalNeeded;

    /// <summary>Like RunAsync, but a request for approval opens the approval panel instead of an error.</summary>
    private async Task<bool> TryAsync(Func<Task> operation)
    {
        _approvalNeeded = null;
        var done = await RunAsync(async () =>
        {
            try
            {
                await operation();
            }
            catch (ManagerApprovalRequiredException ex)
            {
                _approvalNeeded = ex;
            }
        });

        if (_approvalNeeded is { } needed)
        {
            ApprovalMessage = needed.Message;
            IsApprovalOpen = true;
            return false;
        }

        if (done)
        {
            IsApprovalOpen = false;
            _pending = null;
        }

        return done;
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (string.IsNullOrWhiteSpace(ManagerUsername) || string.IsNullOrEmpty(ManagerPassword))
        {
            ErrorMessage = "Type the manager's username and password.";
            return;
        }

        if (_pending is not { } pending)
        {
            IsApprovalOpen = false;
            return;
        }

        var approval = new ManagerApprovalRequest(string.Empty, string.Empty, ManagerUsername.Trim(), ManagerPassword, Optional(ApprovalReason));
        ManagerPassword = string.Empty;
        if (await pending(approval))
        {
            ApprovalReason = string.Empty;
        }
    }

    [RelayCommand]
    private void CancelApproval()
    {
        IsApprovalOpen = false;
        ManagerPassword = string.Empty;
        _pending = null;
    }

    // ------------------------------------------------------------------ printing and the cash drawer

    [RelayCommand]
    private Task PrintReportAsync() => Report is { } report ? PrintAsync(report.Shift.Id, preview: false) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasSelectedShift))]
    private Task PrintSelectedShiftAsync() => SelectedShift is { } row ? PrintAsync(row.Item.Id, preview: true) : Task.CompletedTask;

    private bool HasSelectedShift() => SelectedShift is not null;

    /// <summary>The report just made prints at once when there is a receipt printer; an earlier one is shown first.</summary>
    private async Task PrintAsync(Guid shiftId, bool preview)
    {
        ShiftReport? report = null;
        BusinessProfileDto? business = null;
        if (!await RunAsync(async () =>
            {
                report = await _shifts.GetShiftReportAsync(shiftId);
                business = await _business.GetAsync();
            }, StatusMessage))
        {
            return;
        }

        try
        {
            var printer = Desk?.ReceiptPrinter;
            var job = PrintPreview.Of($"Shift {report!.Shift.Number}", () => _receipts.ShiftReport(report, business), PrintPaper.Roll) with { Printer = printer };
            if (preview || string.IsNullOrWhiteSpace(printer) ? _dialogs.ShowPrintPreview(job) : PrintPages.Print(job, printer))
            {
                await RunAsync(() => _shifts.RecordReportPrintedAsync(shiftId), $"The report of shift {report.Shift.Number} was printed.");
            }
        }
        catch (Exception ex) when (DeviceErrors.IsDeviceFailure(ex))
        {
            Log.Warning(ex, "Shift report {Number} did not print", report!.Shift.Number);
            ErrorMessage = $"The report did not print: {ex.Message} Print it again when the printer is ready.";
        }
    }

    /// <summary>Opens the cash drawer when one is set up in Settings (off by default); cash handling never depends on it.</summary>
    private void OpenDrawer()
    {
        if (Desk is not { CashDrawer: true, ReceiptPrinter: { } printer })
        {
            return;
        }

        try
        {
            SaleReceipts.OpenCashDrawer(printer, Desk.DrawerCommand);
        }
        catch (Exception ex) when (DeviceErrors.IsDeviceFailure(ex))
        {
            Log.Warning(ex, "Cash drawer did not open");
            ErrorMessage = "The cash drawer did not open. The entry is saved; open the drawer by hand.";
        }
    }

    // ------------------------------------------------------------------ reports

    [RelayCommand]
    private async Task ShowReportsAsync()
    {
        if (ReportFrom is not { } from || ReportTo is not { } to)
        {
            ErrorMessage = "Choose the first and last day.";
            return;
        }

        CashReport? report = null;
        if (!await RunAsync(async () => report = await _reports.GetReportAsync(DateOnly.FromDateTime(from), DateOnly.FromDateTime(to))))
        {
            return;
        }

        Fill(ReportShifts, report!.Shifts.Select(s => new CashShiftRow(s, _timeZone.Format(s.OpenedAtUtc, "dd-MMM hh:mm tt"),
            s.ClosedAtUtc is { } closed ? _timeZone.Format(closed, "dd-MMM hh:mm tt") : string.Empty)));
        Fill(ReportDaily, report.Daily.Select(d => new CashDailyRow(d)));
        Fill(ReportPayments, report.Payments.Select(p => new CashPaymentRow(p)));
        Fill(ReportCashiers, report.Cashiers.Select(c => new CashierRow(c)));
        Fill(ReportDiscrepancies, report.Discrepancies.Select(d => new CashDiscrepancyRow(d, _timeZone.Format(d.CountedAtUtc, "dd-MMM hh:mm tt"))));
        ReportSummary = report.Shifts.Count == 0
            ? "No shifts in these days."
            : $"{report.Shifts.Count} {(report.Shifts.Count == 1 ? "shift" : "shifts")} · cash sales {TillMath.Rs(report.Daily.Sum(d => d.CashSales))} · "
                + $"refunds {TillMath.Rs(report.Daily.Sum(d => d.CashRefunds))} · shortages {TillMath.Rs(-report.TotalShortage)} · excesses {TillMath.Rs(report.TotalExcess)}";
    }

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private bool Confirm(string heading, string message, string confirmText) => _dialogs.Confirm(heading, message, confirmText);
}

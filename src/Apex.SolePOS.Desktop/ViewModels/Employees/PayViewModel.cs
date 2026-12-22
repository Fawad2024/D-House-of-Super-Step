using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record PayLine(PayRow Row)
{
    public string SalaryText => Row.Salary is { } paid ? Amounts.Format(paid.Amount) : Row.BasicSalary > 0 ? Amounts.Format(Row.SuggestedSalary) : "No salary";
    public string SalaryState => Row.Salary is { } paid ? PayItemRow.StateOf(paid) : Row.BasicSalary > 0 ? "Not recorded" : string.Empty;
    public string CommissionText => Row.CommissionDue != 0 || Row.Commissions.Count == 0 ? Amounts.Format(Row.CommissionDue) : Amounts.Format(Row.Commissions.Sum(c => c.Amount));
    public string CommissionState => Row.CommissionDue > 0 ? "To approve" : Row.CommissionDue < 0 ? "Carried forward" : Row.Commissions.Count == 0 ? string.Empty
        : Row.Commissions.Any(c => c.State == PayState.Unpaid) ? "Approved, not paid" : "Paid";
}

/// <summary>A recorded salary or approved commission, with what can still be done.</summary>
public sealed record PayItemRow(PayItem Item, bool CanPay)
{
    public string Text => $"{Amounts.Format(Item.Amount)}  ·  {Item.Number}";
    public string State => StateOf(Item) + (Item.Note is { } note ? $"  ·  {note}" : string.Empty);
    public bool CanPayOut => CanPay && Item.State == PayState.Unpaid;

    public static string StateOf(PayItem item) =>
        item is { State: PayState.Paid, PaidOn: { } day } ? $"Paid {EmployeeForm.Day(day)}, {item.PaidBy}" : "Recorded, not paid yet";
}

public sealed record CommissionRow(CommissionLine Line)
{
    public string DayText => EmployeeForm.Day(Line.Date);
    public string SalesText => Line.Sales == 0 ? string.Empty : Amounts.Format(Line.Sales);
    public string AmountText => Amounts.Format(Line.Commission);
}

/// <summary>
/// The Salaries and commission tab: one month, one person at a time. Recording and approving put the amount into the
/// accounts; paying clears it. Each button sends the same key again when it is repeated, so nothing is recorded twice.
/// </summary>
public sealed partial class PayViewModel : AccountsTabViewModel
{
    private static readonly Option<ExpensePaymentOption?> Later = new(null, "Pay later");
    private readonly IPayrollService _payroll;
    private readonly DialogService _dialogs;
    private readonly Dictionary<string, Guid> _keys = [];
    private bool _loading;

    public PayViewModel(IPayrollService payroll, DialogService dialogs, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        (_payroll, _dialogs) = (payroll, dialogs);
        CanPay = session.HasPermission(Permissions.EmployeesPay);
        Months = EmployeeForm.MonthOptions(Today, ahead: 0, back: 24);

        // In the first days of a month the month before is being paid.
        _month = Months[Today.Day <= 10 ? 1 : 0];
    }

    public bool CanPay { get; }
    public IReadOnlyList<Option<DateOnly>> Months { get; }
    public ObservableCollection<PayLine> Rows { get; } = [];
    public ObservableCollection<PayItemRow> Salary { get; } = [];
    public ObservableCollection<PayItemRow> Commissions { get; } = [];
    public ObservableCollection<CommissionRow> Ledger { get; } = [];
    public ObservableCollection<Option<ExpensePaymentOption?>> Methods { get; } = [Later];

    [ObservableProperty] private Option<DateOnly> _month;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelected), nameof(IsChoosing), nameof(Heading), nameof(CanRecordSalary), nameof(DaysText), nameof(BasicText), nameof(NoSalaryText), nameof(DueText),
        nameof(DueNote), nameof(CanApprove))]
    private PayLine? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReference), nameof(MethodHint))]
    private Option<ExpensePaymentOption?>? _method = Later;

    [ObservableProperty] private string _reference = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SalaryTotal))]
    private string _additionsText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SalaryTotal))]
    private string _deductionsText = string.Empty;

    [ObservableProperty] private string _salaryNote = string.Empty;
    [ObservableProperty] private string _correctionText = string.Empty;
    [ObservableProperty] private string _correctionReason = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTakingBack), nameof(TakeBackText), nameof(AsksCashBack))]
    private PayItemRow? _takingBack;

    [ObservableProperty] private string _takeBackReason = string.Empty;
    [ObservableProperty] private bool _cashBack;

    public bool HasSelected => Selected is not null;
    public bool IsChoosing => Selected is null;
    public string Heading => Selected is { } row ? $"{row.Row.FullName}  ·  {Month.Name}" : string.Empty;
    public bool CanRecordSalary => CanPay && Selected is { Row: { Salary: null, BasicSalary: > 0 } };
    public string? NoSalaryText => Selected is { Row: { Salary: null, BasicSalary: 0 } } ? "No monthly salary is entered in this employee's details." : null;
    public string BasicText => Amounts.Format(Selected?.Row.BasicSalary ?? 0);
    public string DaysText => Selected is { } row ? $"Attendance: {row.Row.DaysText}." : string.Empty;
    public string DueText => Amounts.Format(Selected?.Row.CommissionDue ?? 0);
    public bool CanApprove => CanPay && Selected is { Row.CommissionDue: > 0 };

    public string? DueNote => Selected?.Row switch
    {
        null => null,
        { CommissionDue: < 0 } => "More came back than was sold since the last approval. It is taken off the next commission.",
        { BonusDue: > 0 } row => $"Includes {Amounts.Format(row.BonusDue)} for reaching the sales target.",
        _ => null,
    };

    public string SalaryTotal =>
        Amounts.TryParse(Filled(AdditionsText), out var plus) && Amounts.TryParse(Filled(DeductionsText), out var minus)
            ? Amounts.Format((Selected?.Row.BasicSalary ?? 0) + plus - minus) : string.Empty;

    public bool NeedsReference => Method?.Value is { RequiresReference: true };
    public string? MethodHint => Method?.Value is null ? "It is recorded now and paid later, here or on the Expenses page." : Method.Value.Hint;

    public bool IsTakingBack => TakingBack is not null;
    public bool AsksCashBack => TakingBack is { Item.FromDrawer: true };
    public string TakeBackText => TakingBack is { } row
        ? $"Take back {(row.Item.Kind == EmployeePayKind.Salary ? "the salary" : "the commission")} of {Amounts.Format(row.Item.Amount)} ({row.Item.Number})?" : string.Empty;

    private static string Filled(string text) => string.IsNullOrWhiteSpace(text) ? "0" : text;

    partial void OnMonthChanged(Option<DateOnly> value) => _ = RunAsync(ReadAsync);

    partial void OnSelectedChanged(PayLine? value)
    {
        if (!_loading)
        {
            _ = RunAsync(() => ShowAsync(reset: true));
        }
    }

    protected override async Task ReadAsync()
    {
        var month = Month;
        var chosen = Selected?.Row.EmployeeId;
        var data = await _payroll.GetMonthAsync(month.Value);
        if (month != Month)
        {
            return; // another month was chosen meanwhile
        }

        var before = Selected;
        _loading = true;
        EmployeeForm.Fill(Rows, data.Rows.Select(r => new PayLine(r)));
        Selected = Rows.FirstOrDefault(r => r.Row.EmployeeId == chosen);
        var method = Method?.Value;
        EmployeeForm.Fill(Methods, [Later, .. data.PaymentOptions.Select(o => new Option<ExpensePaymentOption?>(o, o.Name))]);
        Method = Methods.FirstOrDefault(m => m.Value?.MethodId == method?.MethodId && m.Value?.CashSource == method?.CashSource) ?? Later;
        _loading = false;
        await ShowAsync(reset: before is null || Selected is null || before.Row.Salary?.Id != Selected.Row.Salary?.Id || before.Row.SuggestedDeduction != Selected.Row.SuggestedDeduction);
    }

    private async Task ShowAsync(bool reset)
    {
        TakingBack = null;
        var chosen = Selected;
        EmployeeForm.Fill(Salary, chosen?.Row.Salary is { } salary ? [new PayItemRow(salary, CanPay)] : []);
        EmployeeForm.Fill(Commissions, chosen?.Row.Commissions.Select(c => new PayItemRow(c, CanPay)) ?? []);
        if (reset)
        {
            AdditionsText = SalaryNote = CorrectionText = CorrectionReason = Reference = string.Empty;
            DeductionsText = chosen is { Row.SuggestedDeduction: > 0 } ? Amounts.Edit(chosen.Row.SuggestedDeduction) : string.Empty;
            OnPropertyChanged(nameof(SalaryTotal));
        }

        var lines = chosen is null ? [] : await _payroll.GetCommissionAsync(chosen.Row.EmployeeId, Month.Value, Month.Value.AddMonths(1).AddDays(-1));
        if (Selected == chosen)
        {
            EmployeeForm.Fill(Ledger, lines.Select(l => new CommissionRow(l)));
        }
    }

    // ------------------------------------------------------------------ doing

    private Guid KeyOf(string action)
    {
        if (!_keys.TryGetValue(action, out var key))
        {
            _keys[action] = key = Guid.CreateVersion7();
        }

        return key;
    }

    private PayMoney? Money => Method?.Value is { } option ? new PayMoney(option.MethodId, option.CashSource, Reference) : null;

    private string PaidText => Method?.Value is { } option ? $"Paid now: {option.Name}." : "It stays to be paid.";

    private async Task DoAsync(string action, Func<Guid, Task<string>> work)
    {
        var done = string.Empty;
        if (await RunAsync(async () =>
            {
                done = await work(KeyOf(action));
                _keys.Remove(action);
                await ReadAsync();
            }))
        {
            Reference = string.Empty;
            StatusMessage = done;
        }
    }

    [RelayCommand]
    private async Task RecordSalaryAsync()
    {
        if (Selected is not { } row)
        {
            return;
        }

        decimal plus = 0, minus = 0;
        if (!await RunAsync(() =>
            {
                (plus, minus) = (EmployeeForm.Amount(AdditionsText, "Added"), EmployeeForm.Amount(DeductionsText, "Taken off"));
                return Task.CompletedTask;
            })
            || !_dialogs.Confirm("Record this salary?", $"{row.Row.FullName}, {Month.Name}: {SalaryTotal}. {PaidText}", "Record salary"))
        {
            return;
        }

        await DoAsync($"salary {row.Row.EmployeeId} {Month.Value}", key => _payroll.RecordSalaryAsync(new SalaryRequest(row.Row.EmployeeId, Month.Value, plus, minus, SalaryNote, key, Money)));
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (Selected is { } row && _dialogs.Confirm("Approve this commission?", $"{row.Row.FullName}, sales up to the end of {Month.Name}: {DueText}. {PaidText}", "Approve"))
        {
            await DoAsync($"commission {row.Row.EmployeeId} {Month.Value} {row.Row.CommissionDue} {row.Row.Commissions.Count}",
                key => _payroll.ApproveCommissionAsync(new CommissionApprovalRequest(row.Row.EmployeeId, Month.Value, row.Row.CommissionDue, null, key, Money)));
        }
    }

    [RelayCommand]
    private async Task PayOutAsync(PayItemRow? item)
    {
        if (item is null)
        {
            return;
        }

        if (Money is not { } money)
        {
            (StatusMessage, ErrorMessage) = (null, "Choose how it is paid, under \"Payment\".");
            return;
        }

        if (_dialogs.Confirm("Pay it now?", $"{Selected?.Row.FullName}: {Amounts.Format(item.Item.Amount)}, {Method!.Name}, today.", "Pay"))
        {
            await DoAsync($"pay {item.Item.Id}", key => _payroll.PayAsync(new PayOutRequest(item.Item.Id, DateOnly.FromDateTime(Today), money, key)));
        }
    }

    [RelayCommand]
    private void AskTakeBack(PayItemRow? item) => (TakingBack, TakeBackReason, CashBack) = (item, string.Empty, false);

    [RelayCommand]
    private void CancelTakeBack() => TakingBack = null;

    [RelayCommand]
    private Task TakeBackAsync() => TakingBack is not { } item ? Task.CompletedTask
        : DoAsync($"back {item.Item.Id}", key => _payroll.TakeBackAsync(new TakeBackRequest(item.Item.Id, TakeBackReason, key, CashBack)));

    [RelayCommand]
    private async Task CorrectAsync()
    {
        if (Selected is not { } row)
        {
            return;
        }

        if (await RunAsync(async () =>
            {
                if (!Amounts.TryParse(CorrectionText, out var amount) || amount == 0)
                {
                    throw new AppValidationException("Type the amount to add, or with a minus to take off, for example 500 or -500.");
                }

                await _payroll.CorrectCommissionAsync(row.Row.EmployeeId, amount, CorrectionReason);
                await ReadAsync();
            }, $"The commission of {row.Row.FullName} was corrected. It is part of the next approval."))
        {
            CorrectionText = CorrectionReason = string.Empty;
        }
    }
}

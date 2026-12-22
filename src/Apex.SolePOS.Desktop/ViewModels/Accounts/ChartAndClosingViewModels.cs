using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record ChartAccountRow(ChartAccount Item)
{
    public string BalanceText => Item.Balance is { } balance ? Amounts.Format(balance) : "Private";
    public string StateText => Item.IsActive ? string.Empty : "Switched off";
}

/// <summary>The Chart of accounts tab: every account with its balance; the shop can add accounts of its own.</summary>
public sealed partial class ChartOfAccountsViewModel : AccountsTabViewModel
{
    private readonly IChartOfAccountsService _chart;

    public ChartOfAccountsViewModel(IChartOfAccountsService chart, CurrentSession session, TimeProvider timeProvider, DisplayTimeZone timeZone)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _chart = chart;
        CanPost = session.HasPermission(Permissions.AccountsPostJournal);
        Groups = [.. ChartOfAccountsService.GroupsForNew.Select(g => new Choice<AccountGroup>(g.Group, g.Name))];
        _group = Groups[0];
    }

    /// <summary>Raised to open the ledger of an account on the Books tab.</summary>
    public event EventHandler<Guid>? LedgerRequested;

    public bool CanPost { get; }
    public IReadOnlyList<Choice<AccountGroup>> Groups { get; }
    public ObservableCollection<ChartAccountRow> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccount), nameof(SelectedText), nameof(CanOpenLedger), nameof(CanRename), nameof(CanSwitchOff), nameof(SwitchText))]
    private ChartAccountRow? _selected;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private Choice<AccountGroup> _group;
    [ObservableProperty] private string _newName = string.Empty;

    public bool HasAccount => Selected is not null;
    public string SelectedText => Selected is { } row ? $"{row.Item.Code} {row.Item.Name}" : string.Empty;
    public bool CanOpenLedger => Selected?.Item.Balance is not null;
    public bool CanRename => CanPost && Selected?.Item.CanRename == true;
    public bool CanSwitchOff => CanPost && Selected?.Item.CanSwitchOff == true;
    public string SwitchText => Selected?.Item.IsActive == false ? "Switch on" : "Switch off";
    public override bool HasUnsavedChanges => NewName.Length > 0;

    partial void OnSelectedChanged(ChartAccountRow? value) => Name = value?.Item.Name ?? string.Empty;

    protected override async Task ReadAsync()
    {
        var items = await _chart.GetAsync();
        var selected = Selected?.Item.Id;
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(new ChartAccountRow(item));
        }

        Selected = Items.FirstOrDefault(i => i.Item.Id == selected);
    }

    [RelayCommand]
    private void OpenLedger()
    {
        if (Selected is { } row && CanOpenLedger)
        {
            LedgerRequested?.Invoke(this, row.Item.Id);
        }
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        var code = string.Empty;
        if (await RunAsync(async () =>
            {
                code = await _chart.CreateAsync(Group.Value, NewName);
                NewName = string.Empty;
                await ReadAsync();
            }))
        {
            Selected = Items.FirstOrDefault(i => i.Item.Code == code);
            StatusMessage = $"Account {code} was added.";
        }
    }

    [RelayCommand]
    private Task RenameAsync() => Selected is not { } row ? Task.CompletedTask : RunAsync(async () =>
    {
        await _chart.RenameAsync(row.Item.Id, Name);
        await ReadAsync();
    }, "The account was renamed.");

    [RelayCommand]
    private Task SwitchAsync() => Selected is not { } row ? Task.CompletedTask : RunAsync(async () =>
    {
        await _chart.SetActiveAsync(row.Item.Id, !row.Item.IsActive);
        await ReadAsync();
    }, row.Item.IsActive ? "The account is no longer offered. Its history stays." : "The account can be used again.");
}

public sealed record AccountsCheckRow(AccountsCheck Check)
{
    public string StateText => Check.IsOk ? "In order" : Check.Blocks ? "Needs attention" : "Please look";
}

public sealed record MonthRow(PeriodItem Period)
{
    public string StateText => Period.IsClosed ? "Closed" : Period.HasEnded ? "Open" : "Not over yet";
}

/// <summary>The Closing tab: the checks of the books, the months and the financial years.</summary>
public sealed partial class ClosingViewModel : AccountsTabViewModel
{
    private readonly IPeriodService _periods;
    private readonly DialogService _dialogs;

    public ClosingViewModel(IPeriodService periods, CurrentSession session, DialogService dialogs, TimeProvider timeProvider, DisplayTimeZone timeZone)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _periods = periods;
        _dialogs = dialogs;
        CanClose = session.HasPermission(Permissions.AccountsClosePeriod);
    }

    public bool CanClose { get; }
    public ObservableCollection<AccountsCheckRow> Checks { get; } = [];
    public ObservableCollection<FiscalYearItem> Years { get; } = [];
    public ObservableCollection<MonthRow> Months { get; } = [];

    [ObservableProperty] private string? _goodText;
    [ObservableProperty] private string? _problemText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseYear), nameof(YearText))]
    private FiscalYearItem? _year;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseMonth), nameof(CanReopenMonth), nameof(CloseMonthText))]
    private MonthRow? _month;

    [ObservableProperty] private string _reopenReason = string.Empty;

    public bool CanCloseMonth => CanClose && Month?.Period.CanClose == true;
    public bool CanReopenMonth => CanClose && Month?.Period.CanReopen == true;
    public bool CanCloseYear => CanClose && Year?.CanClose == true;
    public string CloseMonthText => $"Close {Month?.Period.Name}";

    public string YearText => Year switch
    {
        null => string.Empty,
        { IsClosed: true } => $"{Year.Name} is closed. Its profit and the owner's drawings are in retained earnings.",
        { CanClose: true } => $"{Year.Name} has ended and can be closed.",
        _ => $"{Year.Name} runs from {Dates.Show(Year.Start)} to {Dates.Show(Year.End)}. Choose a month that has ended to close it.",
    };

    partial void OnYearChanged(FiscalYearItem? value)
    {
        var selected = Month?.Period.Id;
        Months.Clear();
        foreach (var period in value?.Periods ?? [])
        {
            Months.Add(new MonthRow(period));
        }

        Month = Months.FirstOrDefault(m => m.Period.Id == selected);
    }

    protected override async Task ReadAsync()
    {
        var checks = await _periods.CheckAsync();
        Checks.Clear();
        foreach (var check in checks)
        {
            Checks.Add(new AccountsCheckRow(check));
        }

        var problems = checks.Count(c => !c.IsOk);
        GoodText = problems == 0 ? "The books are in order: they balance, and they agree with the stock, the customers, the suppliers and the gift cards." : null;
        ProblemText = problems switch { 0 => null, 1 => "One check needs attention. See the list below.", _ => $"{problems} checks need attention. See the list below." };

        var years = await _periods.GetYearsAsync();
        var (selected, today) = (Year?.Id, DateOnly.FromDateTime(Today));
        Years.Clear();
        foreach (var year in years)
        {
            Years.Add(year);
        }

        Year = Years.FirstOrDefault(y => y.Id == selected) ?? Years.FirstOrDefault(y => y.Start <= today && y.End >= today) ?? Years.FirstOrDefault();
    }

    [RelayCommand]
    private Task CheckAsync() => RunAsync(ReadAsync, "The books were checked just now.");

    [RelayCommand]
    private async Task CloseMonthAsync()
    {
        if (Month is not { } row || !CanCloseMonth || !_dialogs.Confirm($"Close {row.Period.Name}?",
                "Nothing can be entered or taken back with a date in this month, or any month before it, until it is opened again.", "Close the month", "Not now"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _periods.CloseMonthAsync(row.Period.Id);
            await ReadAsync();
        }, $"{row.Period.Name} is closed.");
    }

    [RelayCommand]
    private async Task ReopenMonthAsync()
    {
        if (Month is not { } row || !CanReopenMonth)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ReopenReason))
        {
            ErrorMessage = "Type why the month must be opened again.";
            return;
        }

        if (!_dialogs.Confirm($"Open {row.Period.Name} again?", "Figures you already gave to your accountant may change. The reason is kept in the audit log.", "Open it again",
                "Keep it closed", destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _periods.ReopenMonthAsync(row.Period.Id, ReopenReason);
            ReopenReason = string.Empty;
            await ReadAsync();
        }, $"{row.Period.Name} is open again.");
    }

    [RelayCommand]
    private async Task CloseYearAsync()
    {
        if (Year is not { } year || !CanCloseYear || !_dialogs.Confirm($"Close {year.Name} for good?",
                "Its profit and the owner's drawings move to retained earnings, and nothing in the year can change any more. A closed year cannot be opened again. "
                + "Ask your accountant first, and make a backup.", "Close the year", "Not now", destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _periods.CloseYearAsync(year.Id);
            await ReadAsync();
        }, $"{year.Name} is closed.");
    }
}

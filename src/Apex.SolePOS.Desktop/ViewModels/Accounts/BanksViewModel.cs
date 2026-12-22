using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record MoneyAccountRow(MoneyAccountItem Item)
{
    public string BalanceText => Amounts.Format(Item.Balance);
    public string MatchedText => Item.MatchedUntil is { } date ? Dates.Show(date) : "Never";
}

/// <summary>An entry of the books, ticked when it is on the bank's statement.</summary>
public sealed partial class StatementEntryRow(UnmatchedEntry entry) : ObservableObject
{
    public UnmatchedEntry Entry { get; } = entry;
    public string DateText => Dates.Show(Entry.Date);
    public string InText => Entry.Amount > 0 ? Amounts.Format(Entry.Amount) : string.Empty;
    public string OutText => Entry.Amount < 0 ? Amounts.Format(-Entry.Amount) : string.Empty;

    [ObservableProperty] private bool _isOnStatement;
}

public sealed record ReconciliationRow(ReconciliationItem Item)
{
    public string DateText => Dates.Show(Item.StatementDate);
    public string StatementText => Amounts.Format(Item.StatementBalance);
    public string BookText => Amounts.Format(Item.BookBalance);
}

/// <summary>A way of paying and the bank account or wallet its money goes to.</summary>
public sealed partial class PaymentAccountRow(PaymentMethodAccount method, IReadOnlyList<MoneyAccountItem> accounts) : ObservableObject
{
    public PaymentMethodAccount Method { get; } = method;
    public IReadOnlyList<MoneyAccountItem> Accounts { get; } = accounts;

    [ObservableProperty] private MoneyAccountItem? _account = accounts.FirstOrDefault(a => a.AccountId == method.AccountId);
}

/// <summary>
/// The Banks tab: balances, matching the books with the bank's statement, where card and transfer money goes, and new
/// bank accounts.
/// </summary>
public sealed partial class BanksViewModel : AccountsTabViewModel
{
    private readonly IBankService _banks;
    private readonly DialogService _dialogs;
    private decimal _matchedBefore;
    private decimal _bookBalance;
    private bool _loading;

    public BanksViewModel(IBankService banks, CurrentSession session, DialogService dialogs, TimeProvider timeProvider, DisplayTimeZone timeZone)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _banks = banks;
        _dialogs = dialogs;
        CanPost = session.HasPermission(Permissions.AccountsPostJournal);
        (_statementDate, _asOf) = (Today, Today);
    }

    public bool CanPost { get; }
    public ObservableCollection<MoneyAccountRow> Items { get; } = [];
    public ObservableCollection<StatementEntryRow> Entries { get; } = [];
    public ObservableCollection<ReconciliationRow> History { get; } = [];
    public ObservableCollection<PaymentAccountRow> Methods { get; } = [];

    [ObservableProperty] private MoneyAccountRow? _selected;
    [ObservableProperty] private DateTime? _statementDate;
    [ObservableProperty] private string _statementBalanceText = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private string _matchText = string.Empty;
    [ObservableProperty] private bool _isMatched;

    public bool HasHistory => History.Count > 0;
    public bool CanUndo => CanPost && History.Count > 0 && History[0].Item.CanUndo;

    public override bool HasUnsavedChanges => StatementBalanceText.Length > 0 || NewBank.Length > 0;

    partial void OnSelectedChanged(MoneyAccountRow? value)
    {
        if (!_loading)
        {
            StatementBalanceText = string.Empty;
            _ = RunAsync(ReadSheetAsync);
        }
    }

    partial void OnStatementDateChanged(DateTime? value) => _ = RunAsync(ReadSheetAsync);

    partial void OnStatementBalanceTextChanged(string value) => UpdateMatch();

    protected override async Task ReadAsync()
    {
        var items = await _banks.GetAccountsAsync();
        var selected = Selected?.Item.AccountId;
        _loading = true;
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(new MoneyAccountRow(item));
        }

        Selected = Items.FirstOrDefault(i => i.Item.AccountId == selected) ?? Items.FirstOrDefault();
        _loading = false;
        foreach (var row in Methods)
        {
            row.PropertyChanged -= OnMethodChanged;
        }

        Methods.Clear();
        foreach (var method in (await _banks.GetPaymentMethodsAsync()).Where(m => m.CanChange))
        {
            var row = new PaymentAccountRow(method, items);
            row.PropertyChanged += OnMethodChanged;
            Methods.Add(row);
        }

        await ReadSheetAsync();
    }

    private async Task ReadSheetAsync()
    {
        if (Selected is not { } account)
        {
            return;
        }

        var sheet = await _banks.GetSheetAsync(account.Item.AccountId, DayOf(StatementDate));
        var history = await _banks.GetHistoryAsync(account.Item.AccountId);
        if (Selected != account)
        {
            return; // another account was chosen meanwhile
        }

        (_matchedBefore, _bookBalance) = (sheet.MatchedBalance, sheet.BookBalance);
        var ticked = Entries.Where(e => e.IsOnStatement).Select(e => e.Entry.LineId).ToHashSet();
        foreach (var entry in Entries)
        {
            entry.PropertyChanged -= OnEntryChanged;
        }

        Entries.Clear();
        foreach (var entry in sheet.Entries)
        {
            var row = new StatementEntryRow(entry) { IsOnStatement = ticked.Contains(entry.LineId) };
            row.PropertyChanged += OnEntryChanged;
            Entries.Add(row);
        }

        History.Clear();
        foreach (var item in history)
        {
            History.Add(new ReconciliationRow(item));
        }

        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(CanUndo));
        UpdateMatch();
    }

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs e) => UpdateMatch();

    private decimal Ticked => _matchedBefore + Entries.Where(e => e.IsOnStatement).Sum(e => e.Entry.Amount);

    /// <summary>The statement's balance; that of an overdrawn account is typed with a minus.</summary>
    private decimal? StatementBalance => decimal.TryParse(StatementBalanceText.Trim().Replace(",", string.Empty, StringComparison.Ordinal),
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var balance) ? balance : null;

    private void UpdateMatch()
    {
        var ticked = $"In the books {Amounts.Format(_bookBalance)} · ticked {Amounts.Format(Ticked)}";
        IsMatched = StatementBalance is { } balance && balance == Ticked;
        MatchText = StatementBalance is not { } statement ? ticked
            : IsMatched ? ticked + " · it agrees with the statement"
            : $"{ticked} · the statement has {Amounts.Format(Math.Abs(statement - Ticked))} {(statement > Ticked ? "more" : "less")}";
    }

    [RelayCommand]
    private void TickAll()
    {
        var tick = Entries.Any(e => !e.IsOnStatement);
        foreach (var entry in Entries)
        {
            entry.IsOnStatement = tick;
        }
    }

    [RelayCommand]
    private Task FinishAsync() => Selected is not { } account ? Task.CompletedTask : RunAsync(async () =>
    {
        var balance = StatementBalance ?? throw new AppValidationException("Type the balance printed on the bank's statement.");
        await _banks.FinishAsync(new FinishReconciliationRequest(account.Item.AccountId, DayOf(StatementDate), balance,
            [.. Entries.Where(e => e.IsOnStatement).Select(e => e.Entry.LineId)], Notes));
        (StatementBalanceText, Notes) = (string.Empty, string.Empty);
        await ReadAsync();
    }, $"{account.Item.Name} agrees with the bank's statement.");

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (Selected is not { } account || !CanUndo || !_dialogs.Confirm("Match the last statement again?",
                $"The entries of the statement of {History[0].DateText} are unticked. Nothing in the books changes.", "Untick them", "Keep it"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _banks.UndoLastAsync(account.Item.AccountId);
            await ReadAsync();
        }, "The last statement can be matched again.");
    }

    // ------------------------------------------------------------------ ways of paying

    private void OnMethodChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is PaymentAccountRow { Account: { } account } row && account.AccountId != row.Method.AccountId)
        {
            _ = RunAsync(async () =>
            {
                try
                {
                    await _banks.SetPaymentMethodAccountAsync(row.Method.MethodId, account.AccountId);
                }
                finally
                {
                    await ReadAsync(); // after a refusal the saved choice is shown again
                }
            }, $"{row.Method.Name} goes to {account.Name} from now on.");
        }
    }

    // ------------------------------------------------------------------ a new bank account

    [ObservableProperty] private string _newBank = string.Empty;
    [ObservableProperty] private string _newTitle = string.Empty;
    [ObservableProperty] private string _newNumber = string.Empty;
    [ObservableProperty] private string _newBalanceText = string.Empty;
    [ObservableProperty] private DateTime? _asOf;

    [RelayCommand]
    private Task AddAccountAsync()
    {
        var name = NewBank.Trim();
        return RunAsync(async () =>
        {
            var balance = string.IsNullOrWhiteSpace(NewBalanceText) ? 0m : AmountOf(NewBalanceText);
            await _banks.AddAsync(new NewBankAccount(NewBank, NewTitle, NewNumber, balance, DayOf(AsOf)));
            (NewBank, NewTitle, NewNumber, NewBalanceText) = (string.Empty, string.Empty, string.Empty, string.Empty);
            await ReadAsync();
        }, $"The account with {name} was added.");
    }
}

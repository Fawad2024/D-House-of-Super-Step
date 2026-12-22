using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record CustomerBalanceRow(CustomerBalanceItem Item)
{
    public string BalanceText => CustomerAccountsViewModel.BalanceOf(Item.Balance);
}

public sealed record CustomerStatementRow(CustomerStatementLine Line)
{
    public string DateText => Dates.Show(Line.Date);
    public string MoreText => Line.Change > 0 ? Amounts.Format(Line.Change) : string.Empty;
    public string LessText => Line.Change < 0 ? Amounts.Format(-Line.Change) : string.Empty;
    public string BalanceText => CustomerAccountsViewModel.BalanceOf(Line.Balance);
}

public enum CustomerEntry
{
    Payment = 0,
    OpeningBalance = 1,
    WriteOff = 2,
}

/// <summary>The Customers tab: who owes what, payments received, balances from before the system and bad debts.</summary>
public sealed partial class CustomerAccountsViewModel : AccountsTabViewModel
{
    private readonly ICustomerAccountService _customers;
    private readonly DialogService _dialogs;
    private readonly ReceiptOutput _receipts;
    private readonly ISystemSettingsService _settings;
    private Guid _key = Guid.CreateVersion7();
    private Guid _takeBackKey = Guid.CreateVersion7();
    private bool _loading;
    private Guid? _wanted;

    public CustomerAccountsViewModel(ICustomerAccountService customers, CurrentSession session, DialogService dialogs, ReceiptOutput receipts,
        ISystemSettingsService settings, TimeProvider timeProvider, DisplayTimeZone timeZone)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _customers = customers;
        _dialogs = dialogs;
        _receipts = receipts;
        _settings = settings;
        CanReceive = session.HasPermission(Permissions.AccountsReceivePayments);
        CanCorrect = session.HasPermission(Permissions.AccountsPostJournal);
        (_date, _from, _to) = (Today, Today.AddDays(-89), Today);
        _entry = CanReceive ? CustomerEntry.Payment : CustomerEntry.OpeningBalance;
    }

    public static string BalanceOf(decimal balance) => balance switch
    {
        > 0 => $"{Amounts.Format(balance)} owed",
        < 0 => $"{Amounts.Format(-balance)} in hand",
        _ => "Nothing owed",
    };

    public bool CanReceive { get; }
    public bool CanCorrect { get; }
    public ObservableCollection<CustomerBalanceRow> Items { get; } = [];
    public ObservableCollection<CustomerStatementRow> Statement { get; } = [];
    public ObservableCollection<ReceiptOption> Options { get; } = [];

    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private string _listHint = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomer), nameof(ShowsForm), nameof(CustomerText))]
    private CustomerBalanceRow? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTakeBack), nameof(CanPrintReceipt))]
    [NotifyCanExecuteChangedFor(nameof(PrintReceiptCommand))]
    private CustomerStatementRow? _selectedLine;

    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;

    public bool HasCustomer => Selected is not null;
    public bool ShowsForm => HasCustomer && (CanReceive || CanCorrect);

    public string CustomerText => Selected is not { } row ? string.Empty
        : string.Join(" · ", new[] { row.BalanceText, row.Item.Phone, row.Item.CreditLimit > 0 ? $"may owe up to {Amounts.Format(row.Item.CreditLimit)}" : "may not buy on credit" }
            .Where(t => !string.IsNullOrWhiteSpace(t)));

    public bool CanTakeBack => CanCorrect && SelectedLine is { Line.PaymentId: not null };

    /// <summary>A payment is chosen in the statement: its receipt can be printed again.</summary>
    public bool CanPrintReceipt => CanReceive && SelectedLine is { Line.PaymentId: not null };

    // ------------------------------------------------------------------ the entry

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPayment), nameof(IsOpeningBalance), nameof(IsWriteOff), nameof(HasDate), nameof(SaveText), nameof(EntryHint))]
    private CustomerEntry _entry;

    public bool IsPayment
    {
        get => Entry == CustomerEntry.Payment;
        set => Choose(value, CustomerEntry.Payment);
    }

    public bool IsOpeningBalance
    {
        get => Entry == CustomerEntry.OpeningBalance;
        set => Choose(value, CustomerEntry.OpeningBalance);
    }

    public bool IsWriteOff
    {
        get => Entry == CustomerEntry.WriteOff;
        set => Choose(value, CustomerEntry.WriteOff);
    }

    private void Choose(bool chosen, CustomerEntry entry)
    {
        if (chosen)
        {
            Entry = entry;
        }
    }

    public bool HasDate => !IsWriteOff;
    public string SaveText => Entry switch { CustomerEntry.Payment => "Receive payment", CustomerEntry.OpeningBalance => "Record balance", _ => "Write off" };

    public string EntryHint => Entry switch
    {
        CustomerEntry.Payment => "Money for shoes already sold on credit. It is not a second sale.",
        CustomerEntry.OpeningBalance => "What the customer owed before the shop used this system. Once for each customer.",
        _ => "For an amount the customer will never pay. It becomes an expense (bad debts).",
    };

    [ObservableProperty] private string _amountText = string.Empty;
    [ObservableProperty] private DateTime? _date;
    [ObservableProperty] private ReceiptOption? _option;
    [ObservableProperty] private string _reference = string.Empty;
    [ObservableProperty] private string _reason = string.Empty;
    [ObservableProperty] private bool _isInHand;
    [ObservableProperty] private string _takeBackReason = string.Empty;

    public override bool HasUnsavedChanges => AmountText.Length > 0;

    partial void OnSelectedChanged(CustomerBalanceRow? value)
    {
        if (!_loading)
        {
            AmountText = string.Empty;
            _ = RunAsync(ReadStatementAsync);
        }
    }

    // ------------------------------------------------------------------ loading

    protected override async Task ReadAsync()
    {
        if (CanReceive)
        {
            var options = await _customers.GetPaymentOptionsAsync();
            if (!options.SequenceEqual(Options))
            {
                var chosen = Option?.MethodId;
                Options.Clear();
                foreach (var option in options)
                {
                    Options.Add(option);
                }

                Option = Options.FirstOrDefault(o => o.MethodId == chosen) ?? Options.FirstOrDefault();
            }
        }

        var items = await _customers.GetListAsync(Search);
        var selected = _wanted ?? Selected?.Item.Id;
        _wanted = null;
        _loading = true;
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(new CustomerBalanceRow(item));
        }

        Selected = Items.FirstOrDefault(i => i.Item.Id == selected);
        _loading = false;
        Summary = $"Owed to the shop: {Amounts.Format(items.Where(i => i.Balance > 0).Sum(i => i.Balance))}"
            + (items.Where(i => i.Balance < 0).Sum(i => -i.Balance) is > 0 and var inHand ? $" · customers have {Amounts.Format(inHand)} in hand" : string.Empty);
        ListHint = string.IsNullOrWhiteSpace(Search) ? "Search by name or phone to find any customer." : "Check the spelling. New customers are added on the Point of Sale.";
        await ReadStatementAsync();
    }

    private async Task ReadStatementAsync()
    {
        if (Selected is not { } row)
        {
            Statement.Clear();
            return;
        }

        var statement = await _customers.GetStatementAsync(row.Item.Id, DayOf(From), DayOf(To));
        if (Selected != row)
        {
            return; // another customer was chosen meanwhile
        }

        Statement.Clear();
        if (statement.BroughtForward != 0)
        {
            Statement.Add(new CustomerStatementRow(new CustomerStatementLine(statement.From, "Balance before", null, string.Empty, 0m, statement.BroughtForward, null)));
        }

        foreach (var line in statement.Lines)
        {
            Statement.Add(new CustomerStatementRow(line));
        }
    }

    /// <summary>Has this customer chosen when the tab is loaded next.</summary>
    public void ShowCustomer(Guid id, string code)
    {
        (Search, AmountText) = (code, string.Empty);
        _wanted = id;
        if (CanReceive)
        {
            Entry = CustomerEntry.Payment;
        }
    }

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    [RelayCommand]
    private Task ShowStatementAsync() => RunAsync(ReadStatementAsync);

    // ------------------------------------------------------------------ saving

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Selected?.Item is not { } customer)
        {
            return;
        }

        if (IsWriteOff && !_dialogs.Confirm($"Write off what {customer.Name} owes?",
                "The customer no longer owes the amount. It becomes an expense (bad debts) and lowers the profit.", "Write it off", "Keep it", destructive: true))
        {
            return;
        }

        var message = string.Empty;
        Guid? received = null;
        if (await RunAsync(async () =>
            {
                var amount = AmountOf(AmountText);
                switch (Entry)
                {
                    case CustomerEntry.Payment:
                        var option = Option ?? throw new AppValidationException("Choose how the customer paid.");
                        var paid = await _customers.ReceivePaymentAsync(new CustomerPaymentRequest(_key, customer.Id, option.MethodId, amount, DayOf(Date), Reference));
                        message = $"{paid.Number}: {Amounts.Format(paid.Amount)} received from {customer.Name}. Balance now: {BalanceOf(paid.Balance)}.";
                        received = paid.Id;
                        break;
                    case CustomerEntry.OpeningBalance:
                        await _customers.SetOpeningBalanceAsync(customer.Id, IsInHand ? -amount : amount, DayOf(Date), _key);
                        message = $"The earlier balance of {customer.Name} was recorded.";
                        break;
                    default:
                        await _customers.WriteOffAsync(customer.Id, amount, Reason, _key);
                        message = $"{Amounts.Format(amount)} owed by {customer.Name} was written off.";
                        break;
                }

                _key = Guid.CreateVersion7();
                (AmountText, Reference, Reason) = (string.Empty, string.Empty, string.Empty);
                await ReadAsync();
            }))
        {
            StatusMessage = message;
            if (received is { } id && _dialogs.Confirm("Print the payment receipt?", message, "Print", "Not now"))
            {
                await ShowReceiptAsync(id, again: false);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanPrintReceipt))]
    private Task PrintReceiptAsync() => SelectedLine is { Line.PaymentId: { } paymentId } ? ShowReceiptAsync(paymentId, again: true) : Task.CompletedTask;

    /// <summary>The payment receipt in the preview: paper, printer, copies, or a PDF.</summary>
    private async Task ShowReceiptAsync(Guid paymentId, bool again)
    {
        CustomerPaymentReceipt? receipt = null;
        Application.Receipts.ReceiptSettings? settings = null;
        string? printer = null;
        if (!await RunAsync(async () =>
            {
                receipt = await _customers.GetPaymentReceiptAsync(paymentId, again);
                settings = await _settings.GetReceiptsAsync();
                printer = (await _settings.GetHardwareAsync()).ReceiptPrinter;
            }, StatusMessage))
        {
            return;
        }

        if (_dialogs.ShowReceiptPreview(_receipts.CustomerPayment(receipt!), settings!, printer, _receipts.Printers()) is { } done)
        {
            StatusMessage = done;
        }
    }

    [RelayCommand]
    private async Task TakeBackAsync()
    {
        if (SelectedLine is not { Line.PaymentId: { } paymentId } row || !CanCorrect)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(TakeBackReason))
        {
            ErrorMessage = "Type why the payment is wrong.";
            return;
        }

        if (!_dialogs.Confirm($"Take back payment {row.Line.Number}?", $"{row.LessText} of {row.DateText}\n\nThe customer owes this amount again. Both entries stay in the history.",
                "Take it back", "Keep it", destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _customers.ReversePaymentAsync(paymentId, TakeBackReason, _takeBackKey);
            _takeBackKey = Guid.CreateVersion7();
            TakeBackReason = string.Empty;
            await ReadAsync();
        }, $"Payment {row.Line.Number} was taken back.");
    }
}

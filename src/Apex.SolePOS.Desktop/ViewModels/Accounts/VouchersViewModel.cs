using System.Collections.ObjectModel;
using System.ComponentModel;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record VoucherRow(VoucherItem Item)
{
    public string DateText => Dates.Show(Item.Date);
    public string KindText => VoucherService.NameOf(Item.Kind) + (Item.IsReversal ? " (reversal)" : string.Empty);
    public string AmountText => Amounts.Format(Item.Amount);
    public string StateText => Item.IsReversed ? "Taken back" : string.Empty;
}

public sealed record VoucherLineRow(string Account, string Debit, string Credit, string? Memo);

/// <summary>One account of the voucher being entered.</summary>
public sealed partial class VoucherEntryLine : ObservableObject
{
    [ObservableProperty] private AccountOption? _account;
    [ObservableProperty] private string _amountText = string.Empty;
    [ObservableProperty] private string _debitText = string.Empty;
    [ObservableProperty] private string _creditText = string.Empty;
    [ObservableProperty] private string _memo = string.Empty;

    public bool IsEmpty => Account is null && AmountText.Length == 0 && DebitText.Length == 0 && CreditText.Length == 0 && Memo.Length == 0;
}

/// <summary>
/// The Vouchers tab: money paid or received that has no page of its own, transfers between the shop's own cash and
/// banks, the accountant's journal entries and the opening balances.
/// </summary>
public sealed partial class VouchersViewModel : AccountsTabViewModel
{
    private readonly IVoucherService _vouchers;
    private readonly IBusinessProfileService _business;
    private readonly PurchaseDocuments _documents;
    private readonly DialogService _dialogs;
    private Guid _key = Guid.CreateVersion7();
    private Guid _reverseKey = Guid.CreateVersion7();
    private VoucherDetails? _details;
    private bool _loading;

    public VouchersViewModel(IVoucherService vouchers, IBusinessProfileService business, PurchaseDocuments documents, CurrentSession session, DialogService dialogs,
        TimeProvider timeProvider, DisplayTimeZone timeZone)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _vouchers = vouchers;
        _business = business;
        _documents = documents;
        _dialogs = dialogs;
        CanPost = session.HasPermission(Permissions.AccountsPostJournal);
        (_from, _to, _date) = (Today.AddDays(-89), Today, Today);
        _filter = Filters[0];
        _kind = Kinds[0];
        AddLine();
    }

    public bool CanPost { get; }

    // ------------------------------------------------------------------ the list

    public IReadOnlyList<Choice<VoucherKind?>> Filters { get; } =
    [
        new(null, "All vouchers"),
        new(VoucherKind.Payment, "Payment vouchers"),
        new(VoucherKind.Receipt, "Receipt vouchers"),
        new(VoucherKind.Contra, "Contra vouchers"),
        new(VoucherKind.Journal, "Journal vouchers"),
        new(VoucherKind.Opening, "Opening balances"),
    ];

    public ObservableCollection<VoucherRow> Items { get; } = [];

    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;
    [ObservableProperty] private Choice<VoucherKind?> _filter;
    [ObservableProperty] private VoucherRow? _selectedItem;

    partial void OnFilterChanged(Choice<VoucherKind?> value) => _ = RunAsync(ReadAsync);

    partial void OnSelectedItemChanged(VoucherRow? value)
    {
        if (value is not null && !_loading)
        {
            _ = RunAsync(() => OpenAsync(value.Item.Id));
        }
    }

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    protected override async Task ReadAsync()
    {
        var items = await _vouchers.GetListAsync(DayOf(From), DayOf(To), Filter.Value);
        _loading = true;
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(new VoucherRow(item));
        }

        SelectedItem = Items.FirstOrDefault(i => i.Item.Id == _details?.Item.Id);
        _loading = false;
        if (CanPost)
        {
            await LoadAccountsAsync();
        }
    }

    // ------------------------------------------------------------------ one voucher

    public ObservableCollection<VoucherLineRow> DetailLines { get; } = [];
    [ObservableProperty] private string _detailTitle = string.Empty;
    [ObservableProperty] private string _detailText = string.Empty;
    [ObservableProperty] private string _reverseReason = string.Empty;

    public bool HasDetails => _details is not null;
    public bool ShowsForm => CanPost && _details is null;
    public bool ShowsHint => !CanPost && _details is null;
    public bool CanReverse => CanPost && _details is { Item: { IsReversal: false, IsReversed: false } };

    private async Task OpenAsync(Guid id)
    {
        var details = await _vouchers.GetAsync(id);
        DetailLines.Clear();
        foreach (var line in details.Lines)
        {
            DetailLines.Add(new VoucherLineRow(line.Account, line.Debit == 0 ? string.Empty : Amounts.Format(line.Debit), line.Credit == 0 ? string.Empty : Amounts.Format(line.Credit),
                line.Memo));
        }

        var item = details.Item;
        DetailTitle = $"{VoucherService.NameOf(item.Kind)} {item.Number}";
        DetailText = string.Join(" · ", new[]
        {
            Dates.Show(item.Date), Amounts.Format(item.Amount), item.Description, item.Party, string.IsNullOrWhiteSpace(item.Reference) ? null : $"Ref. {item.Reference}",
            $"Journal {item.JournalNumber}", $"by {item.EnteredBy}", item.IsReversed ? "Taken back" : null,
        }.Where(t => !string.IsNullOrWhiteSpace(t)));
        ReverseReason = string.Empty;
        ShowDetails(details);
    }

    private void ShowDetails(VoucherDetails? details)
    {
        _details = details;
        OnPropertyChanged(nameof(HasDetails));
        OnPropertyChanged(nameof(ShowsForm));
        OnPropertyChanged(nameof(ShowsHint));
        OnPropertyChanged(nameof(CanReverse));
    }

    [RelayCommand]
    private void CloseDetails()
    {
        SelectedItem = null;
        ShowDetails(null);
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        BusinessProfileDto? business = null;
        if (_details is { } details && await RunAsync(async () => business = await _business.GetAsync(), StatusMessage))
        {
            _dialogs.ShowPrintPreview(PrintPreview.Of($"Voucher {details.Item.Number}", () => _documents.AccountVoucher(details, business)));
        }
    }

    [RelayCommand]
    private async Task ReverseAsync()
    {
        if (_details is not { } details || !CanReverse)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ReverseReason))
        {
            ErrorMessage = "Type why the voucher is wrong.";
            return;
        }

        if (!_dialogs.Confirm($"Take back {details.Item.Number}?", $"{DetailText}\n\nA new voucher takes it back with today's date. Both stay in the books.", "Take it back", "Keep it",
                destructive: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _vouchers.ReverseAsync(details.Item.Id, ReverseReason, _reverseKey);
            _reverseKey = Guid.CreateVersion7();
            await OpenAsync(details.Item.Id);
            await ReadAsync();
        }, $"{details.Item.Number} was taken back.");
    }

    // ------------------------------------------------------------------ a new voucher

    public IReadOnlyList<Choice<VoucherKind>> Kinds { get; } =
    [
        new(VoucherKind.Payment, "Money paid"),
        new(VoucherKind.Receipt, "Money received"),
        new(VoucherKind.Contra, "Transfer"),
        new(VoucherKind.Journal, "Journal"),
        new(VoucherKind.Opening, "Opening balances"),
    ];

    public ObservableCollection<AccountOption> MoneyAccounts { get; } = [];
    public ObservableCollection<AccountOption> OtherAccounts { get; } = [];
    public ObservableCollection<VoucherEntryLine> Lines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle), nameof(IsMoneyKind), nameof(IsContra), nameof(HasLines), nameof(IsJournalKind), nameof(UsesMoney), nameof(MoneyLabel), nameof(KindHint),
        nameof(TotalText))]
    private Choice<VoucherKind> _kind;

    [ObservableProperty] private DateTime? _date;
    [ObservableProperty] private AccountOption? _money;
    [ObservableProperty] private AccountOption? _moneyTo;
    [ObservableProperty] private string _transferText = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _party = string.Empty;
    [ObservableProperty] private string _reference = string.Empty;

    public string FormTitle => "New " + VoucherService.NameOf(Kind.Value).ToLowerInvariant();
    public bool IsMoneyKind => Kind.Value is VoucherKind.Payment or VoucherKind.Receipt;
    public bool IsContra => Kind.Value == VoucherKind.Contra;
    public bool IsJournalKind => Kind.Value is VoucherKind.Journal or VoucherKind.Opening;
    public bool HasLines => !IsContra;
    public bool UsesMoney => !IsJournalKind;
    public string MoneyLabel => Kind.Value switch { VoucherKind.Receipt => "Received into", VoucherKind.Contra => "From", _ => "Paid from" };

    public string KindHint => Kind.Value switch
    {
        VoucherKind.Payment => "Money paid that has no page of its own: equipment, deposits, loans paid back, tax. Expenses, suppliers and the owner's money have their own pages.",
        VoucherKind.Receipt => "Money received that is not a sale: a loan, a deposit paid back, commission or other income.",
        VoucherKind.Contra => "The shop's own money moved: between banks, or from the bank to petty cash. Cash of the till is moved on Cash and Shifts.",
        VoucherKind.Journal => "For the accountant: any balanced entry. Debits and credits must be equal.",
        _ => "What the shop had and owed when it started using the system. The difference goes to opening balance equity by itself.",
    };

    public override bool HasUnsavedChanges => CanPost && (TransferText.Length > 0 || Description.Length > 0 || Party.Length > 0 || Lines.Any(l => !l.IsEmpty));

    public string TotalText
    {
        get
        {
            static decimal Sum(IEnumerable<string> texts) => texts.Sum(t => TillMath.Amount(t) ?? 0m);
            if (!IsJournalKind)
            {
                return $"Total {Amounts.Format(Sum(Lines.Select(l => l.AmountText)))}";
            }

            var (debit, credit) = (Sum(Lines.Select(l => l.DebitText)), Sum(Lines.Select(l => l.CreditText)));
            var difference = Math.Abs(debit - credit);
            return $"Debit {Amounts.Format(debit)} · Credit {Amounts.Format(credit)}" + (difference == 0 ? string.Empty
                : Kind.Value == VoucherKind.Opening ? $" · {Amounts.Format(difference)} to opening balance equity"
                : $" · {Amounts.Format(difference)} {(debit > credit ? "credit" : "debit")} missing");
        }
    }

    partial void OnKindChanged(Choice<VoucherKind> value)
    {
        while (IsJournalKind && Lines.Count < 2)
        {
            AddLine();
        }

        _ = RunAsync(LoadAccountsAsync);
    }

    private async Task LoadAccountsAsync()
    {
        var kind = Kind.Value;
        var offered = await _vouchers.GetAccountsAsync(kind);
        if (kind != Kind.Value)
        {
            return; // another kind was chosen meanwhile
        }

        var (money, moneyTo) = (Money?.Id, MoneyTo?.Id);
        Fill(MoneyAccounts, offered.Money);
        Money = MoneyAccounts.FirstOrDefault(a => a.Id == money) ?? MoneyAccounts.FirstOrDefault();
        MoneyTo = MoneyAccounts.FirstOrDefault(a => a.Id == moneyTo);
        var chosen = Lines.Select(l => l.Account?.Id).ToList();
        Fill(OtherAccounts, offered.Accounts);
        for (var i = 0; i < Lines.Count; i++)
        {
            Lines[i].Account = OtherAccounts.FirstOrDefault(a => a.Id == chosen[i]);
        }
    }

    private static void Fill(ObservableCollection<AccountOption> list, IReadOnlyList<AccountOption> items)
    {
        if (list.SequenceEqual(items))
        {
            return;
        }

        list.Clear();
        foreach (var item in items)
        {
            list.Add(item);
        }
    }

    [RelayCommand]
    private void AddLine()
    {
        if (Lines.Count >= VoucherService.MaxLines)
        {
            ErrorMessage = $"A voucher can have at most {VoucherService.MaxLines} lines.";
            return;
        }

        var line = new VoucherEntryLine();
        line.PropertyChanged += OnLineChanged;
        Lines.Add(line);
    }

    [RelayCommand]
    private void RemoveLine(VoucherEntryLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        line.PropertyChanged -= OnLineChanged;
        Lines.Remove(line);
        if (Lines.Count == 0)
        {
            AddLine();
        }

        OnPropertyChanged(nameof(TotalText));
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(TotalText));

    [RelayCommand]
    private void ClearForm()
    {
        foreach (var line in Lines)
        {
            line.PropertyChanged -= OnLineChanged;
        }

        Lines.Clear();
        do
        {
            AddLine();
        }
        while (IsJournalKind && Lines.Count < 2);

        (TransferText, Description, Party, Reference, MoneyTo) = (string.Empty, string.Empty, string.Empty, string.Empty, null);
        OnPropertyChanged(nameof(TotalText));
    }

    private List<VoucherLineInput> ReadLines()
    {
        if (IsContra)
        {
            if (Money is null || MoneyTo is null)
            {
                throw new AppValidationException("Choose where the money goes from and to.");
            }

            var amount = AmountOf(TransferText);
            return [new VoucherLineInput(Money.Id, 0m, amount), new VoucherLineInput(MoneyTo.Id, amount, 0m)];
        }

        var lines = new List<VoucherLineInput>();
        foreach (var line in Lines.Where(l => !l.IsEmpty))
        {
            var account = line.Account ?? throw new AppValidationException("Choose an account on every line.");
            lines.Add(Kind.Value switch
            {
                VoucherKind.Payment => new VoucherLineInput(account.Id, AmountOf(line.AmountText), 0m, line.Memo),
                VoucherKind.Receipt => new VoucherLineInput(account.Id, 0m, AmountOf(line.AmountText), line.Memo),
                _ => new VoucherLineInput(account.Id, Side(line.DebitText), Side(line.CreditText), line.Memo),
            });
        }

        return lines;

        static decimal Side(string text) =>
            string.IsNullOrWhiteSpace(text) ? 0m : TillMath.Amount(text) ?? throw new AppValidationException($"\"{text}\" is not an amount in rupees.");
    }

    [RelayCommand]
    private async Task PostAsync()
    {
        var number = string.Empty;
        var kind = Kind.Value;
        if (await RunAsync(async () =>
            {
                var request = new VoucherRequest(_key, kind, DayOf(Date), Description, Party, Reference, IsMoneyKind ? Money?.Id : null, ReadLines());
                number = (await _vouchers.PostAsync(request)).Number;
                _key = Guid.CreateVersion7();
                ClearForm();
                await ReadAsync();
            }))
        {
            StatusMessage = $"{VoucherService.NameOf(kind)} {number} was recorded.";
        }
    }
}

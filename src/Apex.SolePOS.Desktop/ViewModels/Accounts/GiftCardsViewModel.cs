using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record GiftCardRow(GiftCardItem Item)
{
    public string BalanceText => Amounts.Format(Item.Balance);
    public string IssuedText => Dates.Show(Item.IssuedOn);
    public string ExpiresText => Item.ExpiresOn is { } date ? Dates.Show(date) : "No end date";
    public string StateText => !Item.IsActive ? "Ended" : Item.IsExpired ? "Expired" : "In use";
}

public sealed record GiftCardMoveRow(GiftCardHistoryRow Item, string When)
{
    public string ChangeText => (Item.Change < 0 ? "-" : "+") + Amounts.Format(Math.Abs(Item.Change));
    public string BalanceText => Amounts.Format(Item.BalanceAfter);
    public string Details => string.Join(" · ", new[] { Item.Sale, Item.By }.Where(t => !string.IsNullOrWhiteSpace(t)));
}

public enum GiftCardEntry
{
    Sell = 0,
    TopUp = 1,
    End = 2,
}

/// <summary>The Gift cards tab. Money on a card is owed to its holder, so selling a card is not a sale yet.</summary>
public sealed partial class GiftCardsViewModel : AccountsTabViewModel
{
    private readonly IGiftCardService _cards;
    private readonly ICustomerAccountService _customers;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private Guid _key = Guid.CreateVersion7();
    private bool _loading;

    public GiftCardsViewModel(IGiftCardService cards, ICustomerAccountService customers, CurrentSession session, DialogService dialogs, TimeProvider timeProvider, DisplayTimeZone timeZone)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _cards = cards;
        _customers = customers;
        _dialogs = dialogs;
        _timeZone = timeZone;
        CanSell = session.HasPermission(Permissions.AccountsReceivePayments);
        CanEnd = session.HasPermission(Permissions.AccountsPostJournal);
        _entry = CanSell ? GiftCardEntry.Sell : GiftCardEntry.End;
    }

    public bool CanSell { get; }
    public bool CanEnd { get; }
    public bool ShowsForm => CanSell || CanEnd;
    public ObservableCollection<GiftCardRow> Items { get; } = [];

    /// <summary>Everything that happened to the chosen card, latest first.</summary>
    public ObservableCollection<GiftCardMoveRow> History { get; } = [];

    public ObservableCollection<ReceiptOption> Options { get; } = [];
    public ObservableCollection<ExpensePaymentOption> PayBackOptions { get; } = [];

    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private string _summary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardText), nameof(CanKeepRest), nameof(PaysBack), nameof(HasCard), nameof(HistoryText))]
    private GiftCardRow? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSell), nameof(IsTopUp), nameof(IsEnd), nameof(IsMoneyIn), nameof(SaveText), nameof(Hint), nameof(CardText), nameof(CanKeepRest), nameof(PaysBack))]
    private GiftCardEntry _entry;

    public bool IsSell
    {
        get => Entry == GiftCardEntry.Sell;
        set => Choose(value, GiftCardEntry.Sell);
    }

    public bool IsTopUp
    {
        get => Entry == GiftCardEntry.TopUp;
        set => Choose(value, GiftCardEntry.TopUp);
    }

    public bool IsEnd
    {
        get => Entry == GiftCardEntry.End;
        set => Choose(value, GiftCardEntry.End);
    }

    private void Choose(bool chosen, GiftCardEntry entry)
    {
        if (chosen)
        {
            Entry = entry;
        }
    }

    public bool IsMoneyIn => !IsEnd;
    public string SaveText => Entry switch { GiftCardEntry.Sell => "Sell the card", GiftCardEntry.TopUp => "Add the money", _ => "End the card" };

    public string Hint => Entry switch
    {
        GiftCardEntry.Sell => "The money is owed to the card holder until the card is used at the till. It becomes a sale then.",
        GiftCardEntry.TopUp => "Choose the card in the list, then type how much to add.",
        _ => "Choose the card in the list. What is left is paid back. Only when the card has expired may the shop keep it.",
    };

    public string? CardText => IsSell ? null : Selected is { } row ? $"Card {row.Item.CardNumber} · {row.BalanceText} left" : "No card chosen yet";

    /// <summary>Only an expired card may be ended without paying the rest back.</summary>
    public bool CanKeepRest => IsEnd && Selected?.Item.IsExpired == true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaysBack))]
    private bool _keepsRest;

    public bool PaysBack => IsEnd && !(KeepsRest && CanKeepRest);

    [ObservableProperty] private string _cardNumber = string.Empty;
    [ObservableProperty] private string _amountText = string.Empty;
    [ObservableProperty] private ReceiptOption? _option;
    [ObservableProperty] private ExpensePaymentOption? _payBackOption;
    [ObservableProperty] private string _reference = string.Empty;
    [ObservableProperty] private DateTime? _expiresOn;
    [ObservableProperty] private string _reason = string.Empty;

    public override bool HasUnsavedChanges => AmountText.Length > 0;

    public bool HasCard => Selected is not null;
    public string HistoryText => $"History of card {Selected?.Item.CardNumber}";

    partial void OnSelectedChanged(GiftCardRow? value)
    {
        KeepsRest = false;
        if (!_loading)
        {
            _ = RunAsync(ReadHistoryAsync, StatusMessage);
        }
    }

    private async Task ReadHistoryAsync()
    {
        var card = Selected;
        var rows = card is null ? [] : await _cards.GetHistoryAsync(card.Item.Id);
        if (Selected != card)
        {
            return; // another card was chosen meanwhile
        }

        History.Clear();
        foreach (var row in rows)
        {
            History.Add(new GiftCardMoveRow(row, _timeZone.Format(row.AtUtc, "dd-MMM-yyyy hh:mm tt")));
        }
    }

    protected override async Task ReadAsync()
    {
        if (CanSell)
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

        if (CanEnd && PayBackOptions.Count == 0)
        {
            foreach (var option in await _cards.GetPayBackOptionsAsync())
            {
                PayBackOptions.Add(option);
            }

            PayBackOption = PayBackOptions.FirstOrDefault();
        }

        var items = await _cards.GetListAsync(Search);
        var selected = Selected?.Item.Id;
        _loading = true;
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(new GiftCardRow(item));
        }

        Selected = Items.FirstOrDefault(i => i.Item.Id == selected);
        _loading = false;
        await ReadHistoryAsync();
        Summary = $"Owed to card holders: {Amounts.Format(items.Sum(i => i.Balance))}";
    }

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    private ReceiptOption Method => Option ?? throw new AppValidationException("Choose how the customer paid.");

    private Guid CardId => Selected?.Item.Id ?? throw new AppValidationException("Choose the card in the list.");

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsEnd && Selected is { } ending && !_dialogs.Confirm($"End card {ending.Item.CardNumber}?",
                $"{ending.BalanceText} is left on it. {(PaysBack ? "It is paid back to the holder." : "The shop keeps it as other income.")} The card cannot be used again.",
                "End the card", "Keep it", destructive: true))
        {
            return;
        }

        var message = string.Empty;
        if (await RunAsync(async () =>
            {
                switch (Entry)
                {
                    case GiftCardEntry.Sell:
                        var sold = await _cards.SellAsync(new SellGiftCardRequest(_key, CardNumber, AmountOf(AmountText), Method.MethodId, Reference,
                            ExpiresOn is { } date ? DateOnly.FromDateTime(date) : null, null));
                        message = $"Card {sold.CardNumber} was sold with {Amounts.Format(sold.Balance)} on it. Write this number on the card.";
                        break;
                    case GiftCardEntry.TopUp:
                        var filled = await _cards.TopUpAsync(new TopUpGiftCardRequest(_key, CardId, AmountOf(AmountText), Method.MethodId, Reference));
                        message = $"Card {filled.CardNumber} now has {Amounts.Format(filled.Balance)}.";
                        break;
                    default:
                        var ended = await _cards.EndAsync(new EndGiftCardRequest(_key, CardId, Reason, PaysBack ? PayBackOption?.MethodId : null, PaysBack ? PayBackOption?.CashSource : null,
                            Reference));
                        message = $"Card {ended.CardNumber} was ended.";
                        break;
                }

                _key = Guid.CreateVersion7();
                (CardNumber, AmountText, Reference, Reason, ExpiresOn) = (string.Empty, string.Empty, string.Empty, string.Empty, null);
                await ReadAsync();
            }))
        {
            StatusMessage = message;
        }
    }
}

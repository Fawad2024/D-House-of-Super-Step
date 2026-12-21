using System.Collections.ObjectModel;
using System.ComponentModel;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record ReturnMatchRow(ReturnSaleMatch Match, string When)
{
    public string TotalText => TillMath.Rs(Match.Total);
    public string PiecesText => Match.ReturnedPieces > 0 ? $"{Match.Pieces} ({Match.ReturnedPieces} back)" : Match.Pieces.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string CustomerText => Match.Customer is { } name ? name + (Match.Phone is { } phone ? " · " + phone : string.Empty) : "Walk-in";
}

public sealed record ConditionOption(ReturnCondition Condition, string Text);

/// <summary>A sold item on the selected sale: how many to bring back, in what condition and why.</summary>
public sealed partial class ReturnLineRow : ObservableObject
{
    public ReturnLineRow(ReturnableLine line, string defaultReason)
    {
        Line = line;
        _reason = defaultReason;
    }

    public ReturnableLine Line { get; }

    public static IReadOnlyList<ConditionOption> Conditions { get; } =
    [
        new(ReturnCondition.Resellable, "Good – back on the shelf"),
        new(ReturnCondition.Damaged, "Damaged or worn"),
        new(ReturnCondition.Defective, "Faulty (manufacturing)"),
    ];

    public string Text => $"{Line.ArticleNumber} {Line.Name}";
    public string Detail => $"{Line.Item} · sold {Line.Sold} at {TillMath.Rs(Line.UnitPrice)}" + (Line.Returned > 0 ? $" · {Line.Returned} already back" : string.Empty);
    public bool CanReturn => Line.Returnable > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Value), nameof(ValueText), nameof(IsChosen))]
    private int _quantity;

    [ObservableProperty]
    private ConditionOption _condition = Conditions[0];

    [ObservableProperty]
    private string _reason;

    public bool IsChosen => Quantity > 0;
    public decimal Value => Line.ValueOf(Quantity);
    public string ValueText => Quantity > 0 ? TillMath.Rs(Value) : string.Empty;

    [RelayCommand]
    private void More() => Quantity = Math.Min(Quantity + 1, Line.Returnable);

    [RelayCommand]
    private void Less() => Quantity = Math.Max(Quantity - 1, 0);

    [RelayCommand]
    private void All() => Quantity = Line.Returnable;
}

/// <summary>A size and colour of the replacement article, with what is in stock here.</summary>
public sealed record ReplacementOption(TillArticle Article, TillVariant Variant)
{
    public string Text => Variant.Label;
    public string Detail => (Variant.CanSell ? $"{Variant.Available} left" : Variant.IsActive ? "none in stock" : "not sold") + " · " + TillMath.Rs(Variant.RetailPrice);
    public bool CanSell => Variant.CanSell;
}

/// <summary>A new item the customer takes in the exchange.</summary>
public sealed record ReplacementRow(TillArticle Article, TillVariant Variant, int Quantity)
{
    public string Text => $"{Article.ArticleNumber} {Article.Name}";
    public string Detail => $"{Variant.Label} · {Quantity} × {TillMath.Rs(Variant.RetailPrice)}";
    public decimal Total => Quantity * Variant.RetailPrice;
    public string TotalText => TillMath.Rs(Total);
}

public sealed record ReturnHistoryRow(ReturnListItem Item, string When)
{
    public string ValueText => TillMath.Rs(Item.Value);
    public string RefundText => Item.RefundPaid > 0 ? TillMath.Rs(Item.RefundPaid) : string.Empty;
    public string NewSaleText => Item.NewSaleNumber is { } number ? $"{number} ({Item.ExchangeNumber})" : string.Empty;
}

public sealed record ReturnTotalRow(string Group, ReturnTotal Total)
{
    public string Text => $"{Total.Name}: {Total.Pieces} {(Total.Pieces == 1 ? "piece" : "pieces")} · {TillMath.Rs(Total.Amount)}";
}

/// <summary>
/// Returns and exchanges: find the original sale (invoice number or its receipt barcode, article, customer phone or
/// name, date), choose the pieces brought back with their condition and reason, then either pay back (cash, transfer,
/// wallet, card or customer credit) or exchange them for other sizes, colours or articles. The original invoice is never
/// changed: every return is its own document. <see cref="ReturnService"/> checks the policy, quantities, refund limits
/// and permissions again when the return is completed.
/// </summary>
public sealed partial class ReturnsViewModel : PageViewModel
{
    private readonly DialogService _dialogs;
    private readonly ReturnService _returns;
    private readonly SaleService _sales;
    private readonly BusinessProfileService _business;
    private readonly SystemSettingsService _settings;
    private readonly ReceiptOutput _receipts;
    private readonly DisplayTimeZone _timeZone;
    private Guid _key = Guid.CreateVersion7();
    private Guid? _printedReturn;
    private ReceiptPrinting _printing = ReceiptPrinting.Ask;

    public ReturnsViewModel(ReturnService returns, SaleService sales, BusinessProfileService business, SystemSettingsService settings, ReceiptOutput receipts,
        DisplayTimeZone timeZone, TimeProvider timeProvider, DialogService dialogs)
    {
        _dialogs = dialogs;
        _settings = settings;
        _returns = returns;
        _sales = sales;
        _business = business;
        _receipts = receipts;
        _timeZone = timeZone;
        var today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        _historyFrom = today;
        _historyTo = today;
        Lines.CollectionChanged += (_, _) => Recalculate();
        Replacements.CollectionChanged += (_, _) => Recalculate();
    }

    public override string Title => "Returns and Exchanges";
    public override string Subtitle => Desk is null ? "Take back or exchange sold items." : $"Returned pieces go back to {Desk.LocationName}; damaged ones to {Desk.DamagedLocationName}.";
    public override bool HasUnsavedChanges => Result is null && (Lines.Any(l => l.IsChosen) || Replacements.Count > 0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(CanReturn), nameof(CanExchange), nameof(CanSeeAll), nameof(PolicyText))]
    private ReturnDesk? _desk;

    public bool CanReturn => Desk?.CanReturn == true;
    public bool CanExchange => Desk?.CanExchange == true;
    public bool CanSeeAll => Desk?.CanSeeAll == true;

    public string PolicyText => Desk?.Policy is not { } policy
        ? string.Empty
        : string.Join(" · ", new[]
        {
            policy.ReturnDays is { } r ? $"Refunds within {r} days" : "No refund period set",
            policy.ExchangeDays is { } e ? $"exchanges within {e} days" : "no exchange period set",
            policy.RefundApprovalLimit > 0 ? $"refunds above {TillMath.Rs(policy.RefundApprovalLimit)} need a manager" : null,
            policy.MoneyRefunds ? null : "no money back (customer credit only)",
        }.Where(t => t is not null));

    [ObservableProperty] private int _selectedTab;

    // ------------------------------------------------------------------ finding the sale

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private DateTime? _searchFrom;
    [ObservableProperty] private DateTime? _searchTo;
    public ObservableCollection<ReturnMatchRow> Matches { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMatches))]
    private ReturnMatchRow? _selectedMatch;

    public bool HasMatches => Matches.Count > 0;

    // ------------------------------------------------------------------ the sale and the returned pieces

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSale), nameof(SaleHeading), nameof(SaleInfo), nameof(PolicyWarning), nameof(EarlierText), nameof(SaleCustomerText))]
    private ReturnableSale? _sale;

    public bool HasSale => Sale is not null;
    public string SaleHeading => Sale is null ? string.Empty : $"Invoice {Sale.Number} · {TillMath.Rs(Sale.Total)}";

    public string SaleInfo => Sale is null
        ? string.Empty
        : $"{_timeZone.Format(Sale.PostedAtUtc, "dd MMM yyyy hh:mm tt")} ({DaysText(Sale.DaysSinceSale)}) · {Sale.Cashier}\nPaid by {string.Join(", ", Sale.Payments)}";

    public string SaleCustomerText => Sale?.Customer is { } c ? $"{c.Name}" + (c.Phone is { } p ? $" · {p}" : string.Empty) : "Walk-in customer";

    public string? PolicyWarning => Sale is null
        ? null
        : string.Join(" ", new[] { Sale.ReturnPeriodNote, Sale.ExchangePeriodNote }.Where(n => n is not null)) is { Length: > 0 } text ? text : null;

    public string? EarlierText => Sale is { EarlierReturns.Count: > 0 }
        ? "Earlier: " + string.Join(", ", Sale.EarlierReturns.Select(r => $"{r.Number} ({r.Pieces} {(r.Pieces == 1 ? "piece" : "pieces")}, {r.How.ToLowerInvariant()})"))
        : null;

    public ObservableCollection<ReturnLineRow> Lines { get; } = [];
    public IReadOnlyList<string> Reasons => Desk?.Reasons ?? [];

    [ObservableProperty] private string _returnedText = "Choose the pieces brought back.";
    [ObservableProperty] private decimal _returnedValue;

    // ------------------------------------------------------------------ refund or exchange

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRefund), nameof(ActionText))]
    private bool _isExchange;

    public bool IsRefund
    {
        get => !IsExchange;
        set => IsExchange = !value;
    }

    public ObservableCollection<TillPaymentMethod> RefundMethods { get; } = [];
    public ObservableCollection<TillPaymentMethod> PaymentMethods { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRefundReference), nameof(NeedsCreditCustomer), nameof(RefundReferenceLabel))]
    private TillPaymentMethod? _refundMethod;

    [ObservableProperty] private string _refundReference = string.Empty;

    /// <summary>What is paid back after the points that had paid for the items are given back.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRefundMethod), nameof(NeedsRefundReference), nameof(NeedsCreditCustomer))]
    private decimal _moneyBack;

    /// <summary>What happens to the customer's loyalty points; null when the sale moved none.</summary>
    [ObservableProperty] private string? _pointsText;

    /// <summary>False when the points cover everything: no money goes back.</summary>
    public bool NeedsRefundMethod => MoneyBack > 0 || ReturnedValue == 0;

    public bool NeedsRefundReference => (IsExchange || NeedsRefundMethod) && RefundMethod is { Kind: not (PaymentKind.Cash or PaymentKind.CustomerAccount) };
    public bool NeedsCreditCustomer => NeedsRefundMethod && RefundMethod?.Kind == PaymentKind.CustomerAccount && Sale is { Customer: null };

    public string RefundReferenceLabel => RefundMethod switch
    {
        { Kind: PaymentKind.Card } => "Card reversal slip number (never the card number)",
        { RequiresReference: true } => "Transaction number",
        _ => "Reference (optional)",
    };

    [ObservableProperty] private string _customerSearch = string.Empty;
    public ObservableCollection<TillCustomer> Customers { get; } = [];
    [ObservableProperty] private TillCustomer? _creditCustomer;

    [ObservableProperty] private string _articleText = string.Empty;
    public ObservableCollection<MatchRow> ArticleMatches { get; } = [];
    public ObservableCollection<ReplacementOption> ReplacementOptions { get; } = [];
    [ObservableProperty] private ReplacementOption? _selectedOption;
    [ObservableProperty] private string _replacementQuantity = "1";
    public ObservableCollection<ReplacementRow> Replacements { get; } = [];
    [ObservableProperty] private ReplacementRow? _selectedReplacement;

    [ObservableProperty] private string _newItemsText = TillMath.Rs(0);
    [ObservableProperty] private string _differenceText = string.Empty;
    [ObservableProperty] private bool _customerPays;
    [ObservableProperty] private bool _shopPays;
    [ObservableProperty] private TillPaymentMethod? _paymentMethod;
    [ObservableProperty] private string _amountReceivedText = string.Empty;
    [ObservableProperty] private string _paymentReference = string.Empty;
    [ObservableProperty] private decimal _difference;

    [ObservableProperty] private string _notes = string.Empty;

    public string ActionText => IsExchange ? "Complete exchange" : "Complete return";

    // ------------------------------------------------------------------ approval and result

    [ObservableProperty] private bool _isApprovalOpen;
    [ObservableProperty] private string _approvalMessage = string.Empty;
    [ObservableProperty] private string _managerUsername = string.Empty;
    [ObservableProperty] private string _managerPassword = string.Empty;
    [ObservableProperty] private string _approvalReason = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult), nameof(ResultHeading), nameof(ResultDetail), nameof(CanEditLines))]
    private ReturnResult? _result;

    public bool HasResult => Result is not null;

    /// <summary>The pieces can be changed until the return is completed.</summary>
    public bool CanEditLines => Result is null;

    public string ResultHeading => Result switch
    {
        null => string.Empty,
        { IsExchange: true } r => $"Exchange {r.ExchangeNumber} completed",
        { } r => $"Return {r.Number} completed",
    };

    public string ResultDetail => Result switch
    {
        null => string.Empty,
        { } r => ResultMoney(r) + (r.PointsBack > 0 ? $"\n{r.PointsBack:#,##0} points given back" : string.Empty) + (r.PointsTakenBack > 0 ? $"\n{r.PointsTakenBack:#,##0} points taken back" : string.Empty),
    };

    private static string ResultMoney(ReturnResult result) => result switch
    {
        { IsExchange: true } r => $"{r.Pieces} returned ({TillMath.Rs(r.Value)}) · new sale {r.NewSaleNumber} {TillMath.Rs(r.NewSaleTotal)}"
            + (r.CustomerPaid > 0 ? $"\nCustomer paid {TillMath.Rs(r.CustomerPaid)}" + (r.Change > 0 ? $" · give change {TillMath.Rs(r.Change)}" : string.Empty) : string.Empty)
            + (r.RefundPaid > 0 ? $"\nPay back {TillMath.Rs(r.RefundPaid)} by {r.RefundMethod}" : string.Empty)
            + (r.CustomerPaid == 0 && r.RefundPaid == 0 ? "\nEqual value: no money changes hands." : string.Empty),
        { RefundPaid: 0 } r => $"{r.Pieces} {(r.Pieces == 1 ? "piece" : "pieces")} back · nothing to pay back",
        { } r => $"{r.Pieces} {(r.Pieces == 1 ? "piece" : "pieces")} back · " + (r.RefundMethod == SystemPaymentMethods.CustomerCredit
            ? $"{TillMath.Rs(r.RefundPaid)} added to the customer's credit"
            : $"pay back {TillMath.Rs(r.RefundPaid)} by {r.RefundMethod}"),
    };

    // ------------------------------------------------------------------ history

    [ObservableProperty] private DateTime? _historyFrom;
    [ObservableProperty] private DateTime? _historyTo;
    [ObservableProperty] private string _historySearch = string.Empty;
    [ObservableProperty] private string _historySummary = string.Empty;
    [ObservableProperty] private string _historyMoney = string.Empty;
    [ObservableProperty] private bool _historyOwnOnly;
    public ObservableCollection<ReturnHistoryRow> History { get; } = [];
    public ObservableCollection<ReturnTotalRow> HistoryTotals { get; } = [];
    [ObservableProperty] private ReturnHistoryRow? _selectedHistory;

    // ------------------------------------------------------------------ loading

    public override async Task LoadAsync()
    {
        ReturnDesk? desk = null;
        if (!await RunAsync(async () =>
            {
                desk = await _returns.GetDeskAsync();
                _printing = (await _settings.GetSalesAsync()).ReceiptPrinting;
            }, StatusMessage))
        {
            return;
        }

        Desk = desk;
        OnPropertyChanged(nameof(Reasons));
        Fill(RefundMethods, desk!.RefundMethods);
        Fill(PaymentMethods, desk.PaymentMethods.Where(m => m.Kind is not (PaymentKind.GiftCard or PaymentKind.LoyaltyPoints)));
        RefundMethod = RefundMethods.FirstOrDefault(m => m.Kind == PaymentKind.Cash) ?? RefundMethods.FirstOrDefault();
        PaymentMethod = PaymentMethods.FirstOrDefault(m => m.Kind == PaymentKind.Cash) ?? PaymentMethods.FirstOrDefault();
        IsExchange = !desk.CanReturn;
    }

    public override void OnNavigatedFrom() => ManagerPassword = string.Empty;

    [RelayCommand]
    private async Task FindAsync()
    {
        IReadOnlyList<ReturnSaleMatch>? found = null;
        var search = new ReturnSearch(SearchText, SearchFrom is { } from ? DateOnly.FromDateTime(from) : null, SearchTo is { } to ? DateOnly.FromDateTime(to) : null);
        if (string.IsNullOrWhiteSpace(search.Text) && search.From is null && search.To is null)
        {
            ErrorMessage = "Type the invoice number (or scan the receipt), an article number, the customer's phone or name, or choose a date.";
            return;
        }

        if (!await RunAsync(async () => found = await _returns.FindSalesAsync(search)))
        {
            return;
        }

        Matches.Clear();
        foreach (var match in found!)
        {
            Matches.Add(new ReturnMatchRow(match, _timeZone.Format(match.PostedAtUtc, "dd MMM yyyy hh:mm tt")));
        }

        OnPropertyChanged(nameof(HasMatches));
        if (Matches.Count == 0)
        {
            ErrorMessage = "No sale matches. Check the invoice number, phone or date.";
            return;
        }

        if (Matches.Count == 1)
        {
            await OpenSaleAsync(Matches[0]);
        }
        else
        {
            SelectedMatch = Matches[0];
            StatusMessage = $"{Matches.Count} sales found. Choose one.";
        }
    }

    [RelayCommand]
    private async Task OpenSaleAsync(ReturnMatchRow? row)
    {
        row ??= SelectedMatch;
        if (row is null)
        {
            return;
        }

        if (HasUnsavedChanges && Sale?.SaleId != row.Match.SaleId && !Confirm())
        {
            return;
        }

        await LoadSaleAsync(row.Match.SaleId);
    }

    private bool Confirm() =>
        _dialogs.Confirm("Open another sale?", "The pieces chosen for the current return are cleared.", "Open the other sale");

    private async Task LoadSaleAsync(Guid saleId)
    {
        ReturnableSale? sale = null;
        if (!await RunAsync(async () => sale = await _returns.GetSaleAsync(saleId)))
        {
            return;
        }

        StartOver(keepMatches: true);
        Sale = sale;
        foreach (var line in sale!.Lines)
        {
            var row = new ReturnLineRow(line, Reasons.Count > 0 ? Reasons[0] : string.Empty);
            row.PropertyChanged += OnLineChanged;
            Lines.Add(row);
        }

        if (Lines.Count(l => l.CanReturn) == 1 && Lines.Single(l => l.CanReturn).Line.Returnable == 1)
        {
            Lines.Single(l => l.CanReturn).Quantity = 1;
        }

        OnPropertyChanged(nameof(NeedsCreditCustomer));
        if (!sale.HasReturnable)
        {
            StatusMessage = $"Everything on {sale.Number} has already been returned.";
        }
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReturnLineRow.Quantity))
        {
            Recalculate();
        }
    }

    // ------------------------------------------------------------------ replacement articles

    [RelayCommand]
    private async Task FindArticleAsync()
    {
        var text = ArticleText.Trim();
        if (text.Length == 0)
        {
            return;
        }

        TillLookup? found = null;
        if (!await RunAsync(async () => found = await _sales.LookupAsync(text)))
        {
            return;
        }

        ArticleMatches.Clear();
        ReplacementOptions.Clear();
        if (found!.Article is { } article)
        {
            ShowArticle(article);
            return;
        }

        foreach (var match in found.Matches)
        {
            ArticleMatches.Add(new MatchRow(match, null));
        }

        if (ArticleMatches.Count == 0)
        {
            ErrorMessage = $"No article matches \"{text}\".";
        }
    }

    [RelayCommand]
    private async Task ChooseArticleAsync(MatchRow? row)
    {
        if (row is null)
        {
            return;
        }

        TillArticle? article = null;
        if (await RunAsync(async () => article = await _sales.GetArticleAsync(row.Match.ProductId)))
        {
            ArticleMatches.Clear();
            ArticleText = article!.ArticleNumber;
            ShowArticle(article);
        }
    }

    private void ShowArticle(TillArticle article)
    {
        ReplacementOptions.Clear();
        foreach (var variant in article.Variants.Where(v => v.IsActive).OrderBy(v => v.Colour).ThenBy(v => v.SizeOrder))
        {
            ReplacementOptions.Add(new ReplacementOption(article, variant));
        }

        // A scanned barcode picks its own size; otherwise the first size in stock, so Enter adds it at once.
        SelectedOption = ReplacementOptions.FirstOrDefault(o => o.Variant.VariantId == article.ScannedVariantId && o.CanSell)
            ?? ReplacementOptions.FirstOrDefault(o => o.CanSell);
        if (SelectedOption is null)
        {
            ErrorMessage = $"Article {article.ArticleNumber} has nothing in stock here.";
        }
    }

    [RelayCommand]
    private void AddReplacement()
    {
        if (SelectedOption is not { } option)
        {
            ErrorMessage = "Choose the size and colour the customer takes.";
            return;
        }

        if (!int.TryParse(ReplacementQuantity, out var quantity) || quantity < 1 || quantity > 99)
        {
            ErrorMessage = "Type how many pieces (1 to 99).";
            return;
        }

        var already = Replacements.Where(r => r.Variant.VariantId == option.Variant.VariantId).Sum(r => r.Quantity);
        if (already + quantity > option.Variant.Available)
        {
            ErrorMessage = $"Only {option.Variant.Available} of {option.Text} in stock here.";
            return;
        }

        var existing = Replacements.FirstOrDefault(r => r.Variant.VariantId == option.Variant.VariantId);
        if (existing is not null)
        {
            Replacements[Replacements.IndexOf(existing)] = existing with { Quantity = existing.Quantity + quantity };
        }
        else
        {
            Replacements.Add(new ReplacementRow(option.Article, option.Variant, quantity));
        }

        ErrorMessage = null;
        ReplacementQuantity = "1";
    }

    [RelayCommand]
    private void RemoveReplacement(ReplacementRow? row)
    {
        row ??= SelectedReplacement;
        if (row is not null)
        {
            Replacements.Remove(row);
        }
    }

    // ------------------------------------------------------------------ customer for credit

    [RelayCommand]
    private async Task FindCustomerAsync()
    {
        IReadOnlyList<TillCustomer>? found = null;
        if (await RunAsync(async () => found = await _sales.SearchCustomersAsync(CustomerSearch)))
        {
            Fill(Customers, found!);
            CreditCustomer = Customers.Count == 1 ? Customers[0] : null;
            if (Customers.Count == 0)
            {
                ErrorMessage = "No customer found. Register the customer at the till (New Sale) first.";
            }
        }
    }

    // ------------------------------------------------------------------ totals

    partial void OnIsExchangeChanged(bool value) => Recalculate();

    partial void OnAmountReceivedTextChanged(string value) => Recalculate();

    private void Recalculate()
    {
        ReturnedValue = Lines.Sum(l => l.Value);
        var pieces = Lines.Sum(l => l.Quantity);
        ReturnedText = pieces == 0 ? "Choose the pieces brought back." : $"{pieces} {(pieces == 1 ? "piece" : "pieces")} back · worth {TillMath.Rs(ReturnedValue)}";
        var (pointsBack, pointsValue) = IsExchange ? (0, 0m) : Sale?.Points.Back(ReturnedValue) ?? (0, 0m);
        var pointsTaken = Sale?.Points.TakenBack(ReturnedValue) ?? 0;
        MoneyBack = ReturnedValue - pointsValue;
        PointsText = string.Join("\n", new[]
        {
            pointsBack > 0 ? $"{pointsBack:#,##0} points ({TillMath.Rs(pointsValue)}) go back to the customer" + (MoneyBack > 0 ? $", and {TillMath.Rs(MoneyBack)} is paid back." : ". Nothing else is paid back.") : null,
            pointsTaken > 0 ? $"{pointsTaken:#,##0} points earned with these items are taken back." : null,
        }.OfType<string>()) is { Length: > 0 } told ? told : null;
        var (newTotal, reductions) = NewItems();
        _newTotal = newTotal;
        NewItemsText = TillMath.Rs(newTotal) + (reductions.Length > 0 ? $" ({reductions})" : string.Empty);
        Difference = newTotal - ReturnedValue;
        // How the difference is paid is asked only once the new items are chosen.
        CustomerPays = IsExchange && Replacements.Count > 0 && Difference > 0;
        ShopPays = IsExchange && Replacements.Count > 0 && Difference < 0;
        DifferenceText = !IsExchange || Replacements.Count == 0
            ? string.Empty
            : Difference switch
            {
                > 0 => $"Customer pays {TillMath.Rs(Difference)}" + (TillMath.Amount(AmountReceivedText) is { } received && received > Difference
                    ? $" · change {TillMath.Rs(received - Difference)}"
                    : string.Empty),
                < 0 => $"Pay back {TillMath.Rs(-Difference)}",
                _ => "Equal value: nothing to pay.",
            };
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    /// <summary>
    /// The new items with the calculation the service uses: another size or colour of a returned article keeps the price
    /// that was paid; other items get today's offers and the customer's membership discount.
    /// </summary>
    private (decimal Total, string Reductions) NewItems()
    {
        var items = Replacements.Select(r => r.Article.BillItem(r.Variant, r.Quantity, r.Variant.RetailPrice)).ToList();
        if (items.Count == 0 || Sale is not { } sale || Desk is not { } desk)
        {
            return (items.Sum(i => i.Gross), string.Empty);
        }

        var back = Lines.Where(l => l.Quantity > 0).SelectMany(l => l.Line.PiecesOf(l.Quantity).Select(paid => (l.Line.ProductId, l.Line.UnitPrice, paid)));
        var kept = BillCalculator.Kept(sale.Number, back, items.Select(i => i.Item));
        items = [.. items.Select((item, i) => item with { Kept = kept[i] })];
        var benefit = BillCalculator.Benefit(sale.Customer?.Benefit, SalePriceLevel.Retail);
        var offers = BillCalculator.Offers(items, BillOffers.For(desk.Today, SalePriceLevel.Retail, desk.Offers, sale.Customer));
        var bill = BillCalculator.Total(items, offers, new decimal[items.Count], 0m, benefit);
        return (bill.Total, string.Join(", ", offers.SelectMany(o => o.Promotions).GroupBy(p => p.Name).Select(g => $"{g.Key} -{TillMath.Rs(g.Sum(p => p.Amount))}")
            .Append(bill.Membership > 0 ? $"{benefit.DiscountName} member discount -{TillMath.Rs(bill.Membership)}" : string.Empty).Where(s => s.Length > 0)));
    }

    private decimal _newTotal;

    // ------------------------------------------------------------------ completing

    [RelayCommand]
    private Task CompleteAsync() => SubmitAsync(null);

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (string.IsNullOrWhiteSpace(ManagerUsername) || string.IsNullOrEmpty(ManagerPassword))
        {
            ErrorMessage = "Type the manager's username and password.";
            return;
        }

        var approval = new ManagerApprovalRequest(string.Empty, string.Empty, ManagerUsername.Trim(), ManagerPassword,
            string.IsNullOrWhiteSpace(ApprovalReason) ? null : ApprovalReason.Trim());
        ManagerPassword = string.Empty;
        await SubmitAsync(approval);
    }

    [RelayCommand]
    private void CancelApproval()
    {
        IsApprovalOpen = false;
        ManagerPassword = string.Empty;
    }

    private async Task SubmitAsync(ManagerApprovalRequest? approval)
    {
        if (Sale is not { } sale)
        {
            return;
        }

        var lines = Lines.Where(l => l.IsChosen).Select(l => new ReturnLineInput(l.Line.SaleLineId, l.Quantity, l.Condition.Condition, l.Reason?.Trim())).ToList();
        if (lines.Count == 0)
        {
            ErrorMessage = "Choose the pieces brought back (use + next to each item).";
            return;
        }

        var notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
        ReturnResult? result = null;
        ManagerApprovalRequiredException? approvalNeeded = null;
        Func<Task> post;
        if (IsExchange)
        {
            if (Replacements.Count == 0)
            {
                ErrorMessage = "Add the new size, colour or article the customer takes.";
                return;
            }

            var payments = new List<SalePaymentInput>();
            if (Difference > 0)
            {
                if (PaymentMethod is null)
                {
                    ErrorMessage = "Choose how the customer pays the difference.";
                    return;
                }

                var amount = PaymentMethod.Kind == PaymentKind.Cash ? TillMath.Amount(AmountReceivedText) ?? Difference : Difference;
                payments.Add(new SalePaymentInput(PaymentMethod.Id, amount, string.IsNullOrWhiteSpace(PaymentReference) ? null : PaymentReference.Trim()));
            }

            var newSale = new CompleteSaleRequest(Guid.Empty, [.. Replacements.Select(r => new SaleLineInput(r.Variant.VariantId, r.Quantity, r.Variant.RetailPrice))],
                payments, CustomerId: sale.Customer?.Id) { DiscountApproval = approval, ExpectedTotal = _newTotal };
            var request = new ExchangeRequest(_key, sale.SaleId, lines, newSale, Difference < 0 ? RefundMethod?.Id : null,
                Difference < 0 && !string.IsNullOrWhiteSpace(RefundReference) ? RefundReference.Trim() : null, notes) { Approval = approval };
            post = async () => result = await _returns.ExchangeAsync(request);
        }
        else
        {
            if (NeedsRefundMethod && RefundMethod is null)
            {
                ErrorMessage = "Choose how the money goes back.";
                return;
            }

            if (NeedsCreditCustomer && CreditCustomer is null)
            {
                ErrorMessage = "Find and choose the customer whose account receives the credit.";
                return;
            }

            var request = new ReturnRequest(_key, sale.SaleId, lines, NeedsRefundMethod ? RefundMethod?.Id : null,
                !NeedsRefundMethod || string.IsNullOrWhiteSpace(RefundReference) ? null : RefundReference.Trim(),
                NeedsCreditCustomer ? CreditCustomer!.Id : null, notes) { Approval = approval };
            post = async () => result = await _returns.ReturnAsync(request);
        }

        await RunAsync(async () =>
        {
            try
            {
                await post();
            }
            catch (ManagerApprovalRequiredException ex)
            {
                approvalNeeded = ex;
            }
            catch (BillChangedException)
            {
                // Read today's offers again, so the new total is on the screen together with the message.
                Desk = await _returns.GetDeskAsync();
                Recalculate();
                throw;
            }
        });

        if (approvalNeeded is not null)
        {
            ApprovalMessage = approvalNeeded.Message;
            IsApprovalOpen = true;
            return;
        }

        if (result is null)
        {
            return;
        }

        IsApprovalOpen = false;
        Result = result;
        StatusMessage = result.AlreadyRecorded ? $"{result.Number} was already recorded; nothing was posted twice." : ResultHeading + ".";

        // Receipts follow the till's setting: printed at once, or offered with the "Print the receipt" button.
        if (_printing == ReceiptPrinting.Always && !result.AlreadyRecorded)
        {
            await PrintAsync(result.ReturnId, again: false);
        }
    }

    // ------------------------------------------------------------------ receipts

    [RelayCommand]
    private Task PrintResultAsync() => Result is { } result ? PrintAsync(result.ReturnId, again: _printedReturn == result.ReturnId) : Task.CompletedTask;

    [RelayCommand]
    private Task ReprintHistoryAsync() => SelectedHistory is { } row ? PrintAsync(row.Item.Id, again: true) : Task.CompletedTask;

    private async Task PrintAsync(Guid returnId, bool again)
    {
        ReturnReceiptData? receipt = null;
        Application.Receipts.ReceiptSettings? settings = null;
        if (!await RunAsync(async () =>
            {
                receipt = await _returns.GetReceiptAsync(returnId, again);
                settings = await _settings.GetReceiptsAsync();
            }, StatusMessage))
        {
            return;
        }

        if (again)
        {
            // An earlier receipt: shown first, to choose paper, printer and copies or save a PDF.
            if (_dialogs.ShowReceiptPreview(_receipts.Return(receipt!), settings!, Desk?.ReceiptPrinter, _receipts.Printers()) is { } done)
            {
                StatusMessage = done;
            }

            return;
        }

        try
        {
            if (ReceiptOutput.Print(_receipts.Return(receipt!), settings!, Desk?.ReceiptPrinter))
            {
                _printedReturn = returnId;
                StatusMessage = again ? $"Receipt {receipt!.Number} printed again." : StatusMessage;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Printing.PrintSystemException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "Return receipt {Number} did not print", receipt!.Number);
            ErrorMessage = $"The receipt did not print: {ex.Message} The return is saved; print the receipt again when the printer is ready.";
        }
    }

    /// <summary>Back to the list of sales found (the pieces chosen are cleared).</summary>
    [RelayCommand]
    private void BackToResults()
    {
        if (Result is null && HasUnsavedChanges && !Confirm())
        {
            return;
        }

        StartOver(keepMatches: true);
    }

    [RelayCommand]
    private void NewReturn()
    {
        if (Result is null && HasUnsavedChanges && !Confirm())
        {
            return;
        }

        StartOver(keepMatches: false);
        SearchText = string.Empty;
        StatusMessage = null;
        ErrorMessage = null;
    }

    private void StartOver(bool keepMatches)
    {
        foreach (var line in Lines)
        {
            line.PropertyChanged -= OnLineChanged;
        }

        Lines.Clear();
        Replacements.Clear();
        ReplacementOptions.Clear();
        ArticleMatches.Clear();
        Customers.Clear();
        if (!keepMatches)
        {
            Matches.Clear();
            OnPropertyChanged(nameof(HasMatches));
        }

        Sale = null;
        Result = null;
        CreditCustomer = null;
        ArticleText = CustomerSearch = RefundReference = PaymentReference = AmountReceivedText = Notes = string.Empty;
        IsApprovalOpen = false;
        ManagerPassword = string.Empty;
        ApprovalReason = string.Empty;
        _key = Guid.CreateVersion7();
        Recalculate();
    }

    // ------------------------------------------------------------------ history

    partial void OnSelectedTabChanged(int value)
    {
        if (value == 1)
        {
            _ = LoadHistoryAsync();
        }
    }

    [RelayCommand]
    private async Task LoadHistoryAsync()
    {
        ReturnReport? report = null;
        var query = new ReturnQuery(HistoryFrom is { } from ? DateOnly.FromDateTime(from) : null, HistoryTo is { } to ? DateOnly.FromDateTime(to) : null, HistorySearch);
        if (!await RunAsync(async () => report = await _returns.GetReturnsAsync(query)))
        {
            return;
        }

        History.Clear();
        foreach (var item in report!.Returns)
        {
            History.Add(new ReturnHistoryRow(item, _timeZone.Format(item.PostedAtUtc, "dd MMM hh:mm tt")));
        }

        HistoryOwnOnly = report.OnlyOwnToday;
        HistorySummary = $"{report.Count} {(report.Count == 1 ? "return" : "returns")} ({report.Exchanges} {(report.Exchanges == 1 ? "exchange" : "exchanges")}) · "
            + $"{report.Pieces} {(report.Pieces == 1 ? "piece" : "pieces")} · {TillMath.Rs(report.Value)}"
            + (report.ReturnRatePercent is { } rate ? $" · {rate:0.#}% of pieces sold" : string.Empty)
            + (report.OnlyOwnToday ? " · your returns of today" : string.Empty);
        HistoryMoney = $"Money paid back {TillMath.Rs(report.RefundedMoney)} · to customer accounts {TillMath.Rs(report.RefundedToAccounts)} · "
            + $"used for exchanges {TillMath.Rs(report.ExchangedValue)}" + (report.CostReturned is { } cost ? $" · cost of pieces back {TillMath.Rs(cost)}" : string.Empty);
        HistoryTotals.Clear();
        foreach (var (group, totals) in new[] { ("Reason", report.ByReason), ("Condition", report.ByCondition), ("Paid back as", report.ByRefund), ("Article", report.ByArticle) })
        {
            foreach (var total in totals.Take(5))
            {
                HistoryTotals.Add(new ReturnTotalRow(group, total));
            }
        }

        SelectedHistory = History.FirstOrDefault();
    }

    private static string DaysText(int days) => days switch
    {
        0 => "today",
        1 => "yesterday",
        _ => $"{days} days ago",
    };

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}

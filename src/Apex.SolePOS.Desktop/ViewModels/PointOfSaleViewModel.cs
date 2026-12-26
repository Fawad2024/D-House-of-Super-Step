using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>The panels that open over the till (one at a time; Esc closes them).</summary>
public enum TillPanel
{
    None,
    Matches,
    Customer,
    Discount,
    Payment,
    Hold,
    Resume,
    PriceCheck,
    Approval,
    Share,
}

/// <summary>Why the manager-approval panel is open.</summary>
public enum TillApproval
{
    None,
    Discount,
    CancelBill,
    DiscardHeld,
}

/// <summary>A colour of the article on the till.</summary>
public sealed record ColourOption(string? Colour, string Label, int Available, bool CanSell)
{
    public string Detail => CanSell ? $"{Available} left" : "None left";
}

/// <summary>A size (of the chosen colour) of the article on the till.</summary>
public sealed record SizeOption(TillVariant Variant, string Label)
{
    public bool CanSell => Variant.CanSell;
    public string Detail => !Variant.IsActive ? "Not sold" : Variant.Available > 0 ? $"{Variant.Available} left" : "None left";
}

/// <summary>An item on the bill.</summary>
public sealed partial class CartLine : ObservableObject
{
    public CartLine(TillArticle article, TillVariant variant, int quantity, decimal unitPrice)
    {
        Article = article;
        Variant = variant;
        _quantity = quantity;
        _unitPrice = unitPrice;
    }

    public TillArticle Article { get; }
    public TillVariant Variant { get; }
    public string ArticleNumber => Article.ArticleNumber;
    public string Name => Article.Name;
    public string Item => Variant.Label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Gross), nameof(Discount), nameof(LineTotal), nameof(DiscountError), nameof(LineTotalText), nameof(UnitPriceText))]
    private int _quantity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Gross), nameof(Discount), nameof(LineTotal), nameof(DiscountError), nameof(LineTotalText), nameof(UnitPriceText))]
    private decimal _unitPrice;

    /// <summary>The discount on this item, as typed: "500" or "10%".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Discount), nameof(LineTotal), nameof(DiscountError), nameof(LineTotalText), nameof(DiscountShown))]
    private string _discountText = string.Empty;

    public decimal Gross => Money.Round(Quantity * UnitPrice);

    /// <summary>What the shop's offers take off this item (worked out for the whole bill).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Discount), nameof(LineTotal), nameof(DiscountError), nameof(LineTotalText), nameof(DiscountShown))]
    private decimal _offerAmount;

    /// <summary>"Eid Sale -Rs 900"; null without an offer.</summary>
    [ObservableProperty] private string? _offersText;

    /// <summary>The cashier's own discount, after the offers.</summary>
    public decimal Discount => TillMath.Discount(DiscountText, Math.Max(Gross - OfferAmount, 0m), out _) ?? 0m;
    public string? DiscountError => TillMath.Discount(DiscountText, Math.Max(Gross - OfferAmount, 0m), out var error) is null ? error : null;
    public decimal LineTotal => Gross - OfferAmount - Discount;
    public string UnitPriceText => TillMath.Rs(UnitPrice) + (Article.TaxAddedOnTop ? " + tax" : string.Empty);
    public string LineTotalText => TillMath.Rs(LineTotal);
    public string DiscountShown => Discount + OfferAmount > 0 ? "-" + TillMath.Rs(Discount + OfferAmount) : string.Empty;

    internal void ShowOffers(LineOutcome outcome)
    {
        OfferAmount = outcome.Amount;
        OffersText = outcome.Promotions.Count == 0 ? null : string.Join(" · ", outcome.Promotions.Select(p => $"{p.Name} -{TillMath.Rs(p.Amount)}"));
    }
}

/// <summary>An offer of today in the offers panel: used on this bill, taken off it, or waiting for its conditions.</summary>
public sealed record OfferRow(PromotionRule Rule, decimal Amount, int Pieces, bool LeftOut)
{
    public string Name => Rule.Name;
    public string Detail => string.Join(" · ", new[] { PromotionText.Gives(Rule.Terms), PromotionText.Needs(Rule.Terms) }.Where(t => t.Length > 0));
    public string StateText => LeftOut ? "Taken off this bill" : Amount > 0 ? "-" + TillMath.Rs(Amount) : "Not on this bill";
    public bool IsUsed => Amount > 0;
    public bool CanChange => LeftOut || Amount > 0;
    public string ActionText => LeftOut ? "Use it again" : "Take off";
}

/// <summary>One part of a split payment.</summary>
public sealed record PaymentPart(TillPaymentMethod Method, decimal Amount, string? Reference, string? GiftCardNumber)
{
    public string Text => $"{Method.Name}  {TillMath.Rs(Amount)}" + (string.IsNullOrWhiteSpace(Reference) ? string.Empty : $"  ({Reference})")
        + (string.IsNullOrWhiteSpace(GiftCardNumber) ? string.Empty : $"  card {GiftCardNumber}");
}

public sealed record HeldBillRow(HeldBillItem Item, string When)
{
    public string Text => $"{Item.Label}  ·  {Item.Pieces} {(Item.Pieces == 1 ? "piece" : "pieces")}  ·  {TillMath.Rs(Item.Total)}";
    public string Detail => $"Held by {Item.HeldBy} at {When}" + (Item.Customer is { } customer ? $" · {customer}" : string.Empty);
}

public sealed record MatchRow(TillMatch Match, ImageSource? Image)
{
    public string PriceText => Match.PriceTo is { } to ? $"{TillMath.Rs(Match.PriceFrom)} – {TillMath.Rs(to)}" : TillMath.Rs(Match.PriceFrom);
    public string StockText => Match.Available > 0 ? $"{Match.Available} in stock" : "Out of stock";
}

/// <summary>A salesperson at the till; <see cref="None"/> for nobody.</summary>
public sealed record SalespersonOption(Guid? Id, string Name)
{
    public static readonly SalespersonOption None = new(null, "No salesperson");

    public override string ToString() => Name;
}

public sealed record CustomerRow(TillCustomer Customer)
{
    public string Text => $"{Customer.Name}" + (Customer.Phone is { } phone ? $"  ·  {phone}" : string.Empty) + $"  ·  {Customer.Code}";
    public string Detail => string.Join(" · ", new[]
    {
        Customer.Benefit.Level is { } level ? $"{level} member" : Customer.MembershipNumber is not null ? "Member" : null,
        Customer.Benefit.DiscountName is { } discount ? $"{discount} off" : null,
        Customer.Points > 0 ? $"{Customer.Points.ToString("#,##0", CultureInfo.InvariantCulture)} points" : null,
        Customer.CreditLimit > 0
            ? $"owes {TillMath.Rs(Customer.Balance)}, may buy {TillMath.Rs(Customer.AvailableCredit)} more on credit"
            : Customer.Balance > 0 ? $"owes {TillMath.Rs(Customer.Balance)}" : "no credit",
    }.OfType<string>()) is var text ? char.ToUpperInvariant(text[0]) + text[1..] : string.Empty;
}

/// <summary>The sale just completed (shown until the next item is added).</summary>
public sealed record CompletedSaleInfo(Guid SaleId, string Number, decimal Total, decimal Change, decimal OnCredit)
{
    public string Heading => $"Sale {Number} completed";
    public string ChangeText => Change > 0 ? $"Give change: {TillMath.Rs(Change)}" : "No change to give";
    public string Detail => $"Total {TillMath.Rs(Total)}" + (OnCredit > 0 ? $" · {TillMath.Rs(OnCredit)} on the customer's account" : string.Empty);
}

/// <summary>
/// The till: find an article (article number, barcode or name), choose its size and colour, add it to the bill, take
/// the payment and complete the sale. Everything is checked again by <see cref="ISaleService"/> when the sale is
/// completed, and the sale is saved before the receipt is printed: a printer problem never loses or repeats a sale.
/// </summary>
public sealed partial class PointOfSaleViewModel : PageViewModel
{
    private readonly ISaleService _sales;
    private readonly IBusinessProfileService _business;
    private readonly CustomerDisplay _display;
    private string? _shopName;
    private readonly ReceiptOutput _receipts;
    private readonly ISystemSettingsService _settings;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly ShellNavigator _navigator;
    private readonly TimeProvider _time;
    private readonly HashSet<Guid> _leftOut = [];
    private IReadOnlyList<PromotionRule> _offers = [];
    private bool _calculating;
    private readonly HashSet<Guid> _printed = [];
    private Guid _billKey = Guid.CreateVersion7();
    private readonly TillDraftStore _drafts;
    private readonly CurrentSession _session;
    private Guid? _discardHeldId;

    public PointOfSaleViewModel(ISaleService sales, IBusinessProfileService business, ReceiptOutput receipts, ISystemSettingsService settings, ShareReceiptViewModel share,
        DialogService dialogs, DisplayTimeZone timeZone, TimeProvider timeProvider, ShellNavigator navigator, CurrentSession session, CustomerDisplay display,
        TillDraftStore drafts)
    {
        _drafts = drafts;
        _session = session;
        ArgumentNullException.ThrowIfNull(display);
        _display = display;
        ArgumentNullException.ThrowIfNull(share);
        Share = share;
        share.Closed += (_, _) =>
        {
            if (Panel == TillPanel.Share)
            {
                ClosePanel();
            }
        };
        _sales = sales;
        _business = business;
        _receipts = receipts;
        _settings = settings;
        _dialogs = dialogs;
        _timeZone = timeZone;
        _navigator = navigator;
        _time = timeProvider;
        CanSeeHistory = session.HasPermission(Permissions.SalesCreate);
        CanOpenReturns = session.HasPermission(Permissions.SalesReturn) || session.HasPermission(Permissions.SalesExchange);
        Cart.CollectionChanged += (_, _) =>
        {
            Recalculate();
            OnPropertyChanged(nameof(HasItems));
        };
        PriceCheckMatches.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasPriceCheckMatches));
    }

    public bool HasItems => Cart.Count > 0;
    public bool HasPriceCheckMatches => PriceCheckMatches.Count > 0;

    public override string Title => "New Sale";
    public override string Subtitle => CounterText;
    public override bool HasUnsavedChanges => Cart.Count > 0;

    /// <summary>Raised to put the keyboard focus on a field: "article", "quantity", "received" or "panel".</summary>
    public event EventHandler<string>? FocusRequested;

    public bool CanSeeHistory { get; }

    public bool CanOpenReturns { get; }

    /// <summary>The receipt of the sale just completed as a PDF, through WhatsApp or by e-mail.</summary>
    public ShareReceiptViewModel Share { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CounterText), nameof(Subtitle), nameof(CanDiscount), nameof(CanHold), nameof(CanResume), nameof(CanSetCreditLimit),
        nameof(DiscountRuleText), nameof(NeedsShift), nameof(NoShiftText))]
    private TillInfo? _till;

    public string CounterText => Till is null
        ? "Sell to a customer."
        : (Till.CounterName is { } counter ? $"{counter} · " : string.Empty)
            + (Till.ShiftNumber is { } shift ? $"shift {shift} ({Till.ShiftCashier}) · " : string.Empty)
            + $"selling from {Till.WarehouseName}";

    /// <summary>True when the shop works in shifts and none is open here (or this computer is no counter).</summary>
    public bool NeedsShift => Till is { ShiftRequired: true, ShiftNumber: null } or { OutsideShifts: true };

    public string NoShiftText => Till?.OutsideShifts == true
        ? "This computer is not set up as a counter, so cash taken here is in no shift. The owner can set it up on the Cash and Shifts page."
        : Till?.CanOpenShift == true
        ? "No shift is open on this counter. Open a shift by counting the cash in the drawer before selling."
        : "No shift is open on this counter. Ask a cashier or manager to open one before selling.";

    public bool CanDiscount => Till?.CanDiscount == true;
    public bool CanHold => Till?.CanHold == true;
    public bool CanResume => Till?.CanResume == true;
    public bool CanSetCreditLimit => Till?.CanSetCreditLimit == true;

    public string DiscountRuleText => Till switch
    {
        null => string.Empty,
        { CanApproveDiscounts: true } => "You may give any discount.",
        { CanDiscount: true } => $"Up to {Till.Settings.MaxDiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)}% of the bill you may give alone; a manager approves more when you complete the sale.",
        _ => "A manager approves the discount (username and password) when you complete the sale.",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPanelOpen))]
    private TillPanel _panel;

    public bool IsPanelOpen => Panel != TillPanel.None;

    // ------------------------------------------------------------------ article

    [ObservableProperty]
    private string _articleText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArticle), nameof(ArticleTitle), nameof(ArticleNumber))]
    private TillArticle? _article;

    [ObservableProperty]
    private ImageSource? _articleImage;

    public bool HasArticle => Article is not null;
    public string ArticleNumber => Article is null ? string.Empty : "Article " + Article.ArticleNumber;
    public string ArticleTitle => Article is null ? string.Empty : Article.Brand is { } brand ? $"{Article.Name} · {brand}" : Article.Name;

    public ObservableCollection<ColourOption> Colours { get; } = [];
    public ObservableCollection<SizeOption> Sizes { get; } = [];

    [ObservableProperty]
    private ColourOption? _selectedColour;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PriceText), nameof(StockText))]
    private SizeOption? _selectedSize;

    [ObservableProperty]
    private string _quantityText = "1";

    public string PriceText => (SelectedSize is { } size
        ? TillMath.Rs(size.Variant.Price(PriceLevel))
        : Article is null || Article.Variants.Count == 0 ? string.Empty : PriceRange(Article))
        + (Article?.TaxAddedOnTop == true ? $" + {Apex.SolePOS.Application.Tax.TaxService.Percent(Article.Tax.Rate)} tax" : string.Empty);

    public string StockText => SelectedSize is { } size ? $"{size.Label}: {size.Detail.ToLowerInvariant()}" : "Choose the colour and size.";

    public ObservableCollection<MatchRow> Matches { get; } = [];

    [ObservableProperty]
    private MatchRow? _selectedMatch;

    // ------------------------------------------------------------------ bill

    public ObservableCollection<CartLine> Cart { get; } = [];

    [ObservableProperty]
    private CartLine? _selectedLine;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PriceText))]
    private bool _isWholesale;

    private SalePriceLevel PriceLevel => IsWholesale ? SalePriceLevel.Wholesale : SalePriceLevel.Retail;

    /// <summary>The discount on the whole bill, as typed: "500" or "5%".</summary>
    [ObservableProperty]
    private string _billDiscountText = string.Empty;

    [ObservableProperty] private string _subtotalText = TillMath.Rs(0);
    [ObservableProperty] private string _discountTotalText = string.Empty;
    [ObservableProperty] private string _offerTotalText = string.Empty;

    /// <summary>"Offers (Eid Sale, Buy 1 get 1)".</summary>
    [ObservableProperty] private string _offerNamesText = string.Empty;
    [ObservableProperty] private string _memberDiscountText = string.Empty;
    [ObservableProperty] private string _taxText = string.Empty;

    /// <summary>"Sales tax (included)" when every taxed price includes it, else "Sales tax (added)" or just "Sales tax" for a mix.</summary>
    [ObservableProperty] private string _taxLabel = "Sales tax (included)";
    [ObservableProperty] private string _totalText = TillMath.Rs(0);
    [ObservableProperty] private string _piecesText = "No items yet";
    [ObservableProperty] private string? _billDiscountError;
    [ObservableProperty] private decimal _total;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomerText), nameof(CustomerDetail), nameof(HasCustomer))]
    private TillCustomer? _customer;

    /// <summary>Who the sale counts for (sales, target and commission); the first entry is nobody.</summary>
    public ObservableCollection<SalespersonOption> Salespeople { get; } = [SalespersonOption.None];

    [ObservableProperty] private SalespersonOption? _salesperson = SalespersonOption.None;

    public bool AsksSalesperson => Salespeople.Count > 1;

    public bool HasCustomer => Customer is not null;
    public string CustomerText => Customer?.Name ?? "Walk-in customer";
    public string? CustomerDetail => Customer is null ? null : new CustomerRow(Customer).Detail;

    [ObservableProperty]
    private CompletedSaleInfo? _lastSale;

    // ------------------------------------------------------------------ offers and coupons

    /// <summary>The offers of today: those on this bill first.</summary>
    public ObservableCollection<OfferRow> OfferRows { get; } = [];

    public bool HasOffers => OfferRows.Count > 0;

    [ObservableProperty] private string _couponText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCoupon), nameof(AsksCoupon), nameof(CouponShown))]
    private TillCoupon? _coupon;

    public bool HasCoupon => Coupon is not null;
    public bool AsksCoupon => Coupon is null && Till?.HasCoupons == true;
    public string CouponShown => Coupon is { } coupon ? $"Coupon {coupon.Code}" : string.Empty;

    /// <summary>Why the coupon gives nothing yet.</summary>
    [ObservableProperty] private string? _couponNote;

    partial void OnCouponChanged(TillCoupon? value) => Recalculate();

    /// <summary>Takes an offer off this bill, or puts it back. Leaving one out is written in the audit log with the sale.</summary>
    [RelayCommand]
    private void SwitchOffer(OfferRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (!_leftOut.Remove(row.Rule.Id))
        {
            _leftOut.Add(row.Rule.Id);
        }

        Recalculate();
    }

    [RelayCommand]
    private async Task UseCouponAsync()
    {
        TillCoupon? coupon = null;
        if (await RunAsync(async () => coupon = await _sales.CheckCouponAsync(CouponText)))
        {
            CouponText = string.Empty;
            _leftOut.Remove(coupon!.Offer.Id);
            Coupon = coupon;
        }
    }

    [RelayCommand]
    private void RemoveCoupon() => Coupon = null;

    /// <summary>Reads the offers (and the customer) again, keeping the bill: they changed, or a limit was reached.</summary>
    private async Task ReadOffersAgainAsync()
    {
        var (error, status) = (ErrorMessage, StatusMessage);
        await RunAsync(async () =>
        {
            _offers = await _sales.GetOffersAsync();
            if (Customer is { } customer && await _sales.GetCustomerAsync(customer.Id) is { } fresh)
            {
                Customer = fresh;
            }
        }, status);
        ErrorMessage = error ?? ErrorMessage;
        Recalculate();
    }

    private DateOnly Today => DateOnly.FromDateTime(_timeZone.ToLocal(_time.GetUtcNow().UtcDateTime));

    private void ShowOffers(IReadOnlyList<LineOutcome> outcomes)
    {
        var used = outcomes.SelectMany(o => o.Promotions).Where(p => p.PromotionId is not null).GroupBy(p => p.PromotionId!.Value)
            .ToDictionary(g => g.Key, g => (Pieces: g.Sum(p => p.Pieces), Amount: g.Sum(p => p.Amount)));
        IEnumerable<PromotionRule> rules = Coupon is { } coupon ? [.. _offers, coupon.Offer] : _offers;
        var rows = rules.Select(r => new OfferRow(r, used.GetValueOrDefault(r.Id).Amount, used.GetValueOrDefault(r.Id).Pieces, _leftOut.Contains(r.Id)))
            .OrderBy(r => r.IsUsed ? 0 : r.LeftOut ? 1 : 2).ToList();
        if (!rows.SequenceEqual(OfferRows))
        {
            OfferRows.Clear();
            foreach (var row in rows)
            {
                OfferRows.Add(row);
            }

            OnPropertyChanged(nameof(HasOffers));
        }

        OfferNamesText = used.Count == 0 ? string.Empty : $"Offers ({string.Join(", ", rows.Where(r => r.IsUsed).Select(r => r.Name))})";
        CouponNote = Coupon is { } c && Cart.Count > 0 && !used.ContainsKey(c.Offer.Id)
            ? $"The coupon {c.Code} takes nothing off this bill: {PromotionText.Needs(c.Offer.Terms) switch { { Length: > 0 } needs => needs, _ => "its items are not on the bill, or already have an offer" }}."
            : null;
    }

    // ------------------------------------------------------------------ payment

    /// <summary>Ways to pay the whole bill. Points usually pay a part, so they have their own button.</summary>
    public ObservableCollection<TillPaymentMethod> PaymentMethods { get; } = [];

    /// <summary>Ways to pay a part of the bill, points included when the shop uses them.</summary>
    public ObservableCollection<TillPaymentMethod> PartMethods { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCash), nameof(NeedsReference), nameof(NeedsGiftCard), nameof(ReferenceLabel))]
    private TillPaymentMethod? _selectedMethod;

    [ObservableProperty] private string _amountReceivedText = string.Empty;
    [ObservableProperty] private string _paymentReference = string.Empty;
    [ObservableProperty] private string _giftCardNumber = string.Empty;
    [ObservableProperty] private string _changeText = string.Empty;
    [ObservableProperty] private string? _paymentWarning;

    public bool IsCash => SelectedMethod?.Kind == PaymentKind.Cash;
    public bool NeedsGiftCard => SelectedMethod?.Kind == PaymentKind.GiftCard;
    public bool NeedsReference => SelectedMethod is { Kind: not (PaymentKind.Cash or PaymentKind.GiftCard or PaymentKind.CustomerAccount) };

    public string ReferenceLabel => SelectedMethod switch
    {
        { Kind: PaymentKind.Card } => "Slip or approval number (optional, never the card number)",
        { RequiresReference: true } => "Transaction number",
        _ => "Reference (optional)",
    };

    /// <summary>The parts of a split payment (empty for a single payment).</summary>
    public ObservableCollection<PaymentPart> PaymentParts { get; } = [];

    public bool IsSplit => PaymentParts.Count > 0;

    [ObservableProperty] private TillPaymentMethod? _partMethod;
    [ObservableProperty] private string _partAmountText = string.Empty;
    [ObservableProperty] private string _partReference = string.Empty;
    [ObservableProperty] private string _partGiftCard = string.Empty;
    [ObservableProperty] private string _splitRemainingText = string.Empty;

    /// <summary>"Use 90 points (Rs 180)"; null when the customer has none to use on this bill.</summary>
    [ObservableProperty] private string? _usePointsText;

    // ------------------------------------------------------------------ customers, held bills, price check, approval

    [ObservableProperty] private string _customerSearch = string.Empty;
    public ObservableCollection<CustomerRow> Customers { get; } = [];
    [ObservableProperty] private CustomerRow? _selectedCustomerRow;
    [ObservableProperty] private string _newCustomerName = string.Empty;
    [ObservableProperty] private string _newCustomerPhone = string.Empty;
    [ObservableProperty] private string _newCustomerLimit = string.Empty;
    [ObservableProperty] private string _newCustomerWhatsApp = string.Empty;
    [ObservableProperty] private string _newCustomerSize = string.Empty;
    [ObservableProperty] private bool _newCustomerJoins;
    [ObservableProperty] private bool _newCustomerAgrees;

    [ObservableProperty] private string _holdLabel = string.Empty;
    public ObservableCollection<HeldBillRow> HeldBills { get; } = [];
    [ObservableProperty] private HeldBillRow? _selectedHeld;

    [ObservableProperty] private string _priceCheckText = string.Empty;
    [ObservableProperty] private TillArticle? _priceCheckArticle;
    public ObservableCollection<MatchRow> PriceCheckMatches { get; } = [];
    public ObservableCollection<TillVariant> PriceCheckVariants { get; } = [];

    [ObservableProperty] private TillApproval _pendingApproval;
    [ObservableProperty] private string _approvalMessage = string.Empty;
    [ObservableProperty] private string _managerUsername = string.Empty;
    [ObservableProperty] private string _managerPassword = string.Empty;
    [ObservableProperty] private string _approvalReason = string.Empty;

    // ------------------------------------------------------------------ loading

    /// <summary>Opens the till with the list of held bills.</summary>
    public const string HeldAction = "held";

    public override async Task LoadAsync()
    {
        var held = _navigator.TakeAction(ModuleKeys.PointOfSale) == HeldAction;
        await LoadTillAsync();
        if (Cart.Count == 0 && _drafts.Load() is { } draft)
        {
            OfferKeptBill(draft);
        }

        if (held && !IsPanelOpen)
        {
            await OpenResumeAsync();
        }
    }

    private async Task LoadTillAsync()
    {
        TillInfo? info = null;
        if (await RunAsync(async () => info = await _sales.GetTillAsync(), StatusMessage))
        {
            Till = info;
            _offers = info!.Offers;
            await ConfigureDisplayAsync(info.Hardware);
            OnPropertyChanged(nameof(AsksCoupon));
            ShowSalespeople(info);
            var selected = SelectedMethod?.Id;
            PaymentMethods.Clear();
            PartMethods.Clear();
            foreach (var method in info!.PaymentMethods)
            {
                PartMethods.Add(method);
                if (method.Kind != PaymentKind.LoyaltyPoints)
                {
                    PaymentMethods.Add(method);
                }
            }

            SelectedMethod = PaymentMethods.FirstOrDefault(m => m.Id == selected) ?? PaymentMethods.FirstOrDefault(m => m.Kind == PaymentKind.Cash) ?? PaymentMethods.FirstOrDefault();
            PartMethod = PartMethods.FirstOrDefault(m => m.Id == PartMethod?.Id) ?? SelectedMethod;
            Recalculate();
        }

        RequestFocus("article");
    }

    public override void OnNavigatedFrom() => ManagerPassword = string.Empty;

    private void ShowSalespeople(TillInfo info)
    {
        List<SalespersonOption> options = [SalespersonOption.None, .. info.Salespeople.Select(p => new SalespersonOption(p.Id, p.Name))];
        if (options.SequenceEqual(Salespeople))
        {
            return;
        }

        var chosen = Cart.Count > 0 ? Salesperson?.Id : info.OwnEmployeeId;
        Salespeople.Clear();
        foreach (var option in options)
        {
            Salespeople.Add(option);
        }

        ChooseSalesperson(chosen);
        OnPropertyChanged(nameof(AsksSalesperson));
    }

    private void ChooseSalesperson(Guid? employeeId) => Salesperson = Salespeople.FirstOrDefault(p => p.Id == employeeId) ?? Salespeople[0];

    // ------------------------------------------------------------------ finding articles (F2)

    [RelayCommand]
    private void FocusArticle()
    {
        ClosePanel();
        RequestFocus("article");
    }

    /// <summary>True when a USB barcode scanner is switched on in Settings › Devices.</summary>
    public bool ScannerOn => Till?.Hardware.BarcodeScanner == true;

    /// <summary>
    /// A code from the barcode scanner that arrived while the keyboard focus was not in a text box (on the bill, a
    /// button or a list): it is looked up as if typed in the article box. Ignored while a panel is open.
    /// </summary>
    public void Scanned(string code)
    {
        if (IsPanelOpen || string.IsNullOrWhiteSpace(code) || SearchCommand.IsRunning)
        {
            return;
        }

        ArticleText = code.Trim();
        SearchCommand.Execute(null);
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        var text = ArticleText.Trim();
        if (text.Length == 0)
        {
            RequestFocus("article");
            return;
        }

        TillLookup? found = null;
        if (!await RunAsync(async () => found = await _sales.LookupAsync(text)))
        {
            return;
        }

        if (found!.Article is { } article)
        {
            ShowArticle(article);
            return;
        }

        if (found.Matches.Count == 0)
        {
            ErrorMessage = $"No article matches \"{text}\". Check the number, or type part of the name.";
            RequestFocus("article");
            return;
        }

        Matches.Clear();
        foreach (var match in found.Matches)
        {
            Matches.Add(new MatchRow(match, ProductPhotos.ToImage(match.Thumbnail, 96)));
        }

        SelectedMatch = Matches[0];
        Panel = TillPanel.Matches;
        RequestFocus("panel");
    }

    [RelayCommand]
    private async Task ChooseMatchAsync(MatchRow? row)
    {
        row ??= SelectedMatch;
        if (row is null)
        {
            return;
        }

        TillArticle? article = null;
        if (await RunAsync(async () => article = await _sales.GetArticleAsync(row.Match.ProductId)))
        {
            Panel = TillPanel.None;
            ArticleText = article!.ArticleNumber;
            ShowArticle(article);
        }
    }

    private void ShowArticle(TillArticle article)
    {
        Article = article;
        ArticleImage = ProductPhotos.ToImage(article.Thumbnail, 240);
        LastSale = null;
        Colours.Clear();
        Sizes.Clear();
        SelectedSize = null;
        foreach (var group in article.Variants.Where(v => v.IsActive).GroupBy(v => v.Colour ?? string.Empty))
        {
            var available = group.Sum(v => v.Available);
            Colours.Add(new ColourOption(group.First().Colour, group.Key.Length == 0 ? "One colour" : group.Key, available, group.Any(v => v.CanSell)));
        }

        var scanned = article.ScannedVariantId is { } id ? article.Variants.FirstOrDefault(v => v.VariantId == id) : null;
        var sellable = Colours.Where(c => c.CanSell).ToList();
        SelectedColour = scanned is not null ? Colours.FirstOrDefault(c => c.Colour == scanned.Colour)
            : Colours.Count == 1 ? Colours[0]
            : sellable.Count == 1 ? sellable[0] : null;
        if (scanned is not null)
        {
            SelectedSize = Sizes.FirstOrDefault(s => s.Variant.VariantId == scanned.VariantId);
        }

        QuantityText = "1";
        OnPropertyChanged(nameof(PriceText));
        OnPropertyChanged(nameof(StockText));
        if (Colours.Count == 0)
        {
            ErrorMessage = $"Article {article.ArticleNumber} has no sizes or colours that are sold.";
        }
        else if (!Colours.Any(c => c.CanSell))
        {
            ErrorMessage = $"Article {article.ArticleNumber} is out of stock here.";
        }

        RequestFocus(SelectedSize is not null ? "quantity" : "sizes");
    }

    partial void OnSelectedColourChanged(ColourOption? value)
    {
        Sizes.Clear();
        SelectedSize = null;
        if (value is null || Article is null)
        {
            return;
        }

        foreach (var variant in Article.Variants.Where(v => v.IsActive && v.Colour == value.Colour).OrderBy(v => v.SizeOrder).ThenBy(v => v.Width))
        {
            var label = string.Join(" ", new[] { variant.Size, variant.Width }.Where(p => !string.IsNullOrEmpty(p)));
            Sizes.Add(new SizeOption(variant, label.Length == 0 ? "One size" : label));
        }

        var sellable = Sizes.Where(s => s.CanSell).ToList();
        if (Sizes.Count == 1 || sellable.Count == 1)
        {
            SelectedSize = sellable.FirstOrDefault() ?? Sizes[0];
        }
    }

    [RelayCommand]
    private void AddToBill()
    {
        ErrorMessage = null;
        if (Article is null)
        {
            ErrorMessage = "Type the article number first (F2).";
            RequestFocus("article");
            return;
        }

        if (SelectedColour is null || SelectedSize is null)
        {
            ErrorMessage = SelectedColour is null ? "Choose the colour." : "Choose the size.";
            return;
        }

        if (!SelectedSize.CanSell)
        {
            ErrorMessage = $"{SelectedSize.Variant.Label} is not in stock here. Choose another size or colour.";
            return;
        }

        if (!int.TryParse(QuantityText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) || quantity < 1 || quantity > SaleService.MaxPiecesPerLine)
        {
            ErrorMessage = "Type how many pieces (1 or more).";
            RequestFocus("quantity");
            return;
        }

        var variant = SelectedSize.Variant;
        var existing = Cart.FirstOrDefault(l => l.Variant.VariantId == variant.VariantId);
        var onBill = existing?.Quantity ?? 0;
        if (onBill + quantity > variant.Available)
        {
            ErrorMessage = $"Only {variant.Available} of {Article.ArticleNumber} {variant.Label} {(variant.Available == 1 ? "is" : "are")} in stock"
                + (onBill > 0 ? $", and {onBill} {(onBill == 1 ? "is" : "are")} already on the bill." : ".");
            return;
        }

        if (existing is not null)
        {
            existing.Quantity += quantity;
            SelectedLine = existing;
        }
        else
        {
            var line = new CartLine(Article, variant, quantity, variant.Price(PriceLevel));
            line.PropertyChanged += OnLineChanged;
            Cart.Add(line);
            SelectedLine = line;
        }

        LastSale = null;
        StatusMessage = null;
        QuantityText = "1";
        ArticleText = string.Empty;
        RequestFocus("article");
    }

    // ------------------------------------------------------------------ bill

    [RelayCommand]
    private void Increase(CartLine? line)
    {
        if (line is null)
        {
            return;
        }

        if (line.Quantity >= line.Variant.Available)
        {
            ErrorMessage = $"Only {line.Variant.Available} of {line.ArticleNumber} {line.Item} {(line.Variant.Available == 1 ? "is" : "are")} in stock.";
            return;
        }

        line.Quantity++;
    }

    [RelayCommand]
    private void Decrease(CartLine? line)
    {
        if (line is { Quantity: > 1 })
        {
            line.Quantity--;
        }
    }

    [RelayCommand]
    private void Remove(CartLine? line)
    {
        if (line is null)
        {
            return;
        }

        line.PropertyChanged -= OnLineChanged;
        Cart.Remove(line);
        SelectedLine = Cart.LastOrDefault();
        RequestFocus("article");
    }

    partial void OnIsWholesaleChanged(bool value)
    {
        foreach (var line in Cart)
        {
            line.UnitPrice = line.Variant.Price(PriceLevel);
        }

        Recalculate();
    }

    partial void OnBillDiscountTextChanged(string value) => Recalculate();

    partial void OnAmountReceivedTextChanged(string value) => Recalculate();

    partial void OnSelectedMethodChanged(TillPaymentMethod? value) => Recalculate();

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e) => Recalculate();

    partial void OnSelectedLineChanged(CartLine? value) => ShowOnDisplay(Total);

    private decimal ItemsTotal => Cart.Sum(l => l.LineTotal);

    private decimal BillDiscount => TillMath.Discount(BillDiscountText, ItemsTotal, out _) ?? 0m;

    private void Recalculate()
    {
        if (_calculating)
        {
            return;
        }

        _calculating = true;
        try
        {
            ShowTotals(WorkOut());
        }
        finally
        {
            _calculating = false;
        }
    }

    /// <summary>The bill with its offers, with the same calculation the service posts the sale with.</summary>
    private BillTotals WorkOut()
    {
        var items = Cart.Select(l => l.Article.BillItem(l.Variant, l.Quantity, l.UnitPrice)).ToList();
        var outcomes = BillCalculator.Offers(items, BillOffers.For(Today, PriceLevel, _offers, Customer, Coupon, _leftOut));
        for (var i = 0; i < items.Count; i++)
        {
            Cart[i].ShowOffers(outcomes[i]);
        }

        ShowOffers(outcomes);
        var billDiscount = TillMath.Discount(BillDiscountText, ItemsTotal, out var error);
        BillDiscountError = error;
        return BillCalculator.Total(items, outcomes, [.. Cart.Select(l => l.Discount)], billDiscount ?? 0m, BillCalculator.Benefit(Customer?.Benefit, PriceLevel),
            Till?.TaxPolicy);
    }

    private void ShowTotals(BillTotals bill)
    {
        var (subtotal, offers, discounts, member, tax, total) = bill;
        Total = total;
        ShowOnDisplay(total);
        OfferTotalText = offers > 0 ? "-" + TillMath.Rs(offers) : string.Empty;
        SubtotalText = TillMath.Rs(subtotal);
        DiscountTotalText = discounts > 0 ? "-" + TillMath.Rs(discounts) : string.Empty;
        MemberDiscountText = member > 0 ? "-" + TillMath.Rs(member) : string.Empty;
        TaxText = tax > 0 ? TillMath.Rs(tax) : string.Empty;
        var taxed = Cart.Where(l => l.Article.Tax.Rate > 0).ToList();
        TaxLabel = UiLanguage.Current.T(taxed.All(l => l.Article.Tax.PriceIncludesTax) ? "Sales tax (included)"
            : taxed.All(l => !l.Article.Tax.PriceIncludesTax) ? "Sales tax (added)"
            : "Sales tax");
        TotalText = TillMath.Rs(Total);
        var pieces = Cart.Sum(l => l.Quantity);
        PiecesText = pieces == 0 ? "No items yet" : $"{pieces} {(pieces == 1 ? "piece" : "pieces")}";

        var paid = IsSplit ? PaymentParts.Sum(p => p.Amount) : IsCash ? TillMath.Amount(AmountReceivedText) ?? Total : Total;
        var change = paid - Total;
        ChangeText = Cart.Count == 0 ? string.Empty : change > 0 ? TillMath.Rs(change) : TillMath.Rs(0);
        PaymentWarning = Cart.Count > 0 && IsCash && !IsSplit && AmountReceivedText.Trim().Length > 0 && TillMath.Amount(AmountReceivedText) is null
            ? "Type the cash received as a number."
            : Cart.Count > 0 && paid < Total && (IsSplit || IsCash) ? $"{TillMath.Rs(Total - paid)} still to pay." : null;
        SplitRemainingText = IsSplit ? (paid >= Total ? $"Fully paid{(change > 0 ? $" · change {TillMath.Rs(change)}" : string.Empty)}" : $"{TillMath.Rs(Total - paid)} still to pay") : string.Empty;
        UsePointsText = UsablePoints() is var points and > 0
            ? $"Use {points.ToString("#,##0", CultureInfo.InvariantCulture)} points ({TillMath.Rs(points * Till!.Loyalty.PointValue)})"
            : null;
    }

    partial void OnCustomerChanged(TillCustomer? value)
    {
        // Points belong to the customer they were taken from.
        foreach (var part in PaymentParts.Where(p => p.Method.Kind == PaymentKind.LoyaltyPoints).ToList())
        {
            PaymentParts.Remove(part);
        }

        OnPropertyChanged(nameof(IsSplit));
        Recalculate();
    }

    /// <summary>The most points that can pay for what is left of the bill (0 when none can).</summary>
    private int UsablePoints()
    {
        if (Customer is not { Points: > 0 } customer || Till?.Loyalty is not { PointsEnabled: true } rules || rules.PointValue <= 0
            || PaymentParts.Any(p => p.Method.Kind == PaymentKind.LoyaltyPoints) || PartMethods.All(m => m.Kind != PaymentKind.LoyaltyPoints))
        {
            return 0;
        }

        var points = (int)Math.Min(customer.Points, Math.Floor(Remaining() / rules.PointValue));
        return points >= rules.MinimumRedeem ? points : 0;
    }

    /// <summary>Pays as much as possible with the customer's points; the rest is paid as another part.</summary>
    [RelayCommand]
    private void UsePoints()
    {
        var points = UsablePoints();
        if (points == 0)
        {
            return;
        }

        PaymentParts.Add(new PaymentPart(PartMethods.First(m => m.Kind == PaymentKind.LoyaltyPoints), points * Till!.Loyalty.PointValue, null, null));
        OnPropertyChanged(nameof(IsSplit));
        Recalculate();
        if (Remaining() > 0)
        {
            PartMethod = PaymentMethods.FirstOrDefault(m => m.Kind == PaymentKind.Cash) ?? PaymentMethods.FirstOrDefault();
            OpenSplit();
        }
    }

    // ------------------------------------------------------------------ customer (F3)

    [RelayCommand]
    private async Task OpenCustomerAsync()
    {
        Panel = TillPanel.Customer;
        NewCustomerName = string.Empty;
        NewCustomerPhone = string.Empty;
        NewCustomerLimit = string.Empty;
        NewCustomerWhatsApp = string.Empty;
        NewCustomerSize = string.Empty;
        NewCustomerJoins = Till?.Loyalty.PointsEnabled == true;
        NewCustomerAgrees = false;
        await SearchCustomersAsync();
        RequestFocus("panel");
    }

    [RelayCommand]
    private async Task SearchCustomersAsync()
    {
        IReadOnlyList<TillCustomer> found = [];
        if (await RunAsync(async () => found = await _sales.SearchCustomersAsync(CustomerSearch)))
        {
            Customers.Clear();
            foreach (var customer in found)
            {
                Customers.Add(new CustomerRow(customer));
            }

            SelectedCustomerRow = Customers.FirstOrDefault();
        }
    }

    [RelayCommand]
    private void ChooseCustomer(CustomerRow? row)
    {
        row ??= SelectedCustomerRow;
        if (row is null)
        {
            return;
        }

        Customer = row.Customer;
        ClosePanel();
    }

    [RelayCommand]
    private void WalkIn()
    {
        Customer = null;
        ClosePanel();
    }

    [RelayCommand]
    private async Task AddCustomerAsync()
    {
        var limit = NewCustomerLimit.Trim().Length == 0 ? 0m : TillMath.Amount(NewCustomerLimit);
        if (limit is null)
        {
            ErrorMessage = "Type the credit limit as an amount, or leave it empty.";
            return;
        }

        TillCustomer? added = null;
        if (await RunAsync(async () => added = await _sales.AddCustomerAsync(new NewCustomerRequest(NewCustomerName, NewCustomerPhone, limit.Value,
                NewCustomerWhatsApp, NewCustomerSize, NewCustomerJoins, NewCustomerAgrees))))
        {
            Customer = added;
            StatusMessage = $"{added!.Name} is registered ({added.Code}{(added.MembershipNumber is { } member ? $", member {member}" : string.Empty)}).";
            ClosePanel();
        }
    }

    // ------------------------------------------------------------------ discount (F4)

    [RelayCommand]
    private void OpenDiscount()
    {
        if (Cart.Count == 0)
        {
            ErrorMessage = "Add an item to the bill first.";
            return;
        }

        SelectedLine ??= Cart.Last();
        Panel = TillPanel.Discount;
        RequestFocus("panel");
    }

    [RelayCommand]
    private void ClearDiscounts()
    {
        foreach (var line in Cart)
        {
            line.DiscountText = string.Empty;
        }

        BillDiscountText = string.Empty;
    }

    // ------------------------------------------------------------------ payment (F8) and completing the sale (F10)

    [RelayCommand]
    private void FocusPayment()
    {
        ClosePanel();
        RequestFocus("received");
    }

    [RelayCommand]
    private void ChooseMethod(TillPaymentMethod? method)
    {
        if (method is null)
        {
            return;
        }

        SelectedMethod = method;
        RequestFocus(method.Kind == PaymentKind.Cash ? "received" : "reference");
    }

    [RelayCommand]
    private void OpenSplit()
    {
        if (Cart.Count == 0)
        {
            ErrorMessage = "Add an item to the bill first.";
            return;
        }

        PartMethod ??= PaymentMethods.FirstOrDefault();
        PartAmountText = Remaining() is var rest and > 0 ? rest.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
        Panel = TillPanel.Payment;
        Recalculate();
        RequestFocus("panel");
    }

    private decimal Remaining() => Math.Max(Total - PaymentParts.Sum(p => p.Amount), 0);

    [RelayCommand]
    private void AddPart()
    {
        if (PartMethod is null)
        {
            ErrorMessage = "Choose how this part is paid.";
            return;
        }

        if (TillMath.Amount(PartAmountText) is not { } amount || amount <= 0)
        {
            ErrorMessage = "Type the amount of this part.";
            return;
        }

        if (PartMethod.Kind == PaymentKind.Card && SalePayment.LooksLikeCardNumber(PartReference))
        {
            ErrorMessage = "Do not type the card number. Type only the slip or approval number from the card machine.";
            return;
        }

        ErrorMessage = null;
        PaymentParts.Add(new PaymentPart(PartMethod, amount, PartReference.Trim().Length == 0 ? null : PartReference.Trim(),
            PartGiftCard.Trim().Length == 0 ? null : PartGiftCard.Trim()));
        OnPropertyChanged(nameof(IsSplit));
        PartReference = string.Empty;
        PartGiftCard = string.Empty;
        PartAmountText = Remaining() is var rest and > 0 ? rest.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
        Recalculate();
    }

    /// <summary>Puts whatever is not paid yet on the chosen customer's account (a partial payment).</summary>
    [RelayCommand]
    private void RestOnCredit()
    {
        var credit = PaymentMethods.FirstOrDefault(m => m.Kind == PaymentKind.CustomerAccount);
        if (credit is null || Remaining() <= 0)
        {
            return;
        }

        if (Customer is null)
        {
            ErrorMessage = "Choose the customer (F3) before putting part of the bill on credit.";
            return;
        }

        PaymentParts.Add(new PaymentPart(credit, Remaining(), null, null));
        OnPropertyChanged(nameof(IsSplit));
        PartAmountText = string.Empty;
        Recalculate();
    }

    [RelayCommand]
    private void RemovePart(PaymentPart? part)
    {
        if (part is not null && PaymentParts.Remove(part))
        {
            OnPropertyChanged(nameof(IsSplit));
            PartAmountText = Remaining() is var rest and > 0 ? rest.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
            Recalculate();
        }
    }

    [RelayCommand]
    private void ClearSplit()
    {
        PaymentParts.Clear();
        OnPropertyChanged(nameof(IsSplit));
        Recalculate();
    }

    [RelayCommand]
    private Task CompleteAsync() => CompleteWithAsync(null);

    private async Task CompleteWithAsync(ManagerApprovalRequest? approval)
    {
        if (Cart.Count == 0)
        {
            ErrorMessage = "The bill is empty. Type an article number to add an item.";
            RequestFocus("article");
            return;
        }

        if (Cart.FirstOrDefault(l => l.DiscountError is not null) is { } wrong)
        {
            ErrorMessage = $"{wrong.ArticleNumber} {wrong.Item}: {wrong.DiscountError}";
            return;
        }

        if (BillDiscountError is { } billError)
        {
            ErrorMessage = billError;
            return;
        }

        if (BuildPayments() is not { } payments)
        {
            return;
        }

        var request = new CompleteSaleRequest(_billKey,
            [.. Cart.Select(l => new SaleLineInput(l.Variant.VariantId, l.Quantity, l.UnitPrice, l.Discount))],
            payments, BillDiscount, Customer?.Id, PriceLevel)
        {
            DiscountApproval = approval,
            CouponCode = Coupon?.Code,
            LeftOutOffers = [.. _leftOut],
            SalespersonId = Salesperson?.Id,
            ExpectedTotal = Total,
        };
        SaleResult? result = null;
        ManagerApprovalRequiredException? approvalNeeded = null;
        var changed = false;
        var kept = false;
        await RunAsync(async () =>
        {
            try
            {
                result = await _sales.CompleteAsync(request);
            }
            catch (ManagerApprovalRequiredException ex)
            {
                approvalNeeded = ex;
            }
            catch (BillChangedException)
            {
                changed = true;
                throw;
            }
            catch (ServerUnavailableException)
            {
                // Network mode: the bill stays on the screen and a copy is kept on this computer. It is never posted
                // anywhere else; "Complete" again sends the same key, so it cannot be recorded twice.
                KeepBill();
                kept = true;
                throw;
            }
        });
        if (kept && ErrorMessage is { } problem)
        {
            ErrorMessage = problem + " The bill stays on the screen and is kept on this computer until it is saved.";
        }
        if (changed)
        {
            await ReadOffersAgainAsync();
            return;
        }

        if (approvalNeeded is not null)
        {
            OpenApproval(TillApproval.Discount, approvalNeeded.Message);
            return;
        }

        if (result is null)
        {
            return;
        }

        ClosePanel();
        ManagerPassword = string.Empty;
        var paidCash = payments.Any(p => PaymentMethods.FirstOrDefault(m => m.Id == p.PaymentMethodId)?.Kind == PaymentKind.Cash);
        LastSale = new CompletedSaleInfo(result.SaleId, result.Number, result.Total, result.Change, result.OnCredit);
        ClearBill();
        _display.Show(CustomerDisplayText.Thanks(_shopName, result.Total, result.Change, result.OnCredit));
        StatusMessage = result.AlreadyRecorded
            ? $"Sale {result.Number} was already completed. It was not recorded again."
            : $"Sale {result.Number} completed." + (result.Change > 0 ? $" Give change: {TillMath.Rs(result.Change)}." : string.Empty);
        var drawerNote = OpenDrawer(paidCash);
        await ReadOffersAgainAsync();
        if (!result.AlreadyRecorded && Till?.Settings.ReceiptPrinting == ReceiptPrinting.Always)
        {
            // Automatic printing needs a receipt printer: without one the sale is done, and F9 prints on any printer.
            if (Till.ReceiptPrinter is null)
            {
                StatusMessage += " No receipt printer is set up, so the receipt was not printed automatically (F9 prints it).";
            }
            else
            {
                await PrintReceiptAsync(result.SaleId, result.Number);
            }
        }

        if (drawerNote is not null)
        {
            ErrorMessage = ErrorMessage is { Length: > 0 } printNote ? drawerNote + " " + printNote : drawerNote;
        }

        RequestFocus("article");
    }

    private List<SalePaymentInput>? BuildPayments()
    {
        if (IsSplit)
        {
            if (PaymentParts.Sum(p => p.Amount) < Total)
            {
                ErrorMessage = $"{TillMath.Rs(Total - PaymentParts.Sum(p => p.Amount))} of the bill is not paid yet. Add another part (F8).";
                return null;
            }

            return [.. PaymentParts.Select(p => new SalePaymentInput(p.Method.Id, p.Amount, p.Reference, p.GiftCardNumber))];
        }

        if (SelectedMethod is null)
        {
            ErrorMessage = "Choose how the customer pays.";
            return null;
        }

        if (Total == 0)
        {
            return [];
        }

        if (IsCash)
        {
            var typed = AmountReceivedText.Trim();
            var received = typed.Length == 0 ? Total : TillMath.Amount(typed);
            if (received is null || received < Total)
            {
                ErrorMessage = received is null
                    ? "Type the cash received as a number."
                    : $"The cash received is {TillMath.Rs(Total - received.Value)} less than the bill. Take the rest, or use Split payment.";
                RequestFocus("received");
                return null;
            }

            return [new SalePaymentInput(SelectedMethod.Id, received.Value)];
        }

        return
        [
            new SalePaymentInput(SelectedMethod.Id, Total, NeedsReference && PaymentReference.Trim().Length > 0 ? PaymentReference.Trim() : null,
                NeedsGiftCard ? GiftCardNumber.Trim() : null),
        ];
    }

    /// <summary>Opens the cash drawer for a cash payment when one is switched on; returns a note when it did not open.</summary>
    private string? OpenDrawer(bool paidCash)
    {
        if (!paidCash || Till is not { CashDrawer: true, ReceiptPrinter: { } printer })
        {
            return null;
        }

        try
        {
            SaleReceipts.OpenCashDrawer(printer, Till.Hardware.DrawerCommand);
            return null;
        }
        catch (Exception ex) when (DeviceErrors.IsDeviceFailure(ex))
        {
            Log.Warning(ex, "Cash drawer did not open");
            return "The cash drawer did not open. The sale is saved; open the drawer by hand.";
        }
    }

    // ------------------------------------------------------------------ receipts (F9)

    [RelayCommand]
    private async Task PrintLastAsync()
    {
        if (LastSale is { } last)
        {
            await PrintReceiptAsync(last.SaleId, last.Number);
            return;
        }

        Guid? id = null;
        if (!await RunAsync(async () => id = await _sales.GetLastSaleIdAsync()))
        {
            return;
        }

        if (id is null)
        {
            ErrorMessage = "You have not completed a sale yet.";
            return;
        }

        _printed.Add(id.Value); // printed (or offered) when it was completed
        await PrintReceiptAsync(id.Value, null);
    }

    /// <summary>The receipt of the sale just completed as a PDF, through WhatsApp or by e-mail.</summary>
    [RelayCommand]
    private Task ShareLastAsync()
    {
        if (LastSale is not { } last)
        {
            return Task.CompletedTask;
        }

        Panel = TillPanel.Share;
        RequestFocus("panel");
        return Share.OpenAsync(last.SaleId);
    }

    /// <summary>Takes the devices of this computer for the customer display (off unless switched on in Settings).</summary>
    private async Task ConfigureDisplayAsync(HardwareSettings hardware)
    {
        if (hardware.CustomerDisplay && _shopName is null)
        {
            try
            {
                _shopName = (await _business.GetAsync())?.BusinessName;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The display shows the default shop name; selling goes on.
                Log.Warning(ex, "Shop name for the customer display could not be read");
            }
        }

        _display.Configure(hardware, _shopName);
        if (Cart.Count == 0)
        {
            _display.ShowIdle();
        }
    }

    /// <summary>The item last added or changed and the bill so far, for the customer display.</summary>
    private void ShowOnDisplay(decimal total)
    {
        var line = SelectedLine is { } selected && Cart.Contains(selected) ? selected : Cart.LastOrDefault();
        if (line is null)
        {
            _display.ShowIdle();
            return;
        }

        var v = line.Variant;
        _display.Show(CustomerDisplayText.Item(_shopName, line.ArticleNumber, line.Name, v.Size, v.Colour, v.Width, line.Quantity, line.UnitPrice,
            Cart.Sum(l => l.Quantity), total));
    }

    private async Task PrintReceiptAsync(Guid saleId, string? number)
    {
        var again = _printed.Contains(saleId);
        ReceiptData? receipt = null;
        Application.Receipts.ReceiptSettings? settings = null;
        var message = StatusMessage;
        if (!await RunAsync(async () =>
            {
                receipt = await _sales.GetReceiptAsync(saleId, again);
                settings = await _settings.GetReceiptsAsync();
            }, message))
        {
            return;
        }

        try
        {
            if (_dialogs.PrintReceipt(_receipts.Sale(receipt!), settings!, Till?.ReceiptPrinter))
            {
                _printed.Add(saleId);
                StatusMessage = again ? $"Receipt {receipt!.Number} printed again." : message ?? $"Receipt {receipt!.Number} printed.";
            }
        }
        catch (Exception ex) when (DeviceErrors.IsDeviceFailure(ex))
        {
            Log.Warning(ex, "Receipt {Number} did not print", receipt!.Number);
            ErrorMessage = $"Sale {number ?? receipt.Number} is saved, but the receipt did not print: {ex.Message} Press F9 to print it when the printer is ready.";
        }
    }

    [RelayCommand]
    private void OpenHistory() => _navigator.NavigateTo(Application.Navigation.ModuleKeys.SalesHistory);

    [RelayCommand]
    private void OpenReturns() => _navigator.NavigateTo(Application.Navigation.ModuleKeys.Returns);

    [RelayCommand]
    private void OpenCash() => _navigator.NavigateTo(Application.Navigation.ModuleKeys.Cash);

    // ------------------------------------------------------------------ hold (F5) and resume (F6)

    [RelayCommand]
    private void OpenHold()
    {
        if (Cart.Count == 0)
        {
            ErrorMessage = "The bill is empty: there is nothing to hold.";
            return;
        }

        HoldLabel = Customer?.Name ?? string.Empty;
        Panel = TillPanel.Hold;
        RequestFocus("panel");
    }

    [RelayCommand]
    private async Task HoldAsync()
    {
        var request = new HoldRequest([.. Cart.Select(l => new HeldLine(l.Variant.VariantId, l.Quantity, l.UnitPrice, l.Discount))], BillDiscount, Customer?.Id,
            PriceLevel, HoldLabel)
        {
            CouponCode = Coupon?.Code,
            LeftOutOffers = [.. _leftOut],
            SalespersonId = Salesperson?.Id,
        };
        if (await RunAsync(() => _sales.HoldAsync(request), "The bill is on hold. Press F6 to bring it back."))
        {
            ClosePanel();
            ClearBill();
            RequestFocus("article");
        }
    }

    [RelayCommand]
    private async Task OpenResumeAsync()
    {
        IReadOnlyList<HeldBillItem> held = [];
        if (!await RunAsync(async () => held = await _sales.GetHeldAsync()))
        {
            return;
        }

        HeldBills.Clear();
        foreach (var item in held)
        {
            HeldBills.Add(new HeldBillRow(item, _timeZone.Format(item.HeldAtUtc, "hh:mm tt")));
        }

        SelectedHeld = HeldBills.FirstOrDefault();
        Panel = TillPanel.Resume;
        RequestFocus("panel");
    }

    [RelayCommand]
    private async Task ResumeHeldAsync(HeldBillRow? row)
    {
        row ??= SelectedHeld;
        if (row is null)
        {
            return;
        }

        if (Cart.Count > 0)
        {
            ErrorMessage = "Complete or hold the bill on the screen first.";
            return;
        }

        ResumedBill? bill = null;
        if (!await RunAsync(async () => bill = await _sales.ResumeAsync(row.Item.Id)))
        {
            return;
        }

        ClosePanel();
        ClearBill();
        PutOnScreen(bill!);
        StatusMessage = bill!.Notes.Count == 0 ? $"\"{row.Item.Label}\" is back on the screen." : string.Join(" ", bill.Notes);
        RequestFocus("article");
    }

    /// <summary>Network mode: asks whether to bring back the bill kept when the server did not answer.</summary>
    private void OfferKeptBill(TillDraft draft)
    {
        var when = _timeZone.ToLocal(draft.SavedAtUtc).ToString("dd-MMM-yyyy h:mm tt", CultureInfo.CurrentCulture);
        if (!_dialogs.Confirm("Bring back the unsaved bill?",
                $"A bill of {draft.Pieces} {(draft.Pieces == 1 ? "pair" : "pairs")} ({TillMath.Rs(draft.Total)}) could not be saved on {when} because the server did not answer. " +
                "Put it back on the screen to complete it? If it was in fact saved, completing it again shows the saved sale and nothing is recorded twice.",
                "Put it back", "Throw it away"))
        {
            _drafts.Clear();
            StatusMessage = "The unsaved bill was thrown away.";
            return;
        }

        ClearBill();
        PutOnScreen(draft.Bill);
        _billKey = draft.BillKey;
        _drafts.Save(draft); // ClearBill removed the file; it stays until the bill is saved
        StatusMessage = "The unsaved bill is back on the screen. Check it and press Complete.";
        RequestFocus("article");
    }

    private void KeepBill()
    {
        var bill = new ResumedBill([.. Cart.Select(l => new ResumedLine(l.Article, l.Variant, l.Quantity, l.UnitPrice, l.Discount))], BillDiscount, Customer, PriceLevel, [])
        {
            Coupon = Coupon,
            LeftOutOffers = [.. _leftOut],
            SalespersonId = Salesperson?.Id,
        };
        _drafts.Save(new TillDraft(_billKey, bill, Cart.Sum(l => l.Quantity), Total, _time.GetUtcNow().UtcDateTime, _session.CurrentUser?.Username ?? string.Empty));
    }

    private void PutOnScreen(ResumedBill bill)
    {
        IsWholesale = bill.PriceLevel == SalePriceLevel.Wholesale;
        _leftOut.UnionWith(bill.LeftOutOffers);
        Coupon = bill.Coupon;
        foreach (var line in bill.Lines)
        {
            var cartLine = new CartLine(line.Article, line.Variant, line.Quantity, line.UnitPrice)
            {
                DiscountText = line.Discount > 0 ? line.Discount.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
            };
            cartLine.PropertyChanged += OnLineChanged;
            Cart.Add(cartLine);
        }

        BillDiscountText = bill.BillDiscount > 0 ? bill.BillDiscount.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
        Customer = bill.Customer;
        ChooseSalesperson(bill.SalespersonId);
        SelectedLine = Cart.LastOrDefault();
    }

    [RelayCommand]
    private async Task DiscardHeldAsync(HeldBillRow? row)
    {
        row ??= SelectedHeld;
        if (row is null || !_dialogs.Confirm("Throw away the held bill?", $"\"{row.Item.Label}\" ({TillMath.Rs(row.Item.Total)}) will be thrown away and its pieces go back on sale.",
                "Throw away", destructive: true))
        {
            return;
        }

        if (Till?.CanCancelDraft != true)
        {
            _discardHeldId = row.Item.Id;
            OpenApproval(TillApproval.DiscardHeld, "Throwing away a held bill needs a manager's approval.");
            return;
        }

        if (await RunAsync(() => _sales.DiscardHeldAsync(row.Item.Id, null), $"\"{row.Item.Label}\" was thrown away."))
        {
            HeldBills.Remove(row);
        }
    }

    // ------------------------------------------------------------------ cancelling the bill

    [RelayCommand]
    private async Task CancelBillAsync()
    {
        if (Cart.Count == 0)
        {
            ClearBill();
            return;
        }

        if (!_dialogs.Confirm("Cancel this bill?", "The items are taken off the bill. Nothing is sold and the stock does not change.", "Cancel the bill", "Keep the bill",
                destructive: true))
        {
            return;
        }

        if (Till?.CanCancelDraft != true)
        {
            OpenApproval(TillApproval.CancelBill, "Cancelling a bill needs a manager's approval.");
            return;
        }

        await CancelBillWithAsync(null);
    }

    private async Task CancelBillWithAsync(ManagerApprovalRequest? approval)
    {
        if (await RunAsync(() => _sales.CancelDraftAsync(Cart.Sum(l => l.Quantity), Total, approval), "The bill was cancelled."))
        {
            ClosePanel();
            ClearBill();
            RequestFocus("article");
        }
    }

    // ------------------------------------------------------------------ price check (F7)

    [RelayCommand]
    private void OpenPriceCheck()
    {
        PriceCheckText = string.Empty;
        PriceCheckArticle = null;
        PriceCheckVariants.Clear();
        PriceCheckMatches.Clear();
        Panel = TillPanel.PriceCheck;
        RequestFocus("panel");
    }

    [RelayCommand]
    private async Task PriceCheckAsync()
    {
        TillLookup? found = null;
        if (!await RunAsync(async () => found = await _sales.LookupAsync(PriceCheckText)))
        {
            return;
        }

        PriceCheckMatches.Clear();
        if (found!.Article is { } article)
        {
            ShowPriceCheck(article);
            return;
        }

        ShowPriceCheck(null);
        foreach (var match in found.Matches)
        {
            PriceCheckMatches.Add(new MatchRow(match, null));
        }

        if (found.Matches.Count == 0)
        {
            ErrorMessage = $"No article matches \"{PriceCheckText.Trim()}\".";
        }
    }

    [RelayCommand]
    private async Task PriceCheckMatchAsync(MatchRow? row)
    {
        if (row is null)
        {
            return;
        }

        TillArticle? article = null;
        if (await RunAsync(async () => article = await _sales.GetArticleAsync(row.Match.ProductId)))
        {
            PriceCheckMatches.Clear();
            ShowPriceCheck(article);
        }
    }

    private void ShowPriceCheck(TillArticle? article)
    {
        PriceCheckArticle = article;
        PriceCheckVariants.Clear();
        foreach (var variant in article?.Variants.Where(v => v.IsActive) ?? [])
        {
            PriceCheckVariants.Add(variant);
        }
    }

    /// <summary>Puts the article of the price check on the till, to sell it.</summary>
    [RelayCommand]
    private void SellPriceChecked()
    {
        if (PriceCheckArticle is { } article)
        {
            ClosePanel();
            ShowArticle(article);
        }
    }

    // ------------------------------------------------------------------ manager approval

    private void OpenApproval(TillApproval reason, string message)
    {
        PendingApproval = reason;
        ApprovalMessage = message;
        ManagerPassword = string.Empty;
        Panel = TillPanel.Approval;
        ErrorMessage = null;
        RequestFocus("panel");
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (string.IsNullOrWhiteSpace(ManagerUsername) || string.IsNullOrEmpty(ManagerPassword))
        {
            ErrorMessage = "The manager types their username and password.";
            return;
        }

        var reason = string.IsNullOrWhiteSpace(ApprovalReason) ? null : ApprovalReason.Trim();
        switch (PendingApproval)
        {
            case TillApproval.Discount:
                await CompleteWithAsync(new ManagerApprovalRequest(Permissions.SalesDiscountOverride, "Sale discount", ManagerUsername.Trim(), ManagerPassword, reason));
                break;
            case TillApproval.CancelBill:
                await CancelBillWithAsync(new ManagerApprovalRequest(Permissions.SalesCancelDraft, "Cancel an unpaid bill", ManagerUsername.Trim(), ManagerPassword, reason));
                break;
            case TillApproval.DiscardHeld when _discardHeldId is { } id:
                if (await RunAsync(() => _sales.DiscardHeldAsync(id, new ManagerApprovalRequest(Permissions.SalesCancelDraft, "Throw away a held bill",
                        ManagerUsername.Trim(), ManagerPassword, reason)), "The held bill was thrown away."))
                {
                    ClosePanel();
                }

                break;
        }

        ManagerPassword = string.Empty;
        if (Panel != TillPanel.Approval)
        {
            PendingApproval = TillApproval.None;
            ApprovalReason = string.Empty;
        }
    }

    // ------------------------------------------------------------------ panels and focus

    [RelayCommand]
    private void ClosePanel()
    {
        if (Panel == TillPanel.Approval)
        {
            ManagerPassword = string.Empty;
            PendingApproval = TillApproval.None;
        }

        Panel = TillPanel.None;
        RequestFocus("article");
    }

    /// <summary>Esc: closes the open panel; returns false when none was open.</summary>
    public bool CloseOpenPanel()
    {
        if (Panel == TillPanel.None)
        {
            return false;
        }

        ClosePanel();
        return true;
    }

    private void ClearBill()
    {
        _drafts.Clear();
        foreach (var line in Cart)
        {
            line.PropertyChanged -= OnLineChanged;
        }

        Cart.Clear();
        _leftOut.Clear();
        Coupon = null;
        CouponText = string.Empty;
        PaymentParts.Clear();
        OnPropertyChanged(nameof(IsSplit));
        BillDiscountText = string.Empty;
        AmountReceivedText = string.Empty;
        PaymentReference = string.Empty;
        GiftCardNumber = string.Empty;
        Customer = null;
        ChooseSalesperson(Till?.OwnEmployeeId);
        IsWholesale = false;
        Article = null;
        ArticleImage = null;
        Colours.Clear();
        Sizes.Clear();
        ArticleText = string.Empty;
        SelectedMethod = PaymentMethods.FirstOrDefault(m => m.Kind == PaymentKind.Cash) ?? PaymentMethods.FirstOrDefault();
        _billKey = Guid.CreateVersion7();
        Recalculate();
    }

    private void RequestFocus(string target) => FocusRequested?.Invoke(this, target);

    private string PriceRange(TillArticle article)
    {
        var prices = article.Variants.Where(v => v.IsActive).Select(v => v.Price(PriceLevel)).DefaultIfEmpty(0).ToList();
        return prices.Min() == prices.Max() ? TillMath.Rs(prices.Min()) : $"{TillMath.Rs(prices.Min())} – {TillMath.Rs(prices.Max())}";
    }
}

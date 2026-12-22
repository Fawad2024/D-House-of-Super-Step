using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Promotions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>Something to choose from a list, with the words the shop uses.</summary>
public sealed record Option<T>(T Value, string Name)
{
    public override string ToString() => Name;
}

public sealed record OfferListRow(PromotionListItem Item)
{
    public string DaysText => $"{Day(Item.Terms.StartsOn)} – {Day(Item.Terms.EndsOn)}";
    public string StateText => PromotionsViewModel.StateText(Item.State);
    public string GivesText => Item.Gives;
    public string UsedText => Item.Bills == 0 ? string.Empty : $"{Item.Bills.ToString("#,##0", CultureInfo.InvariantCulture)} {(Item.Bills == 1 ? "bill" : "bills")}";
    public bool IsRunning => Item.State == PromotionState.Running;

    private static string Day(DateOnly day) => day.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
}

public sealed record CouponRow(CouponItem Item)
{
    public string UsedText => Item.MaxUses is { } most ? $"{Item.Bills} of {most}" : Item.Bills.ToString(CultureInfo.InvariantCulture);
    public string StateText => !Item.IsActive ? "Switched off" : Item.IsUsedUp ? "Used up" : "Can be used";
    public string ActionText => Item.IsActive ? "Switch off" : "Switch on";
}

public sealed record BelowMinimumRow(BelowMinimumArticle Item)
{
    public string Text => $"{Item.ArticleNumber} {Item.Name}: {Amounts.Format(Item.OfferPrice)} with the offer, lowest price {Amounts.Format(Item.MinimumPrice)}";
}

public sealed record ChangeRow(string When, string? By, string What);

/// <summary>The Offers tab: the list of offers, the form of one offer, its coupons and its history.</summary>
public sealed partial class OffersViewModel : AccountsTabViewModel
{
    private readonly IPromotionService _promotions;
    private readonly DisplayTimeZone _timeZone;
    private PromotionChoices? _choices;
    private Guid? _id;
    private bool _wasBelowApproved;
    private bool _loading;

    public OffersViewModel(IPromotionService promotions, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        (_promotions, _timeZone) = (promotions, timeZone);
        CanManage = session.HasPermission(Permissions.PromotionsManage);
        MayApproveBelow = session.HasPermission(Permissions.SalesDiscountOverride);
        _kind = Kinds[0];
        _unit = Units[0];
        _price = PriceLists[0];
        _customerKind = CustomerKinds[0];
        _targetKind = TargetKinds[0];
    }

    public bool CanManage { get; }
    public bool MayApproveBelow { get; }

    // ------------------------------------------------------------------ the list

    public ObservableCollection<OfferListRow> Items { get; } = [];

    [ObservableProperty] private OfferListRow? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewing), nameof(DetailTitle), nameof(Summary), nameof(SwitchText), nameof(HasCoupons), nameof(IsLocked), nameof(CoverageText), nameof(HasBelow), nameof(BelowHeading))]
    private PromotionDetails? _details;

    public ObservableCollection<CouponRow> Coupons { get; } = [];
    public ObservableCollection<BelowMinimumRow> Below { get; } = [];
    public ObservableCollection<ChangeRow> History { get; } = [];

    public bool IsViewing => Details is not null && !IsEditing;
    public bool IsChoosing => Details is null && !IsEditing;
    public string DetailTitle => Details?.Name ?? string.Empty;
    public bool HasCoupons => Details is { Terms.Type: PromotionType.Coupon };
    public string SwitchText => Details is { IsActive: true } ? "Switch off" : "Switch on";
    public bool HasBelow => Details is { Coverage.BelowMinimum.Count: > 0 };

    public string BelowHeading => Details is { Terms.BelowMinimumApproved: true }
        ? "These articles go below their lowest price. The offer is allowed to; the till does not ask."
        : "These articles go below their lowest price. The till asks for a manager each time.";

    public string Summary => Details is not { } d ? string.Empty : string.Join("\n", new[]
    {
        $"{PromotionText.Name(d.Terms.Type)}: {PromotionText.Gives(d.Terms)}",
        $"{PromotionsViewModel.StateText(d.State)} · {d.Terms.StartsOn.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)} to {d.Terms.EndsOn.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)}",
        d.Targets.Count == 0 ? "For every article" : "For " + string.Join(" · ", d.Targets.GroupBy(t => t.Kind).Select(g => string.Join(", ", g.Take(8).Select(t => t.Name)) + (g.Count() > 8 ? $" and {g.Count() - 8} more" : string.Empty))),
        PromotionText.Needs(d.Terms) is { Length: > 0 } needs ? "Conditions: " + needs : null,
        $"Priority {d.Terms.Priority}" + (d.Terms.Combines ? " · works together with other offers" : " · not together with other offers") + (d.Terms.WithMembership ? " · members also get their own discount" : string.Empty),
        d.Bills == 0 ? "Not used yet" : $"Used on {d.Bills} {(d.Bills == 1 ? "bill" : "bills")}, {Amounts.Format(d.Discount)} taken off in all",
        string.IsNullOrWhiteSpace(d.Notes) ? null : d.Notes,
    }.OfType<string>());

    public string CoverageText => Details is not { } d ? string.Empty
        : d.Coverage.Articles switch { 0 => "No article in the shop fits this offer now.", 1 => "1 article fits this offer now.", var n => $"{n.ToString("#,##0", CultureInfo.InvariantCulture)} articles fit this offer now." };

    protected override async Task ReadAsync()
    {
        var offers = await _promotions.GetOffersAsync();
        _choices = await _promotions.GetChoicesAsync();
        _loading = true;
        Items.Clear();
        foreach (var offer in offers)
        {
            Items.Add(new OfferListRow(offer));
        }

        Selected = Items.FirstOrDefault(i => i.Item.Id == Details?.Id);
        _loading = false;
        if (!IsEditing)
        {
            Show(Selected is { } row ? await _promotions.GetOfferAsync(row.Item.Id) : null);
        }
    }

    partial void OnSelectedChanged(OfferListRow? value)
    {
        if (!_loading && !IsEditing && value is not null)
        {
            _ = RunAsync(async () => Show(await _promotions.GetOfferAsync(value.Item.Id)));
        }
    }

    private void Show(PromotionDetails? details)
    {
        Details = details;
        Fill(Coupons, details?.Coupons.Select(c => new CouponRow(c)));
        Fill(Below, details?.Coverage.BelowMinimum.Take(50).Select(b => new BelowMinimumRow(b)));
        Fill(History, details?.History.Select(h => new ChangeRow(_timeZone.Format(h.AtUtc, "dd-MMM-yyyy hh:mm tt"), h.By, h.What)));
        OnPropertyChanged(nameof(IsChoosing));
    }

    private static void Fill<T>(ObservableCollection<T> list, IEnumerable<T>? items)
    {
        list.Clear();
        foreach (var item in items ?? [])
        {
            list.Add(item);
        }
    }

    private async Task ShowAgainAsync(Guid id)
    {
        Details = await _promotions.GetOfferAsync(id);
        await ReadAsync();
    }

    [RelayCommand]
    private async Task SwitchAsync()
    {
        if (Details is { } d)
        {
            await RunAsync(async () =>
            {
                await _promotions.SwitchAsync(d.Id, !d.IsActive);
                await ShowAgainAsync(d.Id);
            }, d.IsActive ? $"\"{d.Name}\" is switched off. The till no longer uses it." : $"\"{d.Name}\" is switched on.");
        }
    }

    // ------------------------------------------------------------------ coupons

    [ObservableProperty] private string _couponCode = string.Empty;
    [ObservableProperty] private string _couponUses = string.Empty;
    [ObservableProperty] private string _couponCount = string.Empty;

    [RelayCommand]
    private async Task AddCouponAsync()
    {
        if (Details is { } d && await RunAsync(async () =>
            {
                await _promotions.AddCouponAsync(d.Id, CouponCode, Limit(CouponUses, "on how many bills the code works"));
                await ShowAgainAsync(d.Id);
            }, $"The code {CouponCode.Trim().ToUpperInvariant()} can be used at the till."))
        {
            CouponCode = string.Empty;
        }
    }

    [RelayCommand]
    private async Task MakeCouponsAsync()
    {
        if (Details is { } d && await RunAsync(async () =>
            {
                await _promotions.MakeCouponsAsync(d.Id, Whole(CouponCount, "how many codes to make"), Limit(CouponUses, "on how many bills each code works"));
                await ShowAgainAsync(d.Id);
            }, "The codes were made. Save the report \"Coupon codes\" to Excel to print them."))
        {
            CouponCount = string.Empty;
        }
    }

    [RelayCommand]
    private Task SwitchCouponAsync(CouponRow? row) => row is null || Details is not { } d ? Task.CompletedTask : RunAsync(async () =>
    {
        await _promotions.SwitchCouponAsync(row.Item.Id, !row.Item.IsActive);
        await ShowAgainAsync(d.Id);
    }, $"The code {row.Item.Code} is switched {(row.Item.IsActive ? "off" : "on")}.");

    // ------------------------------------------------------------------ the form

    public static IReadOnlyList<Option<PromotionType>> Kinds { get; } = [.. Enum.GetValues<PromotionType>().Select(t => new Option<PromotionType>(t, PromotionText.Name(t)))];

    public static IReadOnlyList<Option<DiscountType>> Units { get; } = [new(DiscountType.Percentage, "Percent (%)"), new(DiscountType.FixedAmount, "Rupees")];

    public static IReadOnlyList<Option<PromotionPrices>> PriceLists { get; } =
        [new(PromotionPrices.Retail, "Retail bills"), new(PromotionPrices.Wholesale, "Wholesale bills"), new(PromotionPrices.Both, "Retail and wholesale bills")];

    public static IReadOnlyList<Option<CustomerCategory?>> CustomerKinds { get; } =
        [new(null, "Everyone"), .. Enum.GetValues<CustomerCategory>().Select(c => new Option<CustomerCategory?>(c, $"{PromotionText.Name(c)} customers"))];

    public static IReadOnlyList<Option<PromotionTargetKind>> TargetKinds { get; } =
        [.. Enum.GetValues<PromotionTargetKind>().Select(k => new Option<PromotionTargetKind>(k, PromotionText.Name(k)))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewing), nameof(IsChoosing), nameof(HasUnsavedChanges), nameof(IsListEnabled))]
    private bool _isEditing;

    public bool IsListEnabled => !IsEditing;
    public override bool HasUnsavedChanges => IsEditing;

    /// <summary>The offer was used: only its name, last day, limits and how it works with others can change.</summary>
    public bool IsLocked => IsEditing && _id is not null && Details is { IsUsed: true };
    public bool IsOpen => !IsLocked;
    public string FormTitle => _id is null ? "New offer" : $"Change \"{Details?.Name}\"";

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindHelp), nameof(CanChooseUnit), nameof(IsGroup), nameof(ShowsPrices), nameof(ValueLabel), nameof(Example))]
    private Option<PromotionType> _kind;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValueLabel), nameof(Example))]
    private Option<DiscountType> _unit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Example))]
    private string _valueText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Example))]
    private string _buyText = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Example))]
    private string _getText = "1";

    [ObservableProperty] private DateTime? _startsOn;
    [ObservableProperty] private DateTime? _endsOn;
    [ObservableProperty] private string _minimumPieces = string.Empty;
    [ObservableProperty] private string _minimumAmount = string.Empty;
    [ObservableProperty] private bool _membersOnly;
    [ObservableProperty] private Option<CustomerCategory?> _customerKind;
    [ObservableProperty] private Option<PromotionPrices> _price;
    [ObservableProperty] private string _maxUses = string.Empty;
    [ObservableProperty] private string _maxEach = string.Empty;
    [ObservableProperty] private string _priorityText = "50";
    [ObservableProperty] private bool _combines;
    [ObservableProperty] private bool _withMembership;
    [ObservableProperty] private bool _belowApproved;

    public bool CanChooseUnit => Kind.Value is not (PromotionType.Percentage or PromotionType.FixedAmount or PromotionType.BuyOneGetOne);
    public bool IsGroup => Kind.Value == PromotionType.BuyOneGetOne;
    public bool ShowsPrices => Kind.Value != PromotionType.Wholesale;
    public bool CanApproveBelow => MayApproveBelow || _wasBelowApproved;
    public string ValueLabel => IsGroup ? "Off the cheaper pieces (%)" : Unit.Value == DiscountType.Percentage ? "Discount (%)" : "Discount (Rs)";

    public string KindHelp => Kind.Value switch
    {
        PromotionType.Percentage => "A percentage off every article, or only the ones you choose below.",
        PromotionType.FixedAmount => "The same amount in rupees off every piece.",
        PromotionType.Article => "Off the articles you choose below.",
        PromotionType.Category => "Off everything in the categories you choose below.",
        PromotionType.Brand => "Off everything of the brands you choose below.",
        PromotionType.SizeClearance => "Clears the last sizes: choose the sizes below, and articles or categories if it is not for all.",
        PromotionType.ColourClearance => "Clears colours: choose the colours below, and articles or categories if it is not for all.",
        PromotionType.BuyOneGetOne => "The cheaper pieces are free (100%) or cheaper. The customer always pays the dearer ones.",
        PromotionType.BuyTwo => "Off each piece when the customer buys two or more together.",
        PromotionType.Bundle => "Off a set: one of each article (or category) you choose below, bought together.",
        PromotionType.MinimumBill => "Off the bill when it reaches an amount.",
        PromotionType.Membership => "Off the bill for members, or for one kind of customer.",
        PromotionType.Coupon => "Off the bill with a code. Save the offer first, then add its codes.",
        _ => "Off bills at wholesale prices.",
    };

    /// <summary>The offer told in words while it is typed.</summary>
    public string Example
    {
        get
        {
            if (TillMath.Amount(ValueText) is not { } value || value <= 0)
            {
                return string.Empty;
            }

            _ = int.TryParse(BuyText, NumberStyles.None, CultureInfo.InvariantCulture, out var buy);
            _ = int.TryParse(GetText, NumberStyles.None, CultureInfo.InvariantCulture, out var get);
            return "The customer gets: " + PromotionText.Gives(new PromotionTerms(Kind.Value, Unit.Value, value, default, default) { BuyQuantity = Math.Max(buy, 1), GetQuantity = Math.Max(get, 1) });
        }
    }

    partial void OnKindChanged(Option<PromotionType> value)
    {
        if (_loading)
        {
            return;
        }

        Unit = value.Value switch
        {
            PromotionType.Percentage or PromotionType.BuyOneGetOne => Units[0],
            PromotionType.FixedAmount => Units[1],
            _ => Unit,
        };
        if (value.Value == PromotionType.BuyOneGetOne && ValueText.Length == 0)
        {
            ValueText = "100";
        }

        if (value.Value == PromotionType.BuyTwo && MinimumPieces.Length == 0)
        {
            MinimumPieces = "2";
        }

        if (value.Value == PromotionType.Membership && CustomerKind.Value is null)
        {
            MembersOnly = true;
        }

        var needed = PromotionRules.NeededTarget(value.Value) ?? (value.Value == PromotionType.Bundle ? PromotionTargetKind.Article : TargetKind.Value);
        TargetKind = TargetKinds.First(k => k.Value == needed);
    }

    [RelayCommand]
    private void New() => Open(null, null, string.Empty, string.Empty,
        new PromotionTerms(PromotionType.Percentage, DiscountType.Percentage, 0, DateOnly.FromDateTime(Today), DateOnly.FromDateTime(Today.AddDays(6))), []);

    [RelayCommand]
    private void Edit()
    {
        if (Details is { } d)
        {
            Open(d.Id, d, d.Name, d.Notes, d.Terms, d.Targets);
        }
    }

    /// <summary>A new offer with the same terms, starting today.</summary>
    [RelayCommand]
    private void Copy()
    {
        if (Details is { } d)
        {
            var start = DateOnly.FromDateTime(Today);
            Open(null, null, d.Name, d.Notes, d.Terms with { StartsOn = start, EndsOn = start.AddDays(d.Terms.EndsOn.DayNumber - d.Terms.StartsOn.DayNumber), BelowMinimumApproved = d.Terms.BelowMinimumApproved && MayApproveBelow }, d.Targets);
        }
    }

    private void Open(Guid? id, PromotionDetails? details, string name, string? notes, PromotionTerms t, IReadOnlyList<PromotionTargetItem> targets)
    {
        _loading = true;
        _id = id;
        _wasBelowApproved = details?.Terms.BelowMinimumApproved == true;
        (Name, Notes) = (name, notes ?? string.Empty);
        (Kind, Unit) = (Kinds.First(k => k.Value == t.Type), Units.First(u => u.Value == t.DiscountType));
        (ValueText, BuyText, GetText) = (t.Value == 0 ? string.Empty : PromotionText.Number(t.Value), Plain(t.BuyQuantity), Plain(t.GetQuantity));
        (StartsOn, EndsOn) = (t.StartsOn.ToDateTime(TimeOnly.MinValue), t.EndsOn.ToDateTime(TimeOnly.MinValue));
        (MinimumPieces, MinimumAmount) = (t.MinimumQuantity > 1 ? Plain(t.MinimumQuantity) : string.Empty, t.MinimumAmount > 0 ? PromotionText.Number(t.MinimumAmount) : string.Empty);
        (MembersOnly, CustomerKind, Price) = (t.MembersOnly, CustomerKinds.First(c => c.Value == t.CustomerCategory), PriceLists.First(p => p.Value == t.Prices));
        (MaxUses, MaxEach, PriorityText) = (t.MaxUses is { } most ? Plain(most) : string.Empty, t.MaxUsesPerCustomer is { } each ? Plain(each) : string.Empty, Plain(t.Priority));
        (Combines, WithMembership, BelowApproved) = (t.Combines, t.WithMembership, t.BelowMinimumApproved);
        Fill(Targets, targets);
        FindText = string.Empty;
        TargetKind = TargetKinds.First(k => k.Value == (PromotionRules.NeededTarget(t.Type) ?? PromotionTargetKind.Article));
        _loading = false;
        (ErrorMessage, StatusMessage) = (null, null);
        IsEditing = true;
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(FormTitle));
        OnPropertyChanged(nameof(CanApproveBelow));
        ShowFound();
    }

    [RelayCommand]
    private void Cancel()
    {
        ErrorMessage = null;
        IsEditing = false;
        OnPropertyChanged(nameof(IsLocked));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        PromotionDetails? saved = null;
        if (!await RunAsync(async () =>
            {
                var terms = new PromotionTerms(Kind.Value, Unit.Value, TillMath.Amount(ValueText.Trim().TrimEnd('%')) ?? throw new AppValidationException("Type the discount as a number."),
                    DayOf(StartsOn), DayOf(EndsOn))
                {
                    BuyQuantity = IsGroup ? Whole(BuyText, "how many pieces are bought") : 1,
                    GetQuantity = IsGroup ? Whole(GetText, "how many pieces are free") : 1,
                    MinimumQuantity = Limit(MinimumPieces, "the fewest pieces") ?? 1,
                    MinimumAmount = MinimumAmount.Trim().Length == 0 ? 0m : AmountOf(MinimumAmount),
                    MembersOnly = MembersOnly,
                    CustomerCategory = CustomerKind.Value,
                    Prices = Price.Value,
                    MaxUses = Limit(MaxUses, "the limit of bills"),
                    MaxUsesPerCustomer = Limit(MaxEach, "the limit for one customer"),
                    Priority = Whole(PriorityText, "the priority"),
                    Combines = Combines,
                    WithMembership = WithMembership,
                    BelowMinimumApproved = BelowApproved,
                };
                var id = await _promotions.SaveAsync(new SavePromotionRequest(_id, Name, Notes, terms, [.. Targets.Select(t => (t.Kind, t.Id))]));
                saved = await _promotions.GetOfferAsync(id);
            }))
        {
            return;
        }

        IsEditing = false;
        Details = saved;
        await RunAsync(ReadAsync, saved!.Terms.Type == PromotionType.Coupon && saved.Coupons.Count == 0
            ? $"\"{saved.Name}\" was saved. Now add its codes below."
            : $"\"{saved.Name}\" was saved. The till uses it by itself on its days.");
    }

    private static string Plain(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static int Whole(string text, string what) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : throw new AppValidationException($"Type {what} as a whole number.");

    private static int? Limit(string text, string what) => text.Trim().Length == 0 ? null : Whole(text, what);

    // ------------------------------------------------------------------ what the offer covers

    public ObservableCollection<PromotionTargetItem> Targets { get; } = [];
    public ObservableCollection<PromotionTargetItem> Found { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FindHint))]
    private Option<PromotionTargetKind> _targetKind;

    [ObservableProperty] private string _findText = string.Empty;

    public string FindHint => TargetKind.Value == PromotionTargetKind.Article ? "Article number or name" : $"Find in {TargetKind.Name.ToLowerInvariant()}";

    partial void OnTargetKindChanged(Option<PromotionTargetKind> value)
    {
        if (!_loading)
        {
            FindText = string.Empty;
            ShowFound();
        }
    }

    partial void OnFindTextChanged(string value)
    {
        if (!_loading)
        {
            ShowFound();
        }
    }

    private void ShowFound()
    {
        var kind = TargetKind.Value;
        if (kind == PromotionTargetKind.Article)
        {
            _ = FindArticlesAsync(FindText);
            return;
        }

        var all = kind switch
        {
            PromotionTargetKind.Category => _choices?.Categories,
            PromotionTargetKind.Brand => _choices?.Brands,
            PromotionTargetKind.Collection => _choices?.Collections,
            PromotionTargetKind.Colour => _choices?.Colours,
            _ => _choices?.Sizes,
        } ?? [];
        Fill(Found, all.Where(c => c.Name.Contains(FindText.Trim(), StringComparison.CurrentCultureIgnoreCase) && !Targets.Any(t => t.Kind == kind && t.Id == c.Id)));
    }

    private async Task FindArticlesAsync(string text)
    {
        await Task.Delay(250);
        if (text != FindText || TargetKind.Value != PromotionTargetKind.Article)
        {
            return; // more was typed meanwhile
        }

        try
        {
            var found = await _promotions.FindArticlesAsync(text);
            if (text == FindText && TargetKind.Value == PromotionTargetKind.Article)
            {
                Fill(Found, found.Where(c => !Targets.Any(t => t.Kind == c.Kind && t.Id == c.Id)));
            }
        }
        catch (AppValidationException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void AddTarget(PromotionTargetItem? item)
    {
        if (item is not null && IsOpen && !Targets.Any(t => t.Kind == item.Kind && t.Id == item.Id))
        {
            Targets.Add(item);
            Found.Remove(item);
        }
    }

    [RelayCommand]
    private void RemoveTarget(PromotionTargetItem? item)
    {
        if (item is not null && IsOpen)
        {
            Targets.Remove(item);
            ShowFound();
        }
    }
}

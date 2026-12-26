using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Documents;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record CustomerListRow(CustomerListItem Item)
{
    public string BalanceText => Item.Balance == 0 ? string.Empty : CustomerAccountsViewModel.BalanceOf(Item.Balance);
    public string KindText => string.Join(" · ", new[] { CustomersViewModel.CategoryText(Item.Category), Item.Level ?? (Item.MembershipNumber is null ? null : "Member"),
        Item.Points == 0 ? null : $"{Item.Points.ToString("#,##0", CultureInfo.InvariantCulture)} points" }.OfType<string>());
}

public sealed record CustomerPurchaseRow(CustomerPurchase Item, string When)
{
    public string TotalText => Amounts.Format(Item.Total);
    public string CreditText => Item.OnCredit > 0 ? Amounts.Format(Item.OnCredit) : string.Empty;
}

public sealed record CustomerReturnRow(CustomerReturn Item, string When)
{
    public string ValueText => Amounts.Format(Item.Value);
}

public sealed record FavouriteRow(FavouriteArticle Item)
{
    public string LastText => Item.LastBought.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
}

public sealed record PointsRow(PointsHistoryRow Item, string When)
{
    public string PointsText => Item.Points.ToString("+#,##0;-#,##0;0", CultureInfo.InvariantCulture);
    public string ExpiresText => Item.ExpiresOn?.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) ?? string.Empty;
    public string Details => string.Join(" · ", new[] { Item.Document, Item.Notes, Item.By }.Where(t => !string.IsNullOrWhiteSpace(t)));
}

/// <summary>
/// The Customers page: who the customers are, what they bought and returned, what they owe and their loyalty points.
/// People who just walk in need no entry here; the till sells to them without a name.
/// </summary>
public sealed partial class CustomersViewModel : PageViewModel
{
    public const int PeopleTab = 0;
    public const int AccountsTab = 1;
    public const int LoyaltyTab = 2;
    public const int GiftCardsTab = 3;
    public const int ReportsTab = 4;

    private readonly ICustomerService _customers;
    private readonly ICustomerAccountService _accounts;
    private readonly ILoyaltyService _loyalty;
    private readonly IBusinessProfileService _business;
    private readonly PurchaseDocuments _documents;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private SaveCustomerRequest? _original;
    private Guid _adjustKey = Guid.CreateVersion7();
    private bool _loading;

    public CustomersViewModel(ICustomerService customers, ICustomerAccountService accounts, ILoyaltyService loyalty, IBusinessProfileService business, PurchaseDocuments documents,
        DialogService dialogs, DisplayTimeZone timeZone, TimeProvider timeProvider, CurrentSession session, CustomerAccountsViewModel payments, LoyaltyViewModel rules,
        GiftCardsViewModel giftCards, CustomerReportsViewModel reports)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(timeProvider);
        (_customers, _accounts, _loyalty, _business, _documents, _dialogs, _timeZone) = (customers, accounts, loyalty, business, documents, dialogs, timeZone);
        (Payments, Rules, GiftCards, Reports) = (payments, rules, giftCards, reports);
        CanManage = session.HasPermission(Permissions.CustomersManage);
        CanAdjust = session.HasPermission(Permissions.CustomersLoyalty);
        CanSetLimit = session.HasPermission(Permissions.SalesCreditLimit);
        CanSetBalance = session.HasPermission(Permissions.AccountsPostJournal);
        CanReceive = session.HasPermission(Permissions.AccountsReceivePayments);
        CanSeeAccounts = CanReceive || (session.HasPermission(Permissions.AccountsViewFinancialReports) && session.HasPermission(Permissions.AccountsViewProfit));
        var today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
        (_from, _to) = (today.AddDays(-89), today);
        _filter = Filters[0];
        _category = Categories[0];
    }

    public static string? CategoryText(CustomerCategory category) => category switch
    {
        CustomerCategory.Regular => null,
        CustomerCategory.Vip => "VIP",
        _ => category.ToString(),
    };

    public override string Title => "Customers";
    public override string Subtitle => "Details, history, loyalty points and gift cards";
    public override bool HasUnsavedChanges => IsEditing || Payments.HasUnsavedChanges || Rules.HasUnsavedChanges || GiftCards.HasUnsavedChanges;

    public bool CanManage { get; }
    public bool CanAdjust { get; }
    public bool CanSetLimit { get; }
    public bool CanSetBalance { get; }
    public bool CanReceive { get; }
    public bool CanSeeAccounts { get; }

    public CustomerAccountsViewModel Payments { get; }
    public LoyaltyViewModel Rules { get; }
    public GiftCardsViewModel GiftCards { get; }
    public CustomerReportsViewModel Reports { get; }

    [ObservableProperty] private int _selectedTab;

    partial void OnSelectedTabChanged(int value) => _ = LoadAsync();

    public override Task LoadAsync() => SelectedTab switch
    {
        AccountsTab => Payments.LoadAsync(),
        LoyaltyTab => Rules.LoadAsync(),
        GiftCardsTab => GiftCards.LoadAsync(),
        ReportsTab => Reports.LoadAsync(),
        _ => RunAsync(ReadAsync, StatusMessage),
    };

    // ------------------------------------------------------------------ the list

    public IReadOnlyList<Choice<CustomerFilter>> Filters { get; } =
    [
        new(CustomerFilter.All, "All customers"),
        new(CustomerFilter.Members, "Members"),
        new(CustomerFilter.Vip, "VIP"),
        new(CustomerFilter.Wholesale, "Wholesale"),
        new(CustomerFilter.Staff, "Staff"),
        new(CustomerFilter.Owing, "Who owe money"),
        new(CustomerFilter.OverLimit, "Over their credit limit"),
        new(CustomerFilter.SwitchedOff, "Switched off"),
    ];

    public ObservableCollection<CustomerListRow> Items { get; } = [];

    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private Choice<CustomerFilter> _filter;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private CustomerListRow? _selected;

    partial void OnFilterChanged(Choice<CustomerFilter> value) => _ = RunAsync(ReadAsync);

    partial void OnSelectedChanged(CustomerListRow? value)
    {
        if (!_loading && !IsEditing && value is not null && value.Item.Id != Profile?.Id)
        {
            _ = RunAsync(() => ReadProfileAsync(value.Item.Id));
        }
    }

    private async Task ReadAsync()
    {
        var items = await _customers.GetListAsync(Search, Filter.Value);
        var wanted = Profile?.Id ?? Selected?.Item.Id;
        _loading = true;
        Fill(Items, items.Select(i => new CustomerListRow(i)));
        Selected = Items.FirstOrDefault(i => i.Item.Id == wanted);
        _loading = false;
        Summary = $"{items.Count} {(items.Count == 1 ? "customer" : "customers")}"
            + (items.Where(i => i.Balance > 0).Sum(i => i.Balance) is > 0 and var owed ? $" · {Amounts.Format(owed)} owed to the shop" : string.Empty);
        if (IsEditing)
        {
            return;
        }

        if (Selected is { } row)
        {
            await ReadProfileAsync(row.Item.Id);
        }
        else
        {
            Profile = null;
        }
    }

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    // ------------------------------------------------------------------ the profile

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfile), nameof(ShowsEmpty), nameof(Heading), nameof(ContactText), nameof(NotesText), nameof(BalanceText), nameof(CreditText), nameof(PointsText),
        nameof(PointsHint), nameof(SpentText), nameof(SpentHint), nameof(LevelText), nameof(LevelHint), nameof(CanRemind), nameof(ReminderText), nameof(SwitchText), nameof(ShowsAdjust))]
    private CustomerProfile? _profile;

    public bool HasProfile => Profile is not null && !IsEditing;
    public bool ShowsEmpty => Profile is null && !IsEditing;
    public string Heading => Profile?.Details.Name ?? string.Empty;

    public string ContactText => Profile is not { } p
        ? string.Empty
        : string.Join(" · ", new[]
        {
            p.Code, p.Details.Phone, p.Details.WhatsAppNumber is { } w && w != p.Details.Phone ? "WhatsApp " + w : null, p.Details.Email, p.Details.Address,
            (p.Details.PreferredSize ?? p.UsualSize) is { } size ? "wears size " + size : null, p.IsActive ? null : "switched off",
        }.Where(t => !string.IsNullOrWhiteSpace(t)));

    public string? NotesText => Profile?.Details.Notes;
    public string BalanceText => Profile is null ? string.Empty : CustomerAccountsViewModel.BalanceOf(Profile.Balance);

    public string CreditText => Profile switch
    {
        null => string.Empty,
        { Details.CreditLimit: > 0 } p => $"limit {Amounts.Format(p.Details.CreditLimit)}, {Amounts.Format(p.AvailableCredit)} left",
        _ => "may not buy on credit",
    };

    public string PointsText => Profile?.Points.ToString("#,##0", CultureInfo.InvariantCulture) ?? string.Empty;

    public string PointsHint => Profile switch
    {
        null => string.Empty,
        { Details.MembershipNumber: null } => "not a member",
        { } p => $"worth {Amounts.Format(p.PointsValue)}" + (p.PointsExpiringSoon > 0 ? $", {p.PointsExpiringSoon} expire within a month" : string.Empty),
    };

    public string SpentText => Profile is null ? string.Empty : Amounts.Format(Profile.NetSpent);

    public string SpentHint => Profile is not { } p
        ? string.Empty
        : $"{p.PurchaseCount} {(p.PurchaseCount == 1 ? "purchase" : "purchases")}" + (p.Returned > 0 ? $", returned {Amounts.Format(p.Returned)}" : string.Empty);

    public string LevelText => Profile is not { } p
        ? string.Empty
        : string.Join(" · ", new[] { CategoryText(p.Details.Category), p.Benefit.Level ?? (p.Details.MembershipNumber is null ? null : "Member") }.OfType<string>()) is { Length: > 0 } text ? text : "Regular";

    public string LevelHint => Profile is not { } p
        ? string.Empty
        : string.Join(" · ", new[]
        {
            p.Details.MembershipNumber, p.MemberSince is { } since ? $"since {since.ToString("MMM yyyy", CultureInfo.InvariantCulture)}" : null,
            p.Benefit.DiscountName is { } discount ? discount + " off" : null, p.NextLevel,
        }.OfType<string>());

    public bool CanRemind => CanManage && Profile is { Balance: > 0 };

    public string ReminderText => Profile switch
    {
        { Details.AllowsMessages: false } => "The customer has not agreed to receive messages.",
        { LastReminderAtUtc: { } at } => $"Last reminder opened {_timeZone.Format(at, "dd-MMM-yyyy")}.",
        _ => "Opens WhatsApp with a polite message. You press Send there.",
    };

    public string SwitchText => Profile?.IsActive == false ? "Switch on again" : "Switch off";
    public bool ShowsAdjust => CanAdjust && Profile?.Details.MembershipNumber is not null;

    public ObservableCollection<CustomerPurchaseRow> Purchases { get; } = [];
    public ObservableCollection<CustomerReturnRow> Returns { get; } = [];
    public ObservableCollection<FavouriteRow> Favourites { get; } = [];
    public ObservableCollection<PointsRow> Points { get; } = [];
    public ObservableCollection<CustomerStatementRow> Statement { get; } = [];

    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;

    private async Task ReadProfileAsync(Guid id)
    {
        var profile = await _customers.GetProfileAsync(id);
        var points = await _loyalty.GetHistoryAsync(id);
        var statement = await StatementAsync(id);
        Profile = profile;
        Fill(Purchases, profile.Purchases.Select(p => new CustomerPurchaseRow(p, _timeZone.Format(p.AtUtc, "dd-MMM-yyyy"))));
        Fill(Returns, profile.Returns.Select(r => new CustomerReturnRow(r, _timeZone.Format(r.AtUtc, "dd-MMM-yyyy"))));
        Fill(Favourites, profile.Favourites.Select(f => new FavouriteRow(f)));
        Fill(Points, points.Select(p => new PointsRow(p, _timeZone.Format(p.AtUtc, "dd-MMM-yyyy"))));
        ShowStatement(statement);
    }

    private Task<CustomerStatement> StatementAsync(Guid id) => From is { } from && To is { } to
        ? _accounts.GetStatementAsync(id, DateOnly.FromDateTime(from), DateOnly.FromDateTime(to))
        : throw new AppValidationException("Choose both dates of the statement.");

    private void ShowStatement(CustomerStatement statement)
    {
        IEnumerable<CustomerStatementLine> before = statement.BroughtForward == 0
            ? []
            : [new CustomerStatementLine(statement.From, "Balance before", null, string.Empty, 0m, statement.BroughtForward, null)];
        Fill(Statement, before.Concat(statement.Lines).Select(l => new CustomerStatementRow(l)));
    }

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> rows)
    {
        target.Clear();
        foreach (var row in rows)
        {
            target.Add(row);
        }
    }

    [RelayCommand]
    private Task ShowStatementAsync() => Profile is { } p ? RunAsync(async () => ShowStatement(await StatementAsync(p.Id))) : Task.CompletedTask;

    internal async Task<FlowDocument> StatementDocumentAsync() =>
        _documents.Statement(await StatementAsync((Profile ?? throw new AppValidationException("Choose a customer.")).Id), await _business.GetAsync());

    [RelayCommand]
    private async Task PrintStatementAsync()
    {
        CustomerStatement? statement = null;
        BusinessProfileDto? business = null;
        if (Profile is { } p && await RunAsync(async () =>
            {
                statement = await StatementAsync(p.Id);
                business = await _business.GetAsync();
            }))
        {
            _dialogs.ShowPrintPreview(PrintPreview.Of($"Statement {Heading}", () => _documents.Statement(statement!, business)));
        }
    }

    [RelayCommand]
    private async Task SaveStatementAsync()
    {
        byte[]? pdf = null;
        var name = string.Concat($"Statement {Heading} {To:yyyy-MM-dd}.pdf".Split(Path.GetInvalidFileNameChars()));
        if (await RunAsync(async () => pdf = PdfFiles.Document(await StatementDocumentAsync())) && _dialogs.PickPdfToSave("Save the statement", name) is { } path)
        {
            await RunAsync(() => File.WriteAllBytesAsync(path, pdf!), $"Saved to {path}");
        }
    }

    /// <summary>Opens the Payments tab with this customer chosen.</summary>
    [RelayCommand]
    private void ReceivePayment()
    {
        if (Profile is { } p)
        {
            Payments.ShowCustomer(p.Id, p.Code);
            SelectedTab = AccountsTab;
        }
    }

    [RelayCommand]
    private async Task RemindAsync()
    {
        if (Profile is not { } p)
        {
            return;
        }

        PreparedMessage? message = null;
        if (!await RunAsync(async () =>
            {
                message = await _customers.PrepareReminderAsync(p.Id);
                if (message.Number is null)
                {
                    throw new AppValidationException("The customer has no mobile number that WhatsApp can use. Add it with all its digits first.");
                }
            }) || !_dialogs.Confirm($"Remind {message!.CustomerName}?", message.Text, "Open WhatsApp", "Not now"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            DialogService.OpenUrl(PhoneNumbers.WhatsAppLink(message!.Number!, message.Text));
            await _customers.RecordReminderAsync(p.Id);
            await ReadProfileAsync(p.Id);
        }, "WhatsApp is opening with the message. Press Send there.");
    }

    [RelayCommand]
    private async Task SwitchAsync()
    {
        if (Profile is not { } p || (p.IsActive && !_dialogs.Confirm($"Switch off {Heading}?",
                "The customer no longer appears at the till. The history and what they owe stay, and you can switch them on again.", "Switch off", "Keep")))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _customers.SetActiveAsync(p.Id, !p.IsActive);
            Profile = null;
            await ReadAsync();
        }, p.IsActive ? $"{p.Details.Name} was switched off." : $"{p.Details.Name} was switched on again.");
    }

    // ------------------------------------------------------------------ correcting points

    [ObservableProperty] private string _adjustText = string.Empty;
    [ObservableProperty] private string _adjustReason = string.Empty;

    [RelayCommand]
    private async Task AdjustPointsAsync()
    {
        if (Profile is not { } p)
        {
            return;
        }

        if (!int.TryParse(AdjustText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var points))
        {
            ErrorMessage = "Type how many points to add, or with a minus sign how many to take off (for example 50 or -50).";
            return;
        }

        await RunAsync(async () =>
        {
            await _loyalty.AdjustAsync(p.Id, points, AdjustReason, _adjustKey);
            _adjustKey = Guid.CreateVersion7();
            (AdjustText, AdjustReason) = (string.Empty, string.Empty);
            await ReadAsync();
        }, "The points were corrected.");
    }

    // ------------------------------------------------------------------ the form

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfile), nameof(ShowsEmpty), nameof(HasUnsavedChanges))]
    private bool _isEditing;

    public bool IsNew => _original?.Id is null;
    public bool ShowsOpeningBalance => IsNew && CanSetBalance;
    public string FormTitle => IsNew ? "New customer" : $"Change {_original?.Name}";

    public IReadOnlyList<Choice<CustomerCategory>> Categories { get; } =
        [new(CustomerCategory.Regular, "Regular"), new(CustomerCategory.Vip, "VIP"), new(CustomerCategory.Wholesale, "Wholesale"), new(CustomerCategory.Staff, "Staff")];

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _phone = string.Empty;
    [ObservableProperty] private string _whatsApp = string.Empty;
    [ObservableProperty] private string _email = string.Empty;
    [ObservableProperty] private string _address = string.Empty;
    [ObservableProperty] private string _size = string.Empty;
    [ObservableProperty] private bool _isMember;
    [ObservableProperty] private string _membershipNumber = string.Empty;
    [ObservableProperty] private Choice<CustomerCategory> _category;
    [ObservableProperty] private string _limitText = string.Empty;
    [ObservableProperty] private string _openingText = string.Empty;
    [ObservableProperty] private bool _openingInHand;
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private bool _allowsMessages;

    [RelayCommand]
    private void New() => Edit(new SaveCustomerRequest(null, string.Empty, null));

    [RelayCommand]
    private void Change()
    {
        if (Profile is { } p)
        {
            Edit(p.Details);
        }
    }

    private void Edit(SaveCustomerRequest details)
    {
        _original = details;
        (Name, Phone, WhatsApp) = (details.Name ?? string.Empty, details.Phone ?? string.Empty, details.WhatsAppNumber ?? string.Empty);
        (Email, Address, Size) = (details.Email ?? string.Empty, details.Address ?? string.Empty, details.PreferredSize ?? string.Empty);
        (IsMember, MembershipNumber, Category) = (details.IsMember, details.MembershipNumber ?? string.Empty, Categories.First(c => c.Value == details.Category));
        LimitText = details.CreditLimit == 0 ? string.Empty : details.CreditLimit.ToString("0.##", CultureInfo.InvariantCulture);
        (OpeningText, OpeningInHand, Notes, AllowsMessages) = (string.Empty, false, details.Notes ?? string.Empty, details.AllowsMessages);
        (ErrorMessage, StatusMessage) = (null, null);
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(FormTitle));
        OnPropertyChanged(nameof(ShowsOpeningBalance));
        IsEditing = true;
    }

    private static decimal Amount(string text, string what) =>
        text.Trim().Length == 0 ? 0m : TillMath.Amount(text) ?? throw new AppValidationException($"Type the {what} as an amount in rupees, or leave it empty.");

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        var opening = Amount(OpeningText, "balance from before");
        var id = await _customers.SaveAsync(new SaveCustomerRequest(_original?.Id, Name, Phone, WhatsApp, Email, Address, Size, IsMember, MembershipNumber, Category.Value,
            Amount(LimitText, "credit limit"), Notes, AllowsMessages, OpeningInHand ? -opening : opening));
        if (IsNew)
        {
            Search = string.Empty; // so the new customer is in the list
        }

        IsEditing = false;
        await ReadProfileAsync(id);
        await ReadAsync();
    }, $"{Name.Trim()} was saved.");

    [RelayCommand]
    private void Cancel()
    {
        IsEditing = false;
        ErrorMessage = null;
    }
}

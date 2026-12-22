using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public enum ExpensePeriod
{
    Today = 0,
    ThisMonth = 1,
    LastMonth = 2,
    ThisYear = 3,
    Custom = 4,
}

/// <summary>One line of the expense list.</summary>
public sealed record ExpenseRow(ExpenseItem Item)
{
    public string DateText => Item.Date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
    public string NumberText => Item.Number ?? "—";
    public string AmountText => (Item.State == ExpenseState.Reversal ? "− " : string.Empty) + TillMath.Rs(Item.Amount);

    public string StateText => Item.State switch
    {
        ExpenseState.Paid => Item.PaidBy,
        ExpenseState.Unpaid when Item.DueDate is { } due => $"Not paid · pay by {due.ToString("dd-MMM", CultureInfo.InvariantCulture)}",
        _ => ExpenseText.Of(Item.State),
    };

    public string ReceiptText => Item.HasReceipt ? "Yes" : string.Empty;
}

/// <summary>A regular expense that is due, waiting to be entered or skipped.</summary>
public sealed record DueExpenseRow(RecurringExpenseItem Item)
{
    public string Text => $"{Item.Description} · {TillMath.Rs(Item.Amount)}";
    public string WhenText => (Item.IsDue ? "Due " : "Due soon, ") + Item.NextDueDate.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
}

public sealed record ExpenseHistoryRow(string When, string Text, string By);

public sealed record ExpenseFact(string Label, string Value);

/// <summary>
/// The Expenses page. On the first tab the form is always ready: amount, what for, how paid, Save. The list shows what
/// was entered; choosing a line opens the voucher to print, pay, approve or reverse it. The other tabs hold the reports,
/// the monthly budget, the owner's money (which is never an expense) and the set-up. <see cref="IExpenseService"/> checks
/// every rule and permission again.
/// </summary>
public sealed partial class ExpensesViewModel : PageViewModel
{
    /// <summary>Asked by the dashboard's Quick Add Expense button: open the page with an empty form.</summary>
    public const string AddAction = "add";

    /// <summary>Opens the page on the owner's capital and drawings.</summary>
    public const string OwnerMoneyAction = "owner-money";

    private readonly IExpenseService _expenses;
    private readonly IExpenseSetupService _setup;
    private readonly IBusinessProfileService _business;
    private readonly PurchaseDocuments _documents;
    private readonly CurrentSession _session;
    private readonly DialogService _dialogs;
    private readonly ShellNavigator _navigator;
    private readonly DisplayTimeZone _timeZone;
    private readonly TimeProvider _timeProvider;
    private bool _loadingList;

    public ExpensesViewModel(IExpenseService expenses, IExpenseSetupService setup, IBusinessProfileService business, PurchaseDocuments documents, CurrentSession session,
        DialogService dialogs, ShellNavigator navigator, DisplayTimeZone timeZone, TimeProvider timeProvider, ExpenseReportsViewModel reports, ExpenseBudgetViewModel budget,
        OwnerMoneyViewModel ownerMoney, ExpenseSetupViewModel setupTab)
    {
        _expenses = expenses;
        _setup = setup;
        _business = business;
        _documents = documents;
        _session = session;
        _dialogs = dialogs;
        _navigator = navigator;
        _timeZone = timeZone;
        _timeProvider = timeProvider;
        Reports = reports;
        Budget = budget;
        OwnerMoney = ownerMoney;
        Setup = setupTab;
        _selectedPeriod = Periods[1];
        _selectedFilter = Filters[0];
        (_fromDate, _toDate) = (new DateTime(Today.Year, Today.Month, 1), Today);
        _expenseDate = Today;
        _payDate = Today;
    }

    public override string Title => "Expenses";
    public override string Subtitle => "What it costs to run the shop. Stock you buy belongs on Purchases, not here.";

    public override bool HasUnsavedChanges => AmountText.Length > 0 || Budget.HasUnsavedChanges || Setup.HasUnsavedChanges || OwnerMoney.HasUnsavedChanges;

    public ExpenseReportsViewModel Reports { get; }
    public ExpenseBudgetViewModel Budget { get; }
    public OwnerMoneyViewModel OwnerMoney { get; }
    public ExpenseSetupViewModel Setup { get; }

    private DateTime Today => _timeZone.ToLocal(_timeProvider.GetUtcNow().UtcDateTime).Date;

    public bool CanCreate => _session.HasPermission(Permissions.AccountsCreateExpense);
    public bool CanApproveExpenses => _session.HasPermission(Permissions.AccountsApproveExpense);
    public bool CanViewAll => _session.HasPermission(Permissions.AccountsViewExpenses);
    public bool CanManage => _session.HasPermission(Permissions.AccountsManageExpenses);
    public bool CanUseOwnerMoney => _session.HasPermission(Permissions.AccountsOwnerMoney);
    public bool CanOpenPurchases => NavigationCatalog.CanOpen(ModuleKeys.Purchases, _session.HasPermission);
    public bool CanOpenSuppliers => NavigationCatalog.CanOpen(ModuleKeys.Suppliers, _session.HasPermission);
    public string ListScopeText => CanViewAll || CanApproveExpenses ? string.Empty : "You see the expenses you entered yourself.";

    /// <summary>0 expenses, 1 reports, 2 budget, 3 owner's money, 4 set-up.</summary>
    [ObservableProperty] private int _selectedTab;

    partial void OnSelectedTabChanged(int value) => _ = LoadTabAsync(value);

    private Task LoadTabAsync(int tab) => tab switch
    {
        1 => Reports.LoadAsync(),
        2 => Budget.LoadAsync(),
        3 => OwnerMoney.LoadAsync(),
        4 => Setup.LoadAsync(),
        _ => LoadExpensesAsync(StatusMessage),
    };

    // ------------------------------------------------------------------ figures at the top

    [ObservableProperty] private string _todayText = "—";
    [ObservableProperty] private string _monthText = "—";
    [ObservableProperty] private string _unpaidText = "—";
    [ObservableProperty] private string _unpaidDetail = "Nothing to pay";
    [ObservableProperty] private string _waitingText = "—";

    public ObservableCollection<DueExpenseRow> DueExpenses { get; } = [];

    private void ShowGlance(ExpenseGlance glance)
    {
        TodayText = TillMath.Rs(glance.Today);
        MonthText = TillMath.Rs(glance.ThisMonth);
        UnpaidText = TillMath.Rs(glance.UnpaidTotal);
        UnpaidDetail = glance.UnpaidCount switch { 0 => "Nothing to pay", 1 => "1 bill to pay", _ => $"{glance.UnpaidCount} bills to pay" };
        WaitingText = glance.WaitingCount switch { 0 => "None", 1 => "1 expense", _ => $"{glance.WaitingCount} expenses" };
    }

    [RelayCommand]
    private void ShowFilter(string filter) => SelectedFilter = Filters.First(f => f.Value.ToString() == filter);

    // ------------------------------------------------------------------ the list

    public IReadOnlyList<Choice<ExpensePeriod>> Periods { get; } =
    [
        new(ExpensePeriod.Today, "Today"),
        new(ExpensePeriod.ThisMonth, "This month"),
        new(ExpensePeriod.LastMonth, "Last month"),
        new(ExpensePeriod.ThisYear, "This year"),
        new(ExpensePeriod.Custom, "Choose dates"),
    ];

    public IReadOnlyList<Choice<ExpenseFilter>> Filters { get; } =
    [
        new(ExpenseFilter.All, "All expenses"),
        new(ExpenseFilter.Cash, "Paid in cash"),
        new(ExpenseFilter.Bank, "Paid by bank or wallet"),
        new(ExpenseFilter.Unpaid, "Not paid yet"),
        new(ExpenseFilter.Waiting, "Waiting for approval"),
        new(ExpenseFilter.Reversed, "Reversed"),
        new(ExpenseFilter.NotApproved, "Not approved"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomPeriod))]
    private Choice<ExpensePeriod> _selectedPeriod;

    [ObservableProperty] private Choice<ExpenseFilter> _selectedFilter;
    [ObservableProperty] private Choice<Guid?>? _selectedCategoryFilter;
    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private DateTime? _toDate;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _listSummary = string.Empty;
    [ObservableProperty] private string? _hiddenNote;
    [ObservableProperty] private bool _isListEmpty;

    public bool IsCustomPeriod => SelectedPeriod.Value == ExpensePeriod.Custom;
    public ObservableCollection<Choice<Guid?>> CategoryFilters { get; } = [];
    public ObservableCollection<ExpenseRow> Items { get; } = [];

    [ObservableProperty] private ExpenseRow? _selectedItem;

    partial void OnSelectedPeriodChanged(Choice<ExpensePeriod> value)
    {
        if (value.Value != ExpensePeriod.Custom)
        {
            _ = ReloadListAsync();
        }
    }

    partial void OnSelectedFilterChanged(Choice<ExpenseFilter> value) => _ = ReloadListAsync();

    partial void OnSelectedCategoryFilterChanged(Choice<Guid?>? value)
    {
        if (value is not null)
        {
            _ = ReloadListAsync();
        }
    }

    partial void OnSelectedItemChanged(ExpenseRow? value)
    {
        if (value is not null && !_loadingList)
        {
            _ = OpenDetailsAsync(value.Item.Id);
        }
    }

    private (DateOnly From, DateOnly To) Period()
    {
        var today = DateOnly.FromDateTime(Today);
        var month = new DateOnly(today.Year, today.Month, 1);
        return SelectedPeriod.Value switch
        {
            ExpensePeriod.Today => (today, today),
            ExpensePeriod.ThisMonth => (month, month.AddMonths(1).AddDays(-1)),
            ExpensePeriod.LastMonth => (month.AddMonths(-1), month.AddDays(-1)),
            ExpensePeriod.ThisYear => (new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31)),
            _ => (DateOnly.FromDateTime(FromDate ?? Today), DateOnly.FromDateTime(ToDate ?? Today)),
        };
    }

    [RelayCommand]
    private Task SearchAsync() => ReloadListAsync();

    private Task ReloadListAsync() => _loadingList ? Task.CompletedTask : RunAsync(LoadListAsync, StatusMessage);

    private async Task LoadListAsync()
    {
        var (from, to) = Period();
        if (to < from)
        {
            throw new AppValidationException("The end date must be on or after the start date.");
        }

        var list = await _expenses.GetListAsync(new ExpenseQuery(from, to, SelectedFilter.Value, SelectedCategoryFilter?.Value, SearchText));
        var selected = Details?.Item.Id;
        _loadingList = true;
        try
        {
            Items.Clear();
            foreach (var item in list.Items)
            {
                Items.Add(new ExpenseRow(item));
            }

            SelectedItem = Items.FirstOrDefault(r => r.Item.Id == selected);
        }
        finally
        {
            _loadingList = false;
        }

        IsListEmpty = Items.Count == 0;
        HiddenNote = list.HiddenNote;
        ListSummary = $"{Items.Count} {(Items.Count == 1 ? "entry" : "entries")} · total {TillMath.Rs(list.Total)}"
            + (list.TillExpenses != 0 ? $" · plus {TillMath.Rs(list.TillExpenses)} paid out on Cash and Shifts" : string.Empty);
    }

    // ------------------------------------------------------------------ loading

    public override async Task LoadAsync()
    {
        OnPropertyChanged(nameof(CanCreate));
        switch (_navigator.TakeAction(ModuleKeys.Expenses))
        {
            case AddAction:
                SelectedTab = 0;
                ShowForm();
                break;
            case OwnerMoneyAction when CanUseOwnerMoney:
                SelectedTab = 3;
                break;
        }

        if (SelectedTab != 0)
        {
            await LoadTabAsync(SelectedTab);
            return;
        }

        await LoadExpensesAsync(StatusMessage);
    }

    private Task<bool> LoadExpensesAsync(string? message) => RunAsync(async () =>
    {
        ShowDesk(await _expenses.GetDeskAsync());
        ShowGlance(await _expenses.GetGlanceAsync());
        DueExpenses.Clear();
        if (CanCreate)
        {
            foreach (var due in await _setup.GetDueAsync())
            {
                DueExpenses.Add(new DueExpenseRow(due));
            }
        }

        await LoadListAsync();
    }, message);

    private void ShowDesk(ExpenseDesk desk)
    {
        Desk = desk;
        _loadingList = true;
        try
        {
            var chosen = SelectedCategoryFilter?.Value;
            CategoryFilters.Clear();
            CategoryFilters.Add(new(null, "Every category"));
            foreach (var category in desk.Categories)
            {
                CategoryFilters.Add(new(category.Id, category.Name));
            }

            SelectedCategoryFilter = CategoryFilters.FirstOrDefault(c => c.Value == chosen) ?? CategoryFilters[0];
        }
        finally
        {
            _loadingList = false;
        }

        ApplyDeskToForm(desk);
    }

    public override void OnNavigatedFrom() => ManagerPassword = string.Empty;

    [RelayCommand]
    private void OpenModule(string key) => _navigator.NavigateTo(key);

    [RelayCommand]
    private void OpenOwnerMoney() => SelectedTab = 3;

    private static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>Base of the tabs of the Accounts page: today's date in the shop, and reading dates and amounts typed by the user.</summary>
public abstract class AccountsTabViewModel : ViewModelBase
{
    protected AccountsTabViewModel(DisplayTimeZone timeZone, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(timeProvider);
        Today = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).Date;
    }

    protected DateTime Today { get; }

    public virtual bool HasUnsavedChanges => false;

    /// <summary>Reads the tab's data. Must keep what is being typed.</summary>
    protected abstract Task ReadAsync();

    /// <summary>Loads the tab, keeping the message of what was just done.</summary>
    public Task LoadAsync() => RunAsync(ReadAsync, StatusMessage);

    protected static DateOnly DayOf(DateTime? date) =>
        date is { } chosen ? DateOnly.FromDateTime(chosen) : throw new AppValidationException("Choose the date.");

    protected static decimal AmountOf(string? text) =>
        TillMath.Amount(text) is { } amount && amount > 0 ? amount : throw new AppValidationException("Type the amount in rupees, for example 5000.");
}

/// <summary>
/// The Accounts page. The first tab answers the owner's questions (what did I earn, what do I have, what do I owe); the
/// others are the accountant's tools. Each service checks its permissions again, so a hidden tab is only a convenience.
/// </summary>
public sealed partial class AccountsViewModel : PageViewModel
{
    public const int ReportsTab = 0;
    public const int BooksTab = 1;
    public const int VouchersTab = 2;
    public const int CustomersTab = 3;
    public const int GiftCardsTab = 4;
    public const int BanksTab = 5;
    public const int ChartTab = 6;
    public const int ClosingTab = 7;

    private readonly CurrentSession _session;
    private readonly ShellNavigator _navigator;

    public AccountsViewModel(CurrentSession session, ShellNavigator navigator, FinancialReportsViewModel reports, FinancialReportsViewModel books, VouchersViewModel vouchers,
        CustomerAccountsViewModel customers, GiftCardsViewModel giftCards, BanksViewModel banks, ChartOfAccountsViewModel chart, ClosingViewModel closing)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(books);
        ArgumentNullException.ThrowIfNull(chart);
        _session = session;
        _navigator = navigator;
        (Reports, Books, Vouchers, Customers, GiftCards, Banks, Chart, Closing) = (reports, books, vouchers, customers, giftCards, banks, chart, closing);
        reports.Use(FinancialReportGroup.Reports);
        books.Use(FinancialReportGroup.Books);
        chart.LedgerRequested += (_, accountId) =>
        {
            Books.ShowLedger(accountId);
            SelectedTab = BooksTab;
        };
        _selectedTab = CanSeeFigures ? ReportsTab : CustomersTab;
    }

    public override string Title => "Accounts";
    public override string Subtitle => CanSeeFigures ? "What the shop earned, what it has and what it owes" : "Money customers owe, and gift cards";

    public override bool HasUnsavedChanges => Tabs.Any(t => t.HasUnsavedChanges);

    public FinancialReportsViewModel Reports { get; }
    public FinancialReportsViewModel Books { get; }
    public VouchersViewModel Vouchers { get; }
    public CustomerAccountsViewModel Customers { get; }
    public GiftCardsViewModel GiftCards { get; }
    public BanksViewModel Banks { get; }
    public ChartOfAccountsViewModel Chart { get; }
    public ClosingViewModel Closing { get; }

    private AccountsTabViewModel[] Tabs => [Reports, Books, Vouchers, Customers, GiftCards, Banks, Chart, Closing];

    public bool CanSeeFigures => _session.HasPermission(Permissions.AccountsViewFinancialReports) && _session.HasPermission(Permissions.AccountsViewProfit);

    /// <summary>The services let people who receive payments, or who see the figures, open these two tabs.</summary>
    public bool CanSeeCustomers => CanSeeFigures || _session.HasPermission(Permissions.AccountsReceivePayments);
    public bool CanUseOwnerMoney => _session.HasPermission(Permissions.AccountsOwnerMoney);

    [ObservableProperty] private int _selectedTab;

    partial void OnSelectedTabChanged(int value) => _ = LoadAsync();

    public override Task LoadAsync()
    {
        if (!CanSeeCustomers)
        {
            return RunAsync(() => throw new PermissionDeniedException(Permissions.AccountsViewFinancialReports));
        }

        return SelectedTab >= 0 && SelectedTab < Tabs.Length ? Tabs[SelectedTab].LoadAsync() : Task.CompletedTask;
    }

    /// <summary>The owner's capital and drawings are entered on the Expenses page.</summary>
    [RelayCommand]
    private void OpenOwnerMoney() => _navigator.NavigateTo(ModuleKeys.Expenses, ExpensesViewModel.OwnerMoneyAction);
}

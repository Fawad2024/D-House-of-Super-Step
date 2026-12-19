using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Controls;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A shortcut tile on the dashboard (only for modules the user may open).</summary>
public sealed record QuickAction(string Key, string Title, string Description, string Glyph);

/// <summary>One figure for the owner, with what it means.</summary>
public sealed record FigureCard(string Title, string Value, bool IsLoss, string Explanation);

/// <summary>The figures of today, of this month, or of this moment.</summary>
public sealed record FigureGroup(string Title, IReadOnlyList<FigureCard> Cards);

public sealed partial class DashboardViewModel(
    DashboardService dashboardService,
    BusinessProfileService businessProfileService,
    CurrentSession session,
    DisplayTimeZone timeZone,
    TimeProvider timeProvider,
    ShellNavigator navigator,
    ExpenseService expenses) : PageViewModel
{
    public override string Title => "Dashboard";
    public override string Subtitle => "Today at a glance";

    public ObservableCollection<QuickAction> QuickActions { get; } = [];
    public bool CanBackup => session.HasPermission(Permissions.BackupCreate);
    public ObservableCollection<FigureGroup> Figures { get; } = [];

    /// <summary>The Accounts page with the reports behind these figures.</summary>
    public bool CanOpenAccounts => session.HasPermission(Permissions.AccountsViewFinancialReports) && session.HasPermission(Permissions.AccountsViewProfit);
    [ObservableProperty] private bool _hasFigures;

    /// <summary>Off when the owner's figures already show the expenses, so no total appears twice.</summary>
    [ObservableProperty] private bool _showsExpenseTotals;
    public bool CanAddExpense => session.HasPermission(Permissions.AccountsCreateExpense);

    /// <summary>Expense totals are for people who may see all expenses.</summary>
    public bool ShowsExpenses => session.HasPermission(Permissions.AccountsViewExpenses);
    [ObservableProperty] private string _expensesTodayText = "—";
    [ObservableProperty] private string _expensesMonthText = "—";
    [ObservableProperty] private string _expensesDetail = string.Empty;

    [ObservableProperty] private string _greeting = string.Empty;
    [ObservableProperty] private string _todayText = string.Empty;
    [ObservableProperty] private string _lastSignInText = "First sign-in";
    [ObservableProperty] private string _businessName = string.Empty;
    [ObservableProperty] private string _branchName = string.Empty;
    [ObservableProperty] private string _businessAddress = string.Empty;
    [ObservableProperty] private string _usersText = "—";
    [ObservableProperty] private string _usersDetail = string.Empty;
    [ObservableProperty] private string _databaseSizeText = "—";
    [ObservableProperty] private string _databaseLocation = string.Empty;
    [ObservableProperty] private string _lastBackupText = "Never";
    [ObservableProperty] private string? _backupWarning;

    public override Task LoadAsync() => RunAsync(async () =>
    {
        var user = session.CurrentUser;
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var localNow = timeZone.ToLocal(nowUtc);
        var partOfDay = localNow.Hour switch { < 12 => "Good morning", < 17 => "Good afternoon", _ => "Good evening" };
        Greeting = $"{partOfDay}, {user?.DisplayName}";
        TodayText = $"{localNow:dddd, d MMMM yyyy}";

        var status = await dashboardService.GetSystemStatusAsync();
        var profile = await businessProfileService.GetAsync();
        BusinessName = profile?.BusinessName ?? "Business details not entered";
        BranchName = profile?.BranchName ?? string.Empty;
        BusinessAddress = profile?.Address ?? string.Empty;
        UsersText = status.ActiveUsers.ToString(System.Globalization.CultureInfo.CurrentCulture);
        UsersDetail = status.TotalUsers == status.ActiveUsers ? "active staff accounts" : $"active of {status.TotalUsers} staff accounts";
        DatabaseLocation = status.DatabaseLocation;
        DatabaseSizeText = status.DatabaseSizeBytes is { } bytes ? FormatSize(bytes) : "—";
        LastSignInText = user?.PreviousLoginUtc is { } previous ? timeZone.Format(previous) : "This is your first sign-in";

        if (status.LastBackupUtc is { } backup)
        {
            LastBackupText = timeZone.Format(backup);
            var age = nowUtc - backup;
            BackupWarning = age.TotalDays > StatusBarViewModel.BackupWarningDays
                ? $"The last backup is {(int)age.TotalDays} days old. Make a backup today and keep a copy on a USB drive."
                : null;
        }
        else
        {
            LastBackupText = "No backup yet";
            BackupWarning = "No backup has been made yet. Make one now and keep a copy on a USB drive, so the shop's data is safe if this computer fails.";
        }

        BuildQuickActions(user);
        ShowFigures(await dashboardService.GetOwnerFiguresAsync());
        if (ShowsExpenses)
        {
            ShowExpenses(await expenses.GetGlanceAsync());
        }
    });

    /// <summary>Each figure is there only for people who may see it; the service leaves out the others.</summary>
    private void ShowFigures(OwnerFigures f)
    {
        Figures.Clear();
        Add("Today",
            ("Sales", f.SalesToday, "After discounts and returns, without sales tax."),
            ("Gross profit", f.GrossProfitToday, "Sales less what the sold goods cost the shop."),
            ("Expenses", f.ExpensesToday, "Rent, electricity, salaries and other running costs entered for today."),
            ("Operating profit", f.OperatingProfitToday, "Gross profit less expenses."));
        Add(f.Month,
            ("Sales", f.SalesThisMonth, "After discounts and returns, without sales tax."),
            ("Gross profit", f.GrossProfitThisMonth, "Sales less what the sold goods cost the shop."),
            ("Expenses", f.ExpensesThisMonth, "Rent, electricity, salaries and other running costs entered for this month."),
            ("Net profit", f.NetProfitThisMonth, "What is left after all costs, other income and tax."));
        Add("Right now",
            ("Cash in hand", f.CashInHand, "The tills and petty cash, according to the books."),
            ("In the bank", f.BankBalance, "All bank accounts and wallets, according to the books."),
            ("Stock at cost", f.InventoryValue, "What the unsold goods cost the shop. They are not an expense until they are sold."),
            ("Owed to suppliers", f.SupplierPayable, "Bills not paid yet, less money paid ahead."),
            ("Customers owe", f.CustomerReceivable, "Sales on credit not paid yet, less money customers have in hand."));
        HasFigures = Figures.Count > 0;
        ShowsExpenseTotals = f.ExpensesToday is null;

        void Add(string title, params (string Title, decimal? Value, string Explanation)[] figures)
        {
            var cards = figures.Where(c => c.Value is not null).Select(c => new FigureCard(c.Title, TillMath.Rs(c.Value!.Value), c.Value < 0, c.Explanation)).ToList();
            if (cards.Count > 0)
            {
                Figures.Add(new FigureGroup(title, cards));
            }
        }
    }

    private void ShowExpenses(ExpenseGlance glance)
    {
        ExpensesTodayText = TillMath.Rs(glance.Today);
        ExpensesMonthText = TillMath.Rs(glance.ThisMonth);
        ExpensesDetail = string.Join(" · ", new[]
        {
            glance.WaitingCount > 0 ? $"{glance.WaitingCount} waiting for approval" : null,
            glance.UnpaidCount > 0 ? $"{glance.UnpaidCount} not paid yet ({TillMath.Rs(glance.UnpaidTotal)})" : null,
            glance.DueCount > 0 ? $"{glance.DueCount} regular {(glance.DueCount == 1 ? "expense is" : "expenses are")} due" : null,
        }.OfType<string>().DefaultIfEmpty("Nothing is waiting"));
    }

    /// <summary>Opens the Expenses page with an empty form.</summary>
    [RelayCommand]
    private void AddExpense() => navigator.NavigateTo(ModuleKeys.Expenses, ExpensesViewModel.AddAction);

    [RelayCommand]
    private void OpenModule(string key) => navigator.NavigateTo(key);

    private void BuildQuickActions(AuthenticatedUser? user)
    {
        QuickActions.Clear();
        if (user is null)
        {
            return;
        }

        foreach (var entry in NavigationCatalog.Advanced.Where(e => e.Key != ModuleKeys.Dashboard && NavigationCatalog.CanOpen(e.Key, user.HasPermission)))
        {
            QuickActions.Add(new QuickAction(entry.Key, entry.Title, entry.Description, Icons.ForModule(entry.Key)));
        }
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes / (1024d * 1024d):0.#} MB",
    };
}

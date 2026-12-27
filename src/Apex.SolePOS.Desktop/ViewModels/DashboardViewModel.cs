using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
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

/// <summary>A button that opens a page ready for a task.</summary>
public sealed record QuickAction(string Title, string Description, string Glyph, string Module, string? Action = null);

/// <summary>One figure, with what it means.</summary>
public sealed record FigureCard(string Title, string Value, bool IsLoss, string Explanation);

/// <summary>The figures of today, of this month, of the stock, or of the money.</summary>
public sealed record FigureGroup(string Title, IReadOnlyList<FigureCard> Cards);

/// <summary>Something that needs attention, with the page where it can be dealt with (null when the person may not open it).</summary>
public sealed record AlertCard(DashboardAlert Alert, string Glyph, QuickAction? Open);

/// <summary>
/// The first page. Owners and managers see the figures, charts and advice their role allows; a cashier sees the till:
/// new sale, shift, held bills, what they sold today and the stock. The services leave out what a person may not see.
/// </summary>
public sealed partial class DashboardViewModel(
    IDashboardService dashboard,
    IDashboardAnalysisService analysis,
    IBusinessProfileService businessProfile,
    CurrentSession session,
    DisplayTimeZone timeZone,
    TimeProvider timeProvider,
    ShellNavigator navigator,
    IExpenseService expenses,
    IShiftService shifts,
    ISaleService sales,
    IStockService stock) : PageViewModel
{
    private bool _showingBranches;

    public override string Title => "Dashboard";
    public override string Subtitle => IsCashierLook ? "Your till at a glance" : "The shop at a glance";

    /// <summary>The simple page for people who sell and may not see the shop's figures.</summary>
    public bool IsCashierLook { get; } = session.HasPermission(Permissions.SalesCreate) && !new[]
    {
        Permissions.DashboardSales, Permissions.DashboardGrossProfit, Permissions.DashboardNetProfit, Permissions.DashboardFinancialBalances, Permissions.DashboardPurchaseCosts,
    }.Any(session.HasPermission);

    public ObservableCollection<QuickAction> QuickActions { get; } = [];
    public ObservableCollection<FigureGroup> Figures { get; } = [];
    public ObservableCollection<AlertCard> Alerts { get; } = [];
    public ObservableCollection<Choice<Guid?>> Branches { get; } = [];

    /// <summary>The Accounts page with the reports behind these figures.</summary>
    public bool CanOpenAccounts => session.HasPermission(Permissions.AccountsViewFinancialReports) && session.HasPermission(Permissions.AccountsViewProfit);

    [ObservableProperty] private Choice<Guid?>? _branch;
    [ObservableProperty] private bool _hasNoAlerts;
    [ObservableProperty] private string _greeting = string.Empty;
    [ObservableProperty] private string _todayText = string.Empty;
    [ObservableProperty] private string _businessName = string.Empty;
    [ObservableProperty] private string _systemText = string.Empty;

    public override async Task LoadAsync()
    {
        var user = session.CurrentUser;
        var now = timeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime);
        var partOfDay = now.Hour switch { < 12 => "Good morning", < 17 => "Good afternoon", _ => "Good evening" };
        Greeting = $"{partOfDay}, {user?.DisplayName}";
        TodayText = now.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture);
        ShowQuickActions();
        if (!await RunAsync(async () => BusinessName = (await businessProfile.GetAsync())?.BusinessName ?? "Business details not entered"))
        {
            return;
        }

        if (IsCashierLook)
        {
            await LoadTillAsync();
        }
        else if (await RunAsync(async () =>
            {
                ShowBranches(await dashboard.GetBranchesAsync());
                await ShowFiguresAsync();
                ShowSystem(await dashboard.GetSystemStatusAsync(), user?.PreviousLoginUtc);
            }))
        {
            await LoadAnalysisAsync();
        }
    }

    // ------------------------------------------------------------------ branch, figures and alerts

    private void ShowBranches(IReadOnlyList<DashboardBranch> branches)
    {
        List<Choice<Guid?>> options = [.. branches.Select(b => new Choice<Guid?>(b.Id, b.Name))];
        if (options.Count != 1)
        {
            options.Insert(0, new Choice<Guid?>(null, "All branches"));
        }

        if (options.SequenceEqual(Branches))
        {
            return;
        }

        _showingBranches = true;
        var chosen = Branch?.Value;
        Branches.Clear();
        foreach (var option in options)
        {
            Branches.Add(option);
        }

        Branch = Branches.FirstOrDefault(b => b.Value == chosen) ?? Branches[0];
        _showingBranches = false;
    }

    async partial void OnBranchChanged(Choice<Guid?>? value)
    {
        if (!_showingBranches && value is not null && await RunAsync(ShowFiguresAsync))
        {
            await LoadAnalysisAsync();
        }
    }

    /// <summary>The database work runs beside the window, so the page never freezes while a large shop is added up.</summary>
    private async Task ShowFiguresAsync()
    {
        var branch = Branch?.Value;
        var seesExpenses = session.HasPermission(Permissions.AccountsViewExpenses);
        var (figures, alerts, glance, today) = await Task.Run(async () =>
            (await dashboard.GetOwnerFiguresAsync(branch), await dashboard.GetAlertsAsync(branch), seesExpenses ? await expenses.GetGlanceAsync() : null,
                SeesArticleSales ? await dashboard.GetSalesByTimeAsync(branch) : null));
        if (branch == Branch?.Value)
        {
            ShowFigures(figures);
            ShowAlerts(alerts, glance);
            ShowToday(today);
        }
    }

    /// <summary>Each figure is there only for people who may see it; the service leaves out the others.</summary>
    private void ShowFigures(OwnerFigures f)
    {
        Figures.Clear();
        Add("Today",
            Money("Sales", f.SalesToday, "After discounts and returns, without sales tax."),
            Money("Gross profit", f.GrossProfitToday, "Sales less what the sold goods cost the shop."),
            Money("Expenses", f.ExpensesToday, "Rent, electricity, salaries and other running costs entered for today."),
            Money("Operating profit", f.OperatingProfitToday, "Gross profit less expenses."),
            Pieces("Pairs sold", f.PairsSoldToday, "Pairs sold today, less pairs brought back today. Bags, socks and other goods are not counted."));
        Add(f.Month,
            Money("Sales", f.SalesThisMonth, "After discounts and returns, without sales tax."),
            Money("Gross profit", f.GrossProfitThisMonth, "Sales less what the sold goods cost the shop."),
            Money("Expenses", f.ExpensesThisMonth, "Rent, electricity, salaries and other running costs entered for this month."),
            Money("Net profit", f.NetProfitThisMonth, "What is left after all costs, other income and tax."));
        Add("Stock now",
            Pieces("Pairs available", f.AvailablePairs, "Pairs that can be sold now. Reserved and damaged pairs are not counted."),
            Money("Stock value", f.InventoryValue, "What the unsold goods cost the shop. They are not an expense until they are sold."),
            Pieces("Low-stock articles", f.LowStockArticles, "Articles with at least one size that is nearly finished."),
            Pieces("Sizes out of stock", f.OutOfStockVariants, "Sizes and colours of active articles that are finished."));
        Add("Money now",
            Money("Cash in hand", f.CashInHand, "The tills and petty cash, according to the books."),
            Money("Bank balance", f.BankBalance, "All bank accounts and wallets, according to the books."),
            Money("Owed to suppliers", f.SupplierPayable, "Bills not paid yet, less money paid ahead."),
            Money("Customers owe", f.CustomerReceivable, "Sales on credit not paid yet, less money customers have in hand."));

        static FigureCard? Money(string title, decimal? value, string explanation) => value is { } v ? new FigureCard(title, TillMath.Rs(v), v < 0, explanation) : null;

        static FigureCard? Pieces(string title, int? value, string explanation) =>
            value is { } v ? new FigureCard(title, v.ToString("N0", CultureInfo.InvariantCulture), false, explanation) : null;

        void Add(string title, params FigureCard?[] figures)
        {
            List<FigureCard> cards = [.. figures.OfType<FigureCard>()];
            if (cards.Count > 0)
            {
                Figures.Add(new FigureGroup(title, cards));
            }
        }
    }

    private void ShowAlerts(IReadOnlyList<DashboardAlert> alerts, ExpenseGlance? glance)
    {
        List<DashboardAlert> all = [.. alerts];
        if (glance is not null)
        {
            var waiting = new[]
            {
                glance.WaitingCount > 0 ? $"{glance.WaitingCount} waiting for approval" : null,
                glance.UnpaidCount > 0 ? $"{glance.UnpaidCount} not paid yet ({TillMath.Rs(glance.UnpaidTotal)})" : null,
                glance.DueCount > 0 ? $"{glance.DueCount} regular {(glance.DueCount == 1 ? "expense is" : "expenses are")} due" : null,
            }.OfType<string>().ToList();
            if (waiting.Count > 0)
            {
                all.Add(new DashboardAlert(DashboardAlertKind.ExpensesWaiting, false, "Expenses to look at", string.Join(" · ", waiting) + ".", ModuleKeys.Expenses));
            }
        }

        Alerts.Clear();
        foreach (var alert in all.OrderByDescending(a => a.IsUrgent))
        {
            (string Glyph, string Button, string? Action) look = alert.Kind switch
            {
                DashboardAlertKind.BackupFailed or DashboardAlertKind.BackupMissing => (Icons.Save, "Back up now", BackupViewModel.NowAction),
                DashboardAlertKind.CashDifference => (Icons.Calculator, "Open cash", null),
                DashboardAlertKind.SupplierPaymentDue => (Icons.Payment, "Open suppliers", null),
                DashboardAlertKind.CustomerOverdue => (Icons.People, "Open customers", null),
                DashboardAlertKind.OutOfStock => (Icons.Package, "See the sizes", StockViewModel.AlertsAction + StockAlertKind.OutOfStock),
                DashboardAlertKind.LowStock => (Icons.Package, "See the sizes", StockViewModel.AlertsAction + StockAlertKind.LowStock),
                DashboardAlertKind.SlowMoving => (Icons.Clock, "See the articles", StockViewModel.AlertsAction + StockAlertKind.SlowMoving),
                _ => (Icons.List, "Open expenses", null),
            };
            Alerts.Add(new AlertCard(alert, look.Glyph, CanOpen(alert.Module) ? new QuickAction(look.Button, alert.Title, look.Glyph, alert.Module, look.Action) : null));
        }

        HasNoAlerts = Alerts.Count == 0;
    }

    private void ShowSystem(SystemStatus status, DateTime? previousSignIn) => SystemText = string.Join("   ·   ",
        $"Last backup: {(status.LastBackupUtc is { } backup ? timeZone.Format(backup) : "none yet")}" +
        (status.Backup is { LastAttemptFailed: true } ? " (the latest attempt failed)" : string.Empty),
        status.Backup?.NextAutomaticUtc is { } next
            ? $"Next automatic backup: {(next <= timeProvider.GetUtcNow().UtcDateTime ? "due now" : timeZone.Format(next))}" +
              (status.Backup.Settings is { Copies.Count: > 0 } s ? $" (+{s.Copies.Count} cop{(s.Copies.Count == 1 ? "y" : "ies")})" : string.Empty)
            : "Automatic backups: off",
        $"Your previous sign-in: {(previousSignIn is { } previous ? timeZone.Format(previous) : "this is your first")}",
        $"{status.ActiveUsers} active staff {(status.ActiveUsers == 1 ? "account" : "accounts")}",
        $"Shop data: {(status.DatabaseSizeBytes is { } bytes ? FormatSize(bytes) : "—")}");

    // ------------------------------------------------------------------ actions

    [RelayCommand]
    private void Open(QuickAction? action)
    {
        if (action is not null)
        {
            navigator.NavigateTo(action.Module, action.Action);
        }
    }

    [RelayCommand]
    private void OpenModule(string key) => navigator.NavigateTo(key);

    private bool CanOpen(string module) => NavigationCatalog.CanOpen(module, session.HasPermission);

    private void ShowQuickActions()
    {
        (QuickAction Action, string? Permission)[] all =
        [
            (new("New Sale", "Open the till", Icons.Cart, ModuleKeys.PointOfSale), null),
            (new("Add Product", "Register a new article", Icons.Tag, ModuleKeys.Products, ProductsViewModel.AddAction), Permissions.InventoryAddProduct),
            (new("Add Purchase", "Enter stock bought from a supplier", Icons.Shop, ModuleKeys.Purchases, PurchasesViewModel.AddAction), Permissions.PurchasingCreate),
            (new("Add Expense", "Enter rent, electricity, tea or any other shop cost", Icons.Calculator, ModuleKeys.Expenses, ExpensesViewModel.AddAction), Permissions.AccountsCreateExpense),
            (new("Stock Search", "Find an article and its sizes", Icons.Search, ModuleKeys.Inventory, StockViewModel.SearchAction), null),
            (new("Return or Exchange", "Take back or exchange sold items", Icons.Return, ModuleKeys.Returns), null),
            (new("Daily Report", "Today's shifts, payments and cash", Icons.Report, ModuleKeys.Cash, CashViewModel.TodayReportAction), Permissions.SalesCashReports),
            (new("Backup Now", "Save a checked copy of the shop's data", Icons.Save, ModuleKeys.Backup, BackupViewModel.NowAction), null),
        ];
        QuickActions.Clear();
        foreach (var (action, permission) in all)
        {
            if (CanOpen(action.Module) && (permission is null || session.HasPermission(permission)))
            {
                QuickActions.Add(action);
            }
        }
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes / (1024d * 1024d):0.#} MB",
    };
}

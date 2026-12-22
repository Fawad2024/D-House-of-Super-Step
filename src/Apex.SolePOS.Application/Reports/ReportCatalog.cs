using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.Application.Reports;

public enum ReportCategory
{
    Sales = 0,
    Inventory = 1,
    Purchases = 2,
    Customers = 3,
    Expenses = 4,
    Financial = 5,
    Administration = 6,
}

/// <summary>Which dates a report asks for.</summary>
public enum ReportPeriod
{
    /// <summary>A first and a last day.</summary>
    Range = 0,

    /// <summary>One day: how things stood at its end.</summary>
    AsOf = 1,

    /// <summary>No dates: how things are now.</summary>
    Now = 2,

    /// <summary>The calendar month of the chosen day.</summary>
    Month = 3,

    /// <summary>The calendar year of the chosen day.</summary>
    Year = 4,

    /// <summary>The financial year that includes the chosen day.</summary>
    FinancialYear = 5,
}

/// <summary>The filters a report understands besides its dates and the search box (which every report has).</summary>
[Flags]
public enum ReportFilters
{
    None = 0,
    Article = 1,
    Category = 2,
    Branch = 4,

    /// <summary>One customer (needed, or optional with <see cref="ChoiceOptional"/>).</summary>
    Customer = 8,

    /// <summary>One account of the books (needed).</summary>
    Account = 16,

    /// <summary>The customer may be left empty for all.</summary>
    ChoiceOptional = 32,

    /// <summary>One stock location of the branch, or all.</summary>
    Location = 64,
}

public enum ReportId
{
    // Sales
    DailySales = 100,
    WeeklySales = 101,
    MonthlySales = 102,
    AnnualSales = 103,
    InvoiceSales = 104,
    ArticleSales = 105,
    ProductSales = 106,
    SizeSales = 107,
    ColourSales = 108,
    CategorySales = 109,
    BrandSales = 110,
    CashierSales = 111,
    EmployeeSales = 112,
    PaymentMethods = 113,
    Discounts = 114,
    ReturnsAndExchanges = 115,
    Tax = 116,

    // Inventory
    AvailableStock = 200,
    ArticleInventory = 201,
    SizeColourMatrix = 202,
    StockMovements = 203,
    StockValuation = 204,
    StockAgeing = 205,
    DeadStock = 206,
    SlowMovingStock = 207,
    FastMovingStock = 208,
    LowStock = 209,
    OutOfStock = 210,
    DamagedStock = 211,
    CountDiscrepancies = 212,
    Reorder = 213,
    SizeStock = 214,
    ColourStock = 215,
    LocationStock = 216,
    StockReconciliation = 217,

    // Purchases
    PurchaseHistory = 300,
    ArticlePurchases = 301,
    SupplierPurchases = 302,
    PurchaseReturns = 303,
    SupplierPayments = 304,
    OutstandingOrders = 305,
    SupplierPayable = 306,
    SupplierAgeing = 307,

    // Customers
    CustomerPurchases = 400,
    CustomerLedger = 401,
    CustomerBalances = 402,
    CreditSales = 403,
    LoyaltyHistory = 404,
    CustomerAgeing = 405,

    // Expenses
    DailyExpenses = 500,
    MonthlyExpenses = 501,
    AnnualExpenses = 502,
    ExpenseCategories = 503,
    ExpensePaymentMethods = 504,
    BudgetComparison = 505,

    // Financial
    DailyGrossProfit = 600,
    MonthlyProfitAndLoss = 601,
    AnnualProfitAndLoss = 602,
    ProfitAndLoss = 603,
    ArticleGrossProfit = 604,
    CategoryGrossProfit = 605,
    GrossProfitMargin = 606,
    NetProfitMargin = 607,
    BalanceSheet = 608,
    TrialBalance = 609,
    CashFlow = 610,
    GeneralLedger = 611,
    CashBook = 612,
    BankBook = 613,
    OwnerCapital = 614,

    // Administration
    UserActivity = 700,
    LoginHistory = 701,
    ManagerApprovals = 702,
    AuditHistory = 703,
    CashierShifts = 704,
    BackupHistory = 705,
}

/// <param name="Needs">Every permission the report needs. The services check them again; the list only decides what is offered.</param>
public sealed record ReportDefinition(ReportId Id, ReportCategory Category, string Name, string Description, ReportPeriod Period, ReportFilters Filters,
    IReadOnlyList<string> Needs)
{
    public bool Has(ReportFilters filter) => (Filters & filter) == filter;

    public bool AllowedBy(Func<string, bool> hasPermission)
    {
        ArgumentNullException.ThrowIfNull(hasPermission);
        return Needs.All(hasPermission);
    }

    public override string ToString() => Name;
}

/// <summary>Every report of the Reports page, grouped in simple categories.</summary>
public static class ReportCatalog
{
    private const ReportFilters Items = ReportFilters.Article | ReportFilters.Category | ReportFilters.Branch;

    private static readonly string[] SalesNeeds = [Permissions.SalesViewAll, Permissions.DashboardSales];
    private static readonly string[] StockNeeds = [Permissions.InventoryViewStock];
    private static readonly string[] StockCostNeeds = [Permissions.InventoryViewStock, Permissions.DashboardPurchaseCosts];
    private static readonly string[] PurchaseNeeds = [Permissions.PurchasingView, Permissions.PurchasingViewSupplierCost];
    private static readonly string[] CustomerNeeds = [Permissions.CustomersView];
    private static readonly string[] ExpenseNeeds = [Permissions.AccountsViewExpenses];
    private static readonly string[] BooksNeeds = [Permissions.AccountsViewFinancialReports, Permissions.AccountsViewProfit];
    private static readonly string[] AuditNeeds = [Permissions.AuditLogView];

    public static IReadOnlyList<ReportDefinition> All { get; } =
    [
        Sales(ReportId.DailySales, "Daily sales", "Bills, pieces, sales, returns and tax of each day.", ReportFilters.Branch),
        Sales(ReportId.WeeklySales, "Weekly sales", "The same for each week, Monday to Sunday.", ReportFilters.Branch),
        Sales(ReportId.MonthlySales, "Monthly sales", "The same for each month.", ReportFilters.Branch),
        Sales(ReportId.AnnualSales, "Annual sales", "The same for each year.", ReportFilters.Branch),
        Sales(ReportId.InvoiceSales, "Invoice-wise sales", "Every bill with its customer, cashier, discount, tax and total.", ReportFilters.Branch),
        Sales(ReportId.ArticleSales, "Article-wise sales", "Pieces and sales of every article, less returns.", Items),
        Sales(ReportId.ProductSales, "Product-wise sales", "Pieces and sales of every size and colour of every article.", Items),
        Sales(ReportId.SizeSales, "Size-wise sales", "Pieces and sales of each size.", Items),
        Sales(ReportId.ColourSales, "Colour-wise sales", "Pieces and sales of each colour.", Items),
        Sales(ReportId.CategorySales, "Category-wise sales", "Pieces and sales of each category.", Items),
        Sales(ReportId.BrandSales, "Brand-wise sales", "Pieces and sales of each brand.", Items),
        Sales(ReportId.CashierSales, "Cashier-wise sales", "Bills, sales and returns of each person at the counter.", ReportFilters.Branch),
        Sales(ReportId.EmployeeSales, "Employee-wise sales", "Sales of the salesperson chosen on each bill, less what came back.", ReportFilters.Branch),
        Sales(ReportId.PaymentMethods, "Payment method report", "How customers paid. Cash is what was kept after change.", ReportFilters.Branch),
        Sales(ReportId.Discounts, "Discount report", "Every bill with a discount: by line, offer, bill and membership.", ReportFilters.Branch),
        Sales(ReportId.ReturnsAndExchanges, "Return and exchange report", "Every return and exchange, with the refund and the reason.", ReportFilters.Branch),
        Sales(ReportId.Tax, "Tax report", "Sales tax charged and given back, by tax group and rate, with exempt and untaxed sales.", ReportFilters.Branch),

        Stock(ReportId.AvailableStock, "Available stock", "Every size and colour that can be sold now.", ReportPeriod.Now),
        Stock(ReportId.ArticleInventory, "Article-wise inventory", "Pieces of every article: available, reserved, damaged, on the way.", ReportPeriod.Now),
        Stock(ReportId.SizeColourMatrix, "Size and colour matrix", "Each article and colour in a row, the pieces of each size in the columns.", ReportPeriod.Now),
        Stock(ReportId.StockMovements, "Stock movement history", "Every stock movement in a period, with document, user and reason.", ReportPeriod.Range),
        new(ReportId.StockValuation, ReportCategory.Inventory, "Stock valuation", "Stock at average cost, by article, colour and size.", ReportPeriod.Now,
            ReportFilters.Location, StockCostNeeds),
        Stock(ReportId.StockAgeing, "Stock ageing", "How long stock has been in the shop, in age bands.", ReportPeriod.Now),
        Stock(ReportId.DeadStock, "Dead stock", "Sizes that have not sold for 90 days or more.", ReportPeriod.Now),
        Stock(ReportId.SlowMovingStock, "Slow-moving stock", "Sizes that have not sold for 45 days or more.", ReportPeriod.Now),
        new(ReportId.FastMovingStock, ReportCategory.Inventory, "Fast-moving stock", "The articles that sold most in the period, and how long their stock lasts.",
            ReportPeriod.Range, ReportFilters.Article | ReportFilters.Category | ReportFilters.Location, StockNeeds),
        Stock(ReportId.LowStock, "Low stock", "Sizes at or below their low-stock level.", ReportPeriod.Now),
        Stock(ReportId.OutOfStock, "Out-of-stock variants", "Sizes and colours with no piece left.", ReportPeriod.Now),
        Stock(ReportId.DamagedStock, "Damaged stock", "Damaged pieces waiting to be repaired or written off.", ReportPeriod.Now),
        new(ReportId.CountDiscrepancies, ReportCategory.Inventory, "Stock count discrepancies", "Every counted size that differed from the system.",
            ReportPeriod.Range, ReportFilters.Article | ReportFilters.Category | ReportFilters.Location, StockNeeds),
        Stock(ReportId.Reorder, "Reorder report", "Sizes at or below their low-stock level and how many to order.", ReportPeriod.Now),
        Stock(ReportId.SizeStock, "Size-wise stock", "Pieces of each size across all articles.", ReportPeriod.Now),
        Stock(ReportId.ColourStock, "Colour-wise stock", "Pieces of each colour across all articles.", ReportPeriod.Now),
        new(ReportId.LocationStock, ReportCategory.Inventory, "Location stock", "What each shop and store room holds.", ReportPeriod.Now, ReportFilters.None, StockNeeds),
        new(ReportId.StockReconciliation, ReportCategory.Inventory, "Stock reconciliation", "Checks that the stock ledger, the balances and the accounts agree.",
            ReportPeriod.Now, ReportFilters.None, StockCostNeeds),

        Purchase(ReportId.PurchaseHistory, "Purchase history", "Every supplier bill with what is paid and still owed.", ReportPeriod.Range),
        Purchase(ReportId.ArticlePurchases, "Article-wise purchase", "Pieces and cost of every article bought.", ReportPeriod.Range, ReportFilters.Article | ReportFilters.Category),
        Purchase(ReportId.SupplierPurchases, "Supplier purchases", "What was bought from each supplier, returned and paid.", ReportPeriod.Range),
        Purchase(ReportId.PurchaseReturns, "Purchase returns", "Goods sent back to suppliers.", ReportPeriod.Range),
        Purchase(ReportId.SupplierPayments, "Supplier payment history", "Every payment to suppliers.", ReportPeriod.Range),
        Purchase(ReportId.OutstandingOrders, "Outstanding purchase orders", "Orders still waiting for goods.", ReportPeriod.Now),
        Purchase(ReportId.SupplierPayable, "Supplier payable", "What the shop owes each supplier now.", ReportPeriod.Now),
        Purchase(ReportId.SupplierAgeing, "Supplier ageing", "What is owed to suppliers, by how late it is.", ReportPeriod.Now),

        new(ReportId.CustomerPurchases, ReportCategory.Customers, "Customer purchase history", "What each customer bought and returned, the best customers first.",
            ReportPeriod.Range, ReportFilters.None, CustomerNeeds),
        new(ReportId.CustomerLedger, ReportCategory.Customers, "Customer ledger", "Everything one customer bought on credit, paid and returned.",
            ReportPeriod.Range, ReportFilters.Customer, CustomerNeeds),
        new(ReportId.CustomerBalances, ReportCategory.Customers, "Outstanding balances", "Who owes the shop now, and how much of their credit limit is used.",
            ReportPeriod.Now, ReportFilters.None, CustomerNeeds),
        new(ReportId.CreditSales, ReportCategory.Customers, "Credit sale report", "Every bill put on a customer's account.", ReportPeriod.Range, ReportFilters.Branch,
            CustomerNeeds),
        new(ReportId.LoyaltyHistory, ReportCategory.Customers, "Loyalty history", "Every change of points, of all members or one.", ReportPeriod.Range,
            ReportFilters.Customer | ReportFilters.ChoiceOptional, CustomerNeeds),
        new(ReportId.CustomerAgeing, ReportCategory.Customers, "Customer ageing", "What customers owe, by how long ago they bought.", ReportPeriod.Now,
            ReportFilters.None, CustomerNeeds),

        Expense(ReportId.DailyExpenses, "Daily expenses", "Every expense of a day or a few days, one by one.", ReportPeriod.Range),
        Expense(ReportId.MonthlyExpenses, "Monthly expenses", "The total of each day of a month.", ReportPeriod.Month),
        Expense(ReportId.AnnualExpenses, "Annual expenses", "Each category month by month for a whole year.", ReportPeriod.Year),
        Expense(ReportId.ExpenseCategories, "Category-wise expenses", "What the shop spends most on.", ReportPeriod.Range),
        Expense(ReportId.ExpensePaymentMethods, "Expense payment methods", "How expenses were paid: cash, petty cash, bank or wallet.", ReportPeriod.Range),
        Expense(ReportId.BudgetComparison, "Budget comparison", "The budget of each category against what was spent.", ReportPeriod.Month),

        Books(ReportId.DailyGrossProfit, "Daily gross profit", "Sales, cost of goods and gross profit of each day.", ReportPeriod.Range),
        Books(ReportId.MonthlyProfitAndLoss, "Monthly profit and loss", "The profit and loss of each month of a financial year.", ReportPeriod.FinancialYear),
        Books(ReportId.AnnualProfitAndLoss, "Annual profit and loss", "The financial years side by side.", ReportPeriod.Now),
        Books(ReportId.ProfitAndLoss, "Profit and loss statement", "What the shop sold, what it cost, what was spent, and what is left.", ReportPeriod.Range),
        Books(ReportId.ArticleGrossProfit, "Article-wise gross profit", "What each article earned before the shop's expenses.", ReportPeriod.Range),
        Books(ReportId.CategoryGrossProfit, "Category-wise gross profit", "What each category earned before the shop's expenses.", ReportPeriod.Range),
        Books(ReportId.GrossProfitMargin, "Gross profit margin", "Gross profit as a share of sales, month by month.", ReportPeriod.Range),
        Books(ReportId.NetProfitMargin, "Net profit margin", "Net profit as a share of sales, month by month.", ReportPeriod.Range),
        Books(ReportId.BalanceSheet, "Balance sheet", "What the shop has, what it owes, and what belongs to the owner.", ReportPeriod.AsOf),
        Books(ReportId.TrialBalance, "Trial balance", "The balance of every account. Debits and credits must be equal.", ReportPeriod.AsOf),
        Books(ReportId.CashFlow, "Cash flow statement", "Where money came from and where it went.", ReportPeriod.Range),
        new(ReportId.GeneralLedger, ReportCategory.Financial, "General ledger", "Every entry of one account, with the balance after each.", ReportPeriod.Range,
            ReportFilters.Account, BooksNeeds),
        Books(ReportId.CashBook, "Cash book", "Cash in the shop and petty cash, in and out.", ReportPeriod.Range),
        Books(ReportId.BankBook, "Bank book", "Bank accounts and wallets, in and out.", ReportPeriod.Range),
        Books(ReportId.OwnerCapital, "Owner capital and drawings", "How the owner's share of the business changed.", ReportPeriod.Range),

        Admin(ReportId.UserActivity, "User activity", "What each person did, counted by kind of action.", AuditNeeds),
        Admin(ReportId.LoginHistory, "Login history", "Every sign-in, failed sign-in, lock-out and sign-out.", AuditNeeds),
        Admin(ReportId.ManagerApprovals, "Manager approvals", "Every action a manager approved at someone else's counter.", AuditNeeds),
        Admin(ReportId.AuditHistory, "Audit history", "Everything recorded in the activity log.", AuditNeeds),
        Admin(ReportId.CashierShifts, "Cashier shifts", "Every shift with its counted cash and difference.", [Permissions.SalesCashReports]),
        Admin(ReportId.BackupHistory, "Backup history", "Every backup made by hand or by itself, and every failed one.", AuditNeeds),
    ];

    public static ReportDefinition Get(ReportId id) => All.FirstOrDefault(r => r.Id == id) ?? throw new Common.AppValidationException("Choose a report.");

    /// <summary>The reports a person may open, in catalog order.</summary>
    public static IReadOnlyList<ReportDefinition> For(Func<string, bool> hasPermission) => [.. All.Where(r => r.AllowedBy(hasPermission))];

    public static string NameOf(ReportCategory category) => category switch
    {
        ReportCategory.Sales => "Sales",
        ReportCategory.Inventory => "Inventory",
        ReportCategory.Purchases => "Purchases",
        ReportCategory.Customers => "Customers",
        ReportCategory.Expenses => "Expenses",
        ReportCategory.Financial => "Financial",
        _ => "Administration",
    };

    private static ReportDefinition Sales(ReportId id, string name, string description, ReportFilters filters) =>
        new(id, ReportCategory.Sales, name, description, ReportPeriod.Range, filters, SalesNeeds);

    private static ReportDefinition Stock(ReportId id, string name, string description, ReportPeriod period) =>
        new(id, ReportCategory.Inventory, name, description, period, ReportFilters.Location, StockNeeds);

    private static ReportDefinition Purchase(ReportId id, string name, string description, ReportPeriod period, ReportFilters filters = ReportFilters.None) =>
        new(id, ReportCategory.Purchases, name, description, period, filters, PurchaseNeeds);

    private static ReportDefinition Expense(ReportId id, string name, string description, ReportPeriod period) =>
        new(id, ReportCategory.Expenses, name, description, period, ReportFilters.None, ExpenseNeeds);

    private static ReportDefinition Books(ReportId id, string name, string description, ReportPeriod period) =>
        new(id, ReportCategory.Financial, name, description, period, ReportFilters.None, BooksNeeds);

    private static ReportDefinition Admin(ReportId id, string name, string description, string[] needs) =>
        new(id, ReportCategory.Administration, name, description, ReportPeriod.Range, ReportFilters.None, needs);
}

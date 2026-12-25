using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Accounts;

public enum FinancialReportKind
{
    DailyProfit = 0,
    MonthlyProfit = 1,
    AnnualProfit = 2,
    ProfitAndLoss = 3,
    BalanceSheet = 4,
    CashFlow = 5,
    OwnersEquity = 6,
    ExpenseAnalysis = 7,
    ProfitByArticle = 10,
    ProfitBySize = 11,
    ProfitByColour = 12,
    ProfitByCategory = 13,
    ProfitByBrand = 14,
    InventoryValuation = 15,
    CustomersOwe = 16,
    SuppliersOwed = 17,
    TrialBalance = 20,
    GeneralLedger = 21,
    Journal = 22,
    CashBook = 23,
    BankBook = 24,
    Checks = 25,
}

/// <summary>What a report needs to be told.</summary>
public enum FinancialReportPeriod
{
    Range = 0,

    /// <summary>The financial year that contains the first date.</summary>
    FinancialYear = 1,

    /// <summary>How things stood at the end of the second date.</summary>
    AsOf = 2,

    /// <summary>How things are now.</summary>
    Now = 3,
}

public enum FinancialReportGroup
{
    Reports = 0,

    /// <summary>Ledgers and books, for an accountant.</summary>
    Books = 1,
}

public sealed record FinancialReportInfo(FinancialReportKind Kind, string Name, string Description, FinancialReportPeriod Period,
    FinancialReportGroup Group = FinancialReportGroup.Reports, bool NeedsAccount = false)
{
    public override string ToString() => Name;
}

/// <summary>The operations of <see cref="FinancialReportService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IFinancialReportService
{
    Task<IReadOnlyList<AccountOption>> GetLedgerAccountsAsync(CancellationToken cancellationToken = default);
    Task<ReportTable> RunAsync(FinancialReportKind kind, DateOnly from, DateOnly to, Guid? accountId = null, CancellationToken cancellationToken = default);
    Task ExportAsync(FinancialReportKind kind, DateOnly from, DateOnly to, Guid? accountId, Stream destination, CancellationToken cancellationToken = default);
    Task<ProfitFigures> GetProfitAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}

/// <summary>
/// The statements, profit reports and books. Every figure is read from the posted journal entries; product profit is
/// read from the sale lines and the cost each piece had when it was sold.
/// </summary>
public sealed class FinancialReportService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    IReportExporter exporter,
    ILogger<FinancialReportService> logger) : IFinancialReportService
{
    public const int MaxDays = 366;
    public const int MaxLines = 5_000;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private const string BeforeOverheads =
        "This is gross profit: sales less what the goods cost. Rent, salaries and other expenses of the shop are not divided among the products, so it is not net profit.";

    public static IReadOnlyList<FinancialReportInfo> Catalog { get; } =
    [
        new(FinancialReportKind.ProfitAndLoss, "Profit and loss", "What the shop sold, what it cost, what was spent, and what is left.", FinancialReportPeriod.Range),
        new(FinancialReportKind.DailyProfit, "Daily profit", "The profit of each day.", FinancialReportPeriod.Range),
        new(FinancialReportKind.MonthlyProfit, "Monthly profit", "The profit of each month of a financial year.", FinancialReportPeriod.FinancialYear),
        new(FinancialReportKind.AnnualProfit, "Annual profit", "The financial years side by side.", FinancialReportPeriod.Now),
        new(FinancialReportKind.BalanceSheet, "Balance sheet", "What the shop has, what it owes, and what belongs to the owner.", FinancialReportPeriod.AsOf),
        new(FinancialReportKind.CashFlow, "Cash flow", "Where money came from and where it went, in cash, banks and wallets.", FinancialReportPeriod.Range),
        new(FinancialReportKind.OwnersEquity, "Owner's capital and drawings", "How the owner's share of the business changed.", FinancialReportPeriod.Range),
        new(FinancialReportKind.ExpenseAnalysis, "Expense analysis", "Each kind of expense, its share, and the change from the period before.", FinancialReportPeriod.Range),
        new(FinancialReportKind.ProfitByArticle, "Gross profit by article", "What each article earned before the shop's expenses.", FinancialReportPeriod.Range),
        new(FinancialReportKind.ProfitBySize, "Gross profit by size", "What each size earned before the shop's expenses.", FinancialReportPeriod.Range),
        new(FinancialReportKind.ProfitByColour, "Gross profit by colour", "What each colour earned before the shop's expenses.", FinancialReportPeriod.Range),
        new(FinancialReportKind.ProfitByCategory, "Gross profit by category", "What each category earned before the shop's expenses.", FinancialReportPeriod.Range),
        new(FinancialReportKind.ProfitByBrand, "Gross profit by brand", "What each brand earned before the shop's expenses.", FinancialReportPeriod.Range),
        new(FinancialReportKind.InventoryValuation, "Inventory valuation", "The stock at average cost, compared with the accounts.", FinancialReportPeriod.AsOf),
        new(FinancialReportKind.CustomersOwe, "Customers: who owes", "What customers owe, by how long ago they bought.", FinancialReportPeriod.AsOf),
        new(FinancialReportKind.SuppliersOwed, "Suppliers: who is owed", "What the shop owes its suppliers, by how late it is.", FinancialReportPeriod.Now),
        new(FinancialReportKind.TrialBalance, "Trial balance", "The balance of every account. Debits and credits must be equal.", FinancialReportPeriod.AsOf, FinancialReportGroup.Books),
        new(FinancialReportKind.GeneralLedger, "General ledger", "Every entry of one account, with the balance after each.", FinancialReportPeriod.Range,
            FinancialReportGroup.Books, NeedsAccount: true),
        new(FinancialReportKind.Journal, "Journal", "Every entry with its debits and credits.", FinancialReportPeriod.Range, FinancialReportGroup.Books),
        new(FinancialReportKind.CashBook, "Cash book", "Cash in the shop and petty cash, in and out.", FinancialReportPeriod.Range, FinancialReportGroup.Books),
        new(FinancialReportKind.BankBook, "Bank book", "Bank accounts and wallets, in and out.", FinancialReportPeriod.Range, FinancialReportGroup.Books),
        new(FinancialReportKind.Checks, "Accounts check", "Whether the books agree with the stock, customers, suppliers, gift cards and loyalty points.", FinancialReportPeriod.Now,
            FinancialReportGroup.Books),
    ];

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime));

    /// <summary>The accounts whose ledger this person may open.</summary>
    public async Task<IReadOnlyList<AccountOption>> GetLedgerAccountsAsync(CancellationToken cancellationToken = default)
    {
        var user = AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        var hidden = await AccountsAccess.HiddenAccountsAsync(db, user, cancellationToken);
        var accounts = await Ledger.AccountsAsync(db, (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id, cancellationToken);
        return [.. accounts.Values.Where(a => !hidden.Contains(a.Id)).Select(a => new AccountOption(a.Id, a.Code, a.Name, a.Group))];
    }

    /// <param name="accountId">The account of the general ledger, or one bank account of the bank book (otherwise all).</param>
    public async Task<ReportTable> RunAsync(FinancialReportKind kind, DateOnly from, DateOnly to, Guid? accountId = null, CancellationToken cancellationToken = default)
    {
        var user = AccountsAccess.DemandFigures(userContext);
        var info = Catalog.SingleOrDefault(c => c.Kind == kind) ?? throw new AppValidationException("Choose a report.");
        if (info.Period == FinancialReportPeriod.Range)
        {
            if (to < from)
            {
                throw new AppValidationException("The end date must be on or after the start date.");
            }

            if (to.DayNumber - from.DayNumber >= MaxDays)
            {
                throw new AppValidationException($"Choose a period of at most {MaxDays} days.");
            }
        }

        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var books = new Books(await Ledger.AccountsAsync(db, organizationId, cancellationToken), await AccountsAccess.HiddenAccountsAsync(db, user, cancellationToken));
        return kind switch
        {
            FinancialReportKind.DailyProfit => await DailyAsync(db, books, from, to, cancellationToken),
            FinancialReportKind.MonthlyProfit => await MonthlyAsync(db, organizationId, books, from, cancellationToken),
            FinancialReportKind.AnnualProfit => await AnnualAsync(db, organizationId, books, cancellationToken),
            FinancialReportKind.ProfitAndLoss => await ProfitAndLossAsync(db, books, from, to, cancellationToken),
            FinancialReportKind.BalanceSheet => await BalanceSheetAsync(db, books, to, cancellationToken),
            FinancialReportKind.CashFlow => await CashFlowAsync(db, books, from, to, cancellationToken),
            FinancialReportKind.OwnersEquity => await OwnersEquityAsync(db, books, from, to, cancellationToken),
            FinancialReportKind.ExpenseAnalysis => await ExpenseAnalysisAsync(db, books, from, to, cancellationToken),
            FinancialReportKind.InventoryValuation => await ValuationAsync(db, books, to, cancellationToken),
            FinancialReportKind.CustomersOwe => await CustomersOweAsync(db, to, cancellationToken),
            FinancialReportKind.SuppliersOwed => await SuppliersOwedAsync(db, organizationId, cancellationToken),
            FinancialReportKind.TrialBalance => await TrialBalanceAsync(db, books, to, cancellationToken),
            FinancialReportKind.GeneralLedger => await LedgerAsync(db, books, accountId, from, to, cancellationToken),
            FinancialReportKind.Journal => await JournalAsync(db, books, from, to, cancellationToken),
            FinancialReportKind.CashBook => await MoneyBookAsync(db, books, "Cash book",
                [.. books.Accounts.Values.Where(a => a is { IsMoney: true, HasStatements: false })], from, to, cancellationToken),
            FinancialReportKind.BankBook => await MoneyBookAsync(db, books, "Bank book",
                [.. books.Accounts.Values.Where(a => a.HasStatements && (accountId is null || a.Id == accountId))], from, to, cancellationToken),
            FinancialReportKind.Checks => await ChecksAsync(db, organizationId, cancellationToken),
            _ => await ByProductAsync(db, kind, info.Name, from, to, cancellationToken),
        };
    }

    public async Task ExportAsync(FinancialReportKind kind, DateOnly from, DateOnly to, Guid? accountId, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        userContext.Demand(Permissions.DataExport);
        var report = await RunAsync(kind, from, to, accountId, cancellationToken);
        exporter.Write(report, destination);
        logger.LogInformation("{User} exported the {Report} report ({Rows} rows)", userContext.CurrentUser?.Username, report.Title, report.Rows.Count);
    }

    /// <summary>The profit of a period, for the summary above the reports.</summary>
    public async Task<ProfitFigures> GetProfitAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        AccountsAccess.DemandFigures(userContext);
        await using var db = dbFactory.CreateDbContext();
        var accounts = await Ledger.AccountsAsync(db, (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id, cancellationToken);
        return Ledger.Sum((await Ledger.ProfitByDayAsync(db, accounts, from, to, cancellationToken)).Values);
    }

    /// <summary>The accounts of the shop, with those of private expenses this person may not see.</summary>
    private sealed record Books(Dictionary<Guid, LedgerAccount> Accounts, HashSet<Guid> Hidden)
    {
        public LedgerAccount Of(string code) => Ledger.ByCode(Accounts, code);

        public string Title(Guid id) => Hidden.Contains(id) ? AccountsAccess.PrivateText : Accounts[id].Title;

        /// <summary>The accounts of a group with an amount, the private ones added up in one line.</summary>
        public List<(string Name, decimal Amount)> Lines(AccountGroup group, Func<Guid, decimal> amount)
        {
            var accounts = Accounts.Values.Where(a => a.Group == group).Select(a => (Account: a, Amount: amount(a.Id))).Where(a => a.Amount != 0).ToList();
            var lines = accounts.Where(a => !Hidden.Contains(a.Account.Id)).Select(a => (a.Account.Name, a.Amount)).ToList();
            var hidden = accounts.Where(a => Hidden.Contains(a.Account.Id)).Sum(a => a.Amount);
            if (hidden != 0)
            {
                lines.Add((AccountsAccess.PrivateName, hidden));
            }

            return lines;
        }
    }

    // ------------------------------------------------------------------ profit by day, month and year

    private static List<ReportColumn> ProfitColumns(ReportColumn first) =>
    [
        first, new("Gross sales", ReportColumnKind.Money), new("Discounts", ReportColumnKind.Money), new("Returns", ReportColumnKind.Money),
        new("Net revenue", ReportColumnKind.Money), new("Cost of goods sold", ReportColumnKind.Money), new("Gross profit", ReportColumnKind.Money),
        new("Margin", ReportColumnKind.Percent), new("Operating expenses", ReportColumnKind.Money), new("Operating profit", ReportColumnKind.Money),
        new("Other income less other expenses", ReportColumnKind.Money), new("Income tax", ReportColumnKind.Money), new("Net profit", ReportColumnKind.Money),
    ];

    private static object?[] ProfitRow(object first, ProfitFigures p) =>
    [
        first, p.GrossSales, p.Discounts, p.Returns, p.NetRevenue, p.CostOfGoodsSold, p.GrossProfit, p.GrossMargin, p.OperatingExpenses, p.OperatingProfit,
        p.OtherIncome - p.OtherExpenses, p.IncomeTax, p.NetProfit,
    ];

    private static async Task<ReportTable> DailyAsync(IAppDbContext db, Books books, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var days = await Ledger.ProfitByDayAsync(db, books.Accounts, from, to, cancellationToken);
        return new ReportTable("Daily profit", Period(from, to), ProfitColumns(new ReportColumn("Date", ReportColumnKind.Date)),
            [.. days.Select(d => ProfitRow(d.Key.ToDateTime(TimeOnly.MinValue), d.Value))], ProfitRow("Total", Ledger.Sum(days.Values)),
            "A cost counts on the day it is entered: the month's rent makes one day look bad, so judge the month as a whole.");
    }

    private async Task<ReportTable> MonthlyAsync(IAppDbContext db, Guid organizationId, Books books, DateOnly date, CancellationToken cancellationToken)
    {
        var (name, start, end) = await YearAsync(db, organizationId, date, cancellationToken);
        var days = await Ledger.ProfitByDayAsync(db, books.Accounts, start, end, cancellationToken);
        var rows = new List<object?[]>();
        for (var month = start; month <= end && month <= Today; month = month.AddMonths(1))
        {
            var last = month.AddMonths(1);
            rows.Add(ProfitRow(month.ToString("MMMM yyyy", Invariant), Ledger.Sum(days.Where(d => d.Key >= month && d.Key < last).Select(d => d.Value))));
        }

        return new ReportTable("Monthly profit", $"{name} ({Period(start, end)})", ProfitColumns(new ReportColumn("Month")), rows, ProfitRow("Total", Ledger.Sum(days.Values)));
    }

    private async Task<ReportTable> AnnualAsync(IAppDbContext db, Guid organizationId, Books books, CancellationToken cancellationToken)
    {
        var years = await db.FiscalYears.AsNoTracking().Where(y => y.OrganizationId == organizationId && y.StartDate <= Today).OrderBy(y => y.StartDate)
            .ToListAsync(cancellationToken);
        var rows = new List<object?[]>();
        foreach (var year in years)
        {
            var figures = Ledger.Sum((await Ledger.ProfitByDayAsync(db, books.Accounts, year.StartDate, year.EndDate, cancellationToken)).Values);
            rows.Add([.. ProfitRow(year.Name + (year.EndDate >= Today ? " (so far)" : string.Empty), figures), figures.NetMargin]);
        }

        return new ReportTable("Annual profit", "By financial year", [.. ProfitColumns(new ReportColumn("Financial year")), new ReportColumn("Net margin", ReportColumnKind.Percent)], rows);
    }

    private static async Task<(string Name, DateOnly Start, DateOnly End)> YearAsync(IAppDbContext db, Guid organizationId, DateOnly date, CancellationToken cancellationToken)
    {
        var year = await db.FiscalYears.AsNoTracking()
            .FirstOrDefaultAsync(y => y.OrganizationId == organizationId && y.StartDate <= date && y.EndDate >= date, cancellationToken);
        if (year is not null)
        {
            return (year.Name, year.StartDate, year.EndDate);
        }

        var startMonth = await db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.FinancialYearStartMonth).SingleAsync(cancellationToken);
        var (start, end) = FiscalCalendar.YearOf(date, startMonth);
        return ($"Financial year {start.Year}", start, end);
    }

    // ------------------------------------------------------------------ statements

    private static async Task<ReportTable> ProfitAndLossAsync(IAppDbContext db, Books books, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (earlierFrom, earlierTo) = PeriodBefore(from, to);
        var (now, before) = (await ProfitOfAsync(db, books, from, to, cancellationToken), await ProfitOfAsync(db, books, earlierFrom, earlierTo, cancellationToken));
        var sheet = new Sheet();
        object?[] Row(string name, Func<ProfitFigures, decimal> figure) =>
            [name, figure(now.Figures), ProfitFigures.Percent(figure(now.Figures), now.Figures.NetRevenue), figure(before.Figures)];

        void Accounts(AccountGroup group, int sign)
        {
            var current = books.Lines(group, id => sign * now.ByAccount.GetValueOrDefault(id));
            var earlier = books.Lines(group, id => sign * before.ByAccount.GetValueOrDefault(id));
            foreach (var name in current.Select(l => l.Name).Union(earlier.Select(l => l.Name)))
            {
                var amount = current.Where(l => l.Name == name).Sum(l => l.Amount);
                sheet.Add("    " + name, amount, ProfitFigures.Percent(amount, now.Figures.NetRevenue), earlier.Where(l => l.Name == name).Sum(l => l.Amount));
            }
        }

        sheet.Add(Row("Gross sales", p => p.GrossSales));
        sheet.Add(Row("    less discounts", p => -p.Discounts));
        sheet.Add(Row("    less sales returns", p => -p.Returns));
        sheet.AddBold(Row("Net revenue", p => p.NetRevenue));
        Accounts(AccountGroup.CostOfSales, 1);
        sheet.Add(Row("Cost of goods sold", p => p.CostOfGoodsSold));
        sheet.AddBold(Row("Gross profit", p => p.GrossProfit));
        Accounts(AccountGroup.OperatingExpenses, 1);
        sheet.Add(Row("Operating expenses", p => p.OperatingExpenses));
        sheet.AddBold(Row("Operating profit", p => p.OperatingProfit));
        Accounts(AccountGroup.OtherIncome, -1);
        sheet.Add(Row("Other income", p => p.OtherIncome));
        Accounts(AccountGroup.OtherExpenses, 1);
        sheet.Add(Row("Other expenses", p => p.OtherExpenses));
        sheet.AddBold(Row("Profit before tax", p => p.ProfitBeforeTax));
        sheet.Add(Row("Income tax", p => p.IncomeTax));
        sheet.AddBold(Row("Net profit", p => p.NetProfit));
        var wholesale = -now.ByAccount.GetValueOrDefault(books.Of(SystemAccounts.WholesaleSales).Id);
        return new ReportTable("Profit and loss", Period(from, to),
            [new("What"), new("Amount", ReportColumnKind.Money), new("% of net revenue", ReportColumnKind.Percent), new("Period before", ReportColumnKind.Money)], sheet.Rows, null,
            $"The period before is {Period(earlierFrom, earlierTo)}. Sales tax collected for the government is not part of sales." + (wholesale == 0 ? string.Empty : $" Wholesale sales after discounts: {Ledger.Rs(wholesale)}."), sheet.Bold);
    }

    private static async Task<(ProfitFigures Figures, Dictionary<Guid, decimal> ByAccount)> ProfitOfAsync(IAppDbContext db, Books books, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var movements = (await Ledger.MovementsAsync(db, from, to, cancellationToken)).Where(m => m.Source != DocumentType.YearClosing).ToList();
        var discounts = (await Ledger.DiscountsAsync(db, from, to, cancellationToken)).Values.Sum();
        return (Ledger.Profit(movements, books.Accounts, discounts), movements.GroupBy(m => m.AccountId).ToDictionary(g => g.Key, g => g.Sum(m => m.Net)));
    }

    private static async Task<ReportTable> BalanceSheetAsync(IAppDbContext db, Books books, DateOnly date, CancellationToken cancellationToken)
    {
        var balances = await Ledger.BalancesAsync(db, date, cancellationToken);
        decimal Net(string code) => balances.GetValueOrDefault(books.Of(code).Id);

        // Customers with credit in hand are owed money, and suppliers paid in advance owe goods: each belongs on the other side.
        var customerAdvances = -(await CustomerAccountService.EventsAsync(db, null, cancellationToken)).Where(e => e.Date <= date).GroupBy(e => e.CustomerId)
            .Select(g => g.Sum(e => e.Change)).Where(b => b < 0).Sum();
        var supplierAdvances = -(await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.EntryDate <= date).GroupBy(e => e.SupplierId)
            .Select(g => new { Credit = g.Sum(e => e.Credit), Debit = g.Sum(e => e.Debit) }).ToListAsync(cancellationToken)).Select(g => g.Credit - g.Debit).Where(b => b < 0).Sum();
        var shown = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            [SystemAccounts.Customers] = Net(SystemAccounts.Customers) + customerAdvances,
            [SystemAccounts.CustomerAdvances] = Net(SystemAccounts.CustomerAdvances) - customerAdvances,
            [SystemAccounts.Suppliers] = Net(SystemAccounts.Suppliers) - supplierAdvances,
            [SystemAccounts.SupplierAdvances] = Net(SystemAccounts.SupplierAdvances) + supplierAdvances,
        };
        decimal Balance(Guid id) => shown.TryGetValue(books.Accounts[id].Code, out var value) ? value : balances.GetValueOrDefault(id);

        var sheet = new Sheet();
        decimal Section(string title, string total, int sign, params AccountGroup[] groups)
        {
            sheet.AddBold(title, null, null);
            var sum = 0m;
            foreach (var group in groups)
            {
                var lines = books.Lines(group, id => sign * Balance(id));
                foreach (var (name, amount) in lines)
                {
                    sheet.Add("    " + name, amount, null);
                }

                if (lines.Count > 0)
                {
                    sheet.Add(AccountGroups.Info(group).Name, null, lines.Sum(l => l.Amount));
                    sum += lines.Sum(l => l.Amount);
                }
            }

            if (title == "Owner's equity")
            {
                var open = -books.Accounts.Values.Where(a => a.IsProfitAndLoss).Sum(a => balances.GetValueOrDefault(a.Id));
                sheet.Add("Profit of years not closed yet", null, open);
                sum += open;
            }

            sheet.AddBold(total, null, sum);
            return sum;
        }

        var assets = Section("What the shop has (assets)", "Total assets", 1, AccountGroup.CashAndBank, AccountGroup.Receivables, AccountGroup.Stock,
            AccountGroup.OtherCurrentAssets, AccountGroup.FixedAssets);
        var liabilities = Section("What the shop owes (liabilities)", "Total liabilities", -1, AccountGroup.Payables, AccountGroup.TaxPayable, AccountGroup.OtherLiabilities);
        var equity = Section("Owner's equity", "Total owner's equity", -1, AccountGroup.Equity);
        sheet.AddBold("Liabilities and owner's equity", null, liabilities + equity);
        return new ReportTable("Balance sheet", $"As at {Ledger.Day(date)}", [new("What"), new("Amount", ReportColumnKind.Money), new("Total", ReportColumnKind.Money)], sheet.Rows, null,
            assets == liabilities + equity ? "The balance sheet balances: assets equal liabilities and owner's equity."
                : $"The balance sheet does NOT balance: the difference is {Ledger.Rs(Math.Abs(assets - liabilities - equity))}. Call support.", sheet.Bold);
    }

    private static async Task<ReportTable> OwnersEquityAsync(IAppDbContext db, Books books, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var before = await Ledger.BalancesAsync(db, from.AddDays(-1), cancellationToken);
        var movements = await Ledger.MovementsAsync(db, from, to, cancellationToken);
        decimal Opening(Func<LedgerAccount, bool> which) => -books.Accounts.Values.Where(which).Sum(a => before.GetValueOrDefault(a.Id));
        decimal Change(params string[] codes) => -movements.Where(m => m.Source != DocumentType.YearClosing && codes.Contains(books.Accounts[m.AccountId].Code)).Sum(m => m.Net);
        var known = new[] { SystemAccounts.OwnersCapital, SystemAccounts.OwnersDrawings, SystemAccounts.OpeningBalanceEquity };
        var start = Opening(a => a.Type == AccountType.Equity || a.IsProfitAndLoss);
        var profit = -movements.Where(m => m.Source != DocumentType.YearClosing && books.Accounts[m.AccountId].IsProfitAndLoss).Sum(m => m.Net);
        var other = -movements.Where(m => m.Source != DocumentType.YearClosing && books.Accounts[m.AccountId] is { Type: AccountType.Equity } a && !known.Contains(a.Code)).Sum(m => m.Net);
        var sheet = new Sheet();
        sheet.AddBold($"Owner's equity before {Ledger.Day(from)}", start);
        sheet.Add("Opening balances entered", Change(SystemAccounts.OpeningBalanceEquity));
        sheet.Add("Capital put in by the owner", Change(SystemAccounts.OwnersCapital));
        sheet.Add("Net profit", profit);
        sheet.Add("Drawings taken by the owner", Change(SystemAccounts.OwnersDrawings));
        if (other != 0)
        {
            sheet.Add("Other changes", other);
        }

        sheet.AddBold($"Owner's equity on {Ledger.Day(to)}", start + profit + other + Change(known));
        return new ReportTable("Owner's capital and drawings", Period(from, to), [new("What"), new("Amount", ReportColumnKind.Money)], sheet.Rows, null,
            "Money the owner takes out is not an expense, and money the owner puts in is not income: neither changes the profit.", sheet.Bold);
    }

    private static async Task<ReportTable> CashFlowAsync(IAppDbContext db, Books books, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        const string operating = "From running the shop", investing = "Fixed assets", financing = "Owner and loans", opening = "Opening balances entered";
        var money = books.Accounts.Values.Where(a => a.IsMoney).Select(a => a.Id).ToList();
        var flows = new List<(string Section, string Name, decimal Amount)>();

        // Documents with one clear meaning: the money in or out of each is one line.
        var simple = new Dictionary<DocumentType, string>
        {
            [DocumentType.Sale] = "Received for sales",
            [DocumentType.SaleReturn] = "Paid back for returns",
            [DocumentType.CustomerPayment] = "Received from customers who owed",
            [DocumentType.GiftCard] = "Gift cards sold, less paid back",
            [DocumentType.SupplierPayment] = "Paid to suppliers",
            [DocumentType.Expense] = "Paid for expenses",
        };
        var movements = await Ledger.MovementsAsync(db, from, to, cancellationToken);
        flows.AddRange(movements.Where(m => m.Source is { } source && simple.ContainsKey(source) && money.Contains(m.AccountId))
            .Select(m => (operating, simple[m.Source!.Value], m.Net)));

        // Everything else: what stands on the other side of the entry says what the money was for.
        var sources = simple.Keys.Select(k => (DocumentType?)k).ToList();
        var lines = await (
            from l in db.JournalEntryLines.AsNoTracking()
            join j in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals j.Id
            where j.Status == DocumentStatus.Posted && j.EntryDate >= @from && j.EntryDate <= to && !sources.Contains(j.SourceDocumentType)
                && db.JournalEntryLines.Any(m => m.JournalEntryId == j.Id && money.Contains(m.AccountId)) && !money.Contains(l.AccountId)
            group l by l.AccountId into g
            select new { AccountId = g.Key, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) }).ToListAsync(cancellationToken);
        foreach (var line in lines)
        {
            var account = books.Accounts[line.AccountId];
            var (section, name) = account.Group switch
            {
                _ when account.Code == SystemAccounts.OpeningBalanceEquity => (opening, "Money the shop started with"),
                _ when account.Code == SystemAccounts.OwnersCapital => (financing, "Put in by the owner"),
                _ when account.Code == SystemAccounts.OwnersDrawings => (financing, "Taken out by the owner"),
                _ when account.Code == SystemAccounts.CashShortages => (operating, "Cash found or missing at counting"),
                AccountGroup.FixedAssets => (investing, "Furniture, computers and fittings bought, less sold"),
                AccountGroup.Equity or AccountGroup.OtherLiabilities => (financing, "Loans and other money owed"),
                AccountGroup.TaxPayable or AccountGroup.IncomeTax => (operating, "Taxes"),
                AccountGroup.OtherIncome => (operating, "Other income received"),
                AccountGroup.OperatingExpenses or AccountGroup.OtherExpenses or AccountGroup.CostOfSales => (operating, "Paid for expenses"),
                _ => (operating, "Advances, deposits and other"),
            };
            flows.Add((section, name, line.Credit - line.Debit));
        }

        var sheet = new Sheet();
        var start = money.Sum((await Ledger.BalancesAsync(db, from.AddDays(-1), cancellationToken)).GetValueOrDefault);
        var end = money.Sum((await Ledger.BalancesAsync(db, to, cancellationToken)).GetValueOrDefault);
        sheet.AddBold($"Money before {Ledger.Day(from)}", null, start);
        foreach (var section in new[] { opening, operating, investing, financing })
        {
            var items = flows.Where(f => f.Section == section).GroupBy(f => f.Name).Select(g => (Name: g.Key, Amount: g.Sum(f => f.Amount))).Where(f => f.Amount != 0)
                .OrderByDescending(f => f.Amount).ToList();
            foreach (var (name, amount) in items)
            {
                sheet.Add("    " + name, amount, null);
            }

            if (items.Count > 0 || section == operating)
            {
                sheet.Add(section, null, items.Sum(i => i.Amount));
            }
        }

        sheet.AddBold("Change", null, flows.Sum(f => f.Amount));
        sheet.AddBold($"Money on {Ledger.Day(to)}", null, end);
        return new ReportTable("Cash flow", Period(from, to), [new("What"), new("Amount", ReportColumnKind.Money), new("Total", ReportColumnKind.Money)], sheet.Rows, null,
            start + flows.Sum(f => f.Amount) == end
                ? "Cash in the shop, petty cash, bank accounts and wallets together. Moving money between them is not a flow."
                : "The flows do not explain the change of the money. Call support.", sheet.Bold);
    }

    private static async Task<ReportTable> ExpenseAnalysisAsync(IAppDbContext db, Books books, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (earlierFrom, earlierTo) = PeriodBefore(from, to);
        var (now, before) = (await ProfitOfAsync(db, books, from, to, cancellationToken), await ProfitOfAsync(db, books, earlierFrom, earlierTo, cancellationToken));
        List<(string Name, decimal Amount)> Of(Dictionary<Guid, decimal> amounts) =>
            [.. books.Lines(AccountGroup.OperatingExpenses, amounts.GetValueOrDefault).Concat(books.Lines(AccountGroup.OtherExpenses, amounts.GetValueOrDefault))];
        var (current, earlier) = (Of(now.ByAccount), Of(before.ByAccount));
        var (total, totalBefore) = (current.Sum(l => l.Amount), earlier.Sum(l => l.Amount));
        object?[] Row(string name, decimal amount, decimal was) =>
            [name, amount, ProfitFigures.Percent(amount, total), ProfitFigures.Percent(amount, now.Figures.NetRevenue), was, amount - was];
        var rows = current.Select(l => l.Name).Union(earlier.Select(l => l.Name))
            .Select(name => (Name: name, Amount: current.Where(l => l.Name == name).Sum(l => l.Amount), Was: earlier.Where(l => l.Name == name).Sum(l => l.Amount)))
            .OrderByDescending(l => l.Amount).ThenByDescending(l => l.Was).Select(l => Row(l.Name, l.Amount, l.Was)).ToList();
        return new ReportTable("Expense analysis", Period(from, to),
            [
                new("Expense"), new("Amount", ReportColumnKind.Money), new("Share", ReportColumnKind.Percent), new("% of net revenue", ReportColumnKind.Percent),
                new("Period before", ReportColumnKind.Money), new("Change", ReportColumnKind.Money),
            ], rows, Row("Total", total, totalBefore), $"The period before is {Period(earlierFrom, earlierTo)}. The cost of the goods sold is not in here: it is part of the gross profit.");
    }

    // ------------------------------------------------------------------ products and stock

    private sealed record Sold(Guid LineId, Guid VariantId, int Quantity, int Returned, decimal Net);

    private static async Task<ReportTable> ByProductAsync(IAppDbContext db, FinancialReportKind kind, string title, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in db.Sales.AsNoTracking() on l.SaleId equals s.Id
            where s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to
            select new Sold(l.Id, l.ProductVariantId, l.Quantity, 0, l.NetAmount - l.TaxAmount)).ToListAsync(cancellationToken);
        sold.AddRange((await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in db.SaleReturns.AsNoTracking() on l.SaleReturnId equals r.Id
            where r.Status == DocumentStatus.Posted && r.BusinessDate >= @from && r.BusinessDate <= to
            select new { l.Id, l.ProductVariantId, l.Quantity, l.RefundAmount, l.TaxAmount }).ToListAsync(cancellationToken))
            .Select(l => new Sold(l.Id, l.ProductVariantId, 0, l.Quantity, -(l.RefundAmount - l.TaxAmount))));

        // What left (or came back into) stock for each line, at the cost it had then: the same value as in the accounts. The
        // kinds of document are told apart here and not by the database: it would then read every sale since the first day.
        var costs = (await db.InventoryTransactions.AsNoTracking()
            .Where(t => t.BusinessDate >= from && t.BusinessDate <= to && t.SourceLineId != null)
            .Select(t => new { t.SourceDocumentType, LineId = t.SourceLineId!.Value, t.ValueChange }).ToListAsync(cancellationToken))
            .Where(t => t.SourceDocumentType is DocumentType.Sale or DocumentType.SaleReturn)
            .GroupBy(t => t.LineId).ToDictionary(g => g.Key, g => -g.Sum(t => t.ValueChange));
        var variantIds = sold.Select(s => s.VariantId).Distinct().ToList();
        var items = (await (
            from v in db.ProductVariants.IgnoreQueryFilters().AsNoTracking()
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            join c in db.Categories.IgnoreQueryFilters() on p.CategoryId equals c.Id
            join b in db.Brands.IgnoreQueryFilters() on p.BrandId equals b.Id into brands
            from b in brands.DefaultIfEmpty()
            join k in db.Colours.IgnoreQueryFilters() on v.ColourId equals k.Id into colours
            from k in colours.DefaultIfEmpty()
            join z in db.Sizes.IgnoreQueryFilters() on v.SizeId equals z.Id into sizes
            from z in sizes.DefaultIfEmpty()
            where variantIds.Contains(v.Id)
            select new
            {
                v.Id, p.ArticleNumber, Product = p.Name, Category = c.Name, Brand = b == null ? "No brand" : b.Name, Colour = k == null ? "No colour" : k.Name,
                Size = z == null ? "No size" : z.Label, SizeOrder = z == null ? int.MaxValue : z.SortOrder,
            }).ToListAsync(cancellationToken)).ToDictionary(i => i.Id);

        var byArticle = kind == FinancialReportKind.ProfitByArticle;
        var groups = sold.GroupBy(s => items[s.VariantId] switch
        {
            var i when byArticle => (Key: i.ArticleNumber, Name: (string?)i.Product, Order: 0),
            var i when kind == FinancialReportKind.ProfitBySize => (i.Size, null, i.SizeOrder),
            var i when kind == FinancialReportKind.ProfitByColour => (i.Colour, null, 0),
            var i when kind == FinancialReportKind.ProfitByBrand => (i.Brand, null, 0),
            var i => (i.Category, null, 0),
        }).Select(g => (g.Key, Sold: g.Sum(s => s.Quantity), Returned: g.Sum(s => s.Returned), Net: g.Sum(s => s.Net), Cost: g.Sum(s => costs.GetValueOrDefault(s.LineId)))).ToList();
        var ordered = kind == FinancialReportKind.ProfitBySize
            ? groups.OrderBy(g => g.Key.Order).ThenBy(g => g.Key.Key, StringComparer.OrdinalIgnoreCase)
            : groups.OrderByDescending(g => g.Net - g.Cost).ThenBy(g => g.Key.Key, StringComparer.OrdinalIgnoreCase);

        object?[] Row(string key, string? name, int pieces, int returned, decimal net, decimal cost)
        {
            object?[] figures = [pieces, returned, net, cost, net - cost, ProfitFigures.Percent(net - cost, net)];
            return byArticle ? [key, name, .. figures] : [key, .. figures];
        }

        var first = kind switch
        {
            FinancialReportKind.ProfitByArticle => "Article",
            FinancialReportKind.ProfitBySize => "Size",
            FinancialReportKind.ProfitByColour => "Colour",
            FinancialReportKind.ProfitByBrand => "Brand",
            _ => "Category",
        };
        List<ReportColumn> columns = byArticle ? [new(first), new("Name")] : [new(first)];
        columns.AddRange([new("Sold", ReportColumnKind.Number), new("Returned", ReportColumnKind.Number), new("Net revenue", ReportColumnKind.Money),
            new("Cost of goods sold", ReportColumnKind.Money), new("Gross profit", ReportColumnKind.Money), new("Gross margin", ReportColumnKind.Percent)]);
        return new ReportTable(title, Period(from, to), columns, [.. ordered.Select(g => Row(g.Key.Key, g.Key.Name, g.Sold, g.Returned, g.Net, g.Cost))],
            Row("Total", null, groups.Sum(g => g.Sold), groups.Sum(g => g.Returned), groups.Sum(g => g.Net), groups.Sum(g => g.Cost)), BeforeOverheads);
    }

    private static async Task<ReportTable> ValuationAsync(IAppDbContext db, Books books, DateOnly date, CancellationToken cancellationToken)
    {
        var rows = await db.InventoryTransactions.AsNoTracking().Where(t => t.BusinessDate <= date).GroupBy(t => new { t.ProductId, t.State })
            .Select(g => new { g.Key.ProductId, g.Key.State, Pieces = g.Sum(t => t.QuantityChange), Value = g.Sum(t => t.ValueChange) }).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.ProductId).Distinct().ToList();
        var products = (await (
            from p in db.Products.IgnoreQueryFilters().AsNoTracking()
            join c in db.Categories.IgnoreQueryFilters() on p.CategoryId equals c.Id
            where ids.Contains(p.Id)
            select new { p.Id, p.ArticleNumber, p.Name, Category = c.Name }).ToListAsync(cancellationToken)).ToDictionary(p => p.Id);
        var lines = rows.GroupBy(r => r.ProductId).Select(g => (Product: products[g.Key], Good: g.Where(r => r.State == StockState.Good).Sum(r => r.Pieces),
                Damaged: g.Where(r => r.State == StockState.Damaged).Sum(r => r.Pieces), Transit: g.Where(r => r.State == StockState.InTransit).Sum(r => r.Pieces),
                Value: g.Sum(r => r.Value)))
            .Where(l => l.Good != 0 || l.Damaged != 0 || l.Transit != 0 || l.Value != 0).OrderBy(l => l.Product.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l.Product.ArticleNumber, StringComparer.OrdinalIgnoreCase).ToList();
        object?[] Row(string category, string? article, string? name, int good, int damaged, int transit, decimal value) =>
            [category, article, name, good, damaged, transit, good + damaged + transit > 0 ? Math.Round(value / (good + damaged + transit), 4, MidpointRounding.AwayFromZero) : null, value];
        var balances = await Ledger.BalancesAsync(db, date, cancellationToken);
        var inBooks = balances.GetValueOrDefault(books.Of(SystemAccounts.Inventory).Id) + balances.GetValueOrDefault(books.Of(SystemAccounts.GoodsInTransit).Id);
        var total = lines.Sum(l => l.Value);
        return new ReportTable("Inventory valuation", $"As at {Ledger.Day(date)}, at moving average cost",
            [
                new("Category"), new("Article"), new("Name"), new("Good", ReportColumnKind.Number), new("Damaged", ReportColumnKind.Number), new("On the way", ReportColumnKind.Number),
                new("Average cost", ReportColumnKind.UnitCost), new("Value", ReportColumnKind.Money),
            ],
            [.. lines.Select(l => Row(l.Product.Category, l.Product.ArticleNumber, l.Product.Name, l.Good, l.Damaged, l.Transit, l.Value))],
            Row("Total", null, null, lines.Sum(l => l.Good), lines.Sum(l => l.Damaged), lines.Sum(l => l.Transit), total),
            total == inBooks ? "The value equals the Inventory accounts in the books."
                : $"The books say {Ledger.Rs(inBooks)}: a difference of {Ledger.Rs(Math.Abs(inBooks - total))}. Call support.");
    }

    private static async Task<ReportTable> CustomersOweAsync(IAppDbContext db, DateOnly date, CancellationToken cancellationToken)
    {
        var rows = await CustomerAccountService.AgeingAsync(db, date, cancellationToken);
        return new ReportTable("Customers: who owes", $"As at {Ledger.Day(date)}",
            [
                new("Code"), new("Customer"), new("Phone"), new("Up to 30 days", ReportColumnKind.Money), new("31 to 60 days", ReportColumnKind.Money),
                new("61 to 90 days", ReportColumnKind.Money), new("Older", ReportColumnKind.Money), new("Owes", ReportColumnKind.Money), new("Credit in hand", ReportColumnKind.Money),
            ],
            [.. rows.Select(r => new object?[] { r.Code, r.Name, r.Phone, r.Days30, r.Days60, r.Days90, r.Older, r.Owed, r.Advance })],
            ["Total", null, null, rows.Sum(r => r.Days30), rows.Sum(r => r.Days60), rows.Sum(r => r.Days90), rows.Sum(r => r.Older), rows.Sum(r => r.Owed), rows.Sum(r => r.Advance)],
            "Payments settle the oldest purchases first.");
    }

    private async Task<ReportTable> SuppliersOwedAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var ids = await db.Suppliers.IgnoreQueryFilters().AsNoTracking().Where(s => s.OrganizationId == organizationId).Select(s => s.Id).ToListAsync(cancellationToken);
        var rows = (await SupplierService.AgeingAsync(db, ids, Today, cancellationToken)).Where(r => r.Payable != 0 || r.Advance != 0).OrderByDescending(r => r.Payable).ToList();
        return new ReportTable("Suppliers: who is owed", $"As at {Ledger.Day(Today)}",
            [
                new("Code"), new("Supplier"), new("Not due yet", ReportColumnKind.Money), new("1 to 30 days late", ReportColumnKind.Money), new("31 to 60 days late", ReportColumnKind.Money),
                new("61 to 90 days late", ReportColumnKind.Money), new("Later", ReportColumnKind.Money), new("Owed", ReportColumnKind.Money), new("Paid in advance", ReportColumnKind.Money),
            ],
            [.. rows.Select(r => new object?[] { r.Code, r.Name, r.NotDue, r.Days1To30, r.Days31To60, r.Days61To90, r.Over90, r.Payable, r.Advance })],
            [
                "Total", null, rows.Sum(r => r.NotDue), rows.Sum(r => r.Days1To30), rows.Sum(r => r.Days31To60), rows.Sum(r => r.Days61To90), rows.Sum(r => r.Over90),
                rows.Sum(r => r.Payable), rows.Sum(r => r.Advance),
            ]);
    }

    // ------------------------------------------------------------------ books

    private static async Task<ReportTable> TrialBalanceAsync(IAppDbContext db, Books books, DateOnly date, CancellationToken cancellationToken)
    {
        var balances = await Ledger.BalancesAsync(db, date, cancellationToken);
        static object?[] Row(string code, string name, string group, decimal net) => [code, name, group, net > 0 ? net : null, net < 0 ? -net : null];
        var rows = books.Accounts.Values.Where(a => !books.Hidden.Contains(a.Id) && balances.GetValueOrDefault(a.Id) != 0)
            .Select(a => Row(a.Code, a.Name, AccountGroups.Info(a.Group).Name, balances[a.Id])).ToList();
        if (books.Hidden.Sum(balances.GetValueOrDefault) is var hidden && hidden != 0)
        {
            rows.Add(Row(string.Empty, AccountsAccess.PrivateName, AccountGroups.Info(AccountGroup.OperatingExpenses).Name, hidden));
        }

        var (debit, credit) = (rows.Sum(r => r[3] as decimal? ?? 0m), rows.Sum(r => r[4] as decimal? ?? 0m));
        return new ReportTable("Trial balance", $"As at {Ledger.Day(date)}",
            [new("Code"), new("Account"), new("Group"), new("Debit", ReportColumnKind.Money), new("Credit", ReportColumnKind.Money)], rows, ["Total", null, null, debit, credit],
            debit == credit ? "The debits equal the credits." : $"The debits and credits differ by {Ledger.Rs(Math.Abs(debit - credit))}. Call support.");
    }

    private sealed record EntryLine(Guid EntryId, Guid LineId, int LineNumber, DateOnly Date, DateTime? PostedAt, string? Number, string Description, DocumentType? Source, Guid AccountId,
        decimal Debit, decimal Credit, string? Memo);

    /// <summary>The lines of the posted entries of a period that touch one of the accounts (all when null), in the order they were posted.</summary>
    private static async Task<List<EntryLine>> LinesAsync(IAppDbContext db, Books books, IReadOnlyCollection<Guid>? accounts, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var query =
            from l in db.JournalEntryLines.AsNoTracking()
            join j in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals j.Id
            where j.Status == DocumentStatus.Posted && j.EntryDate >= @from && j.EntryDate <= to
            select new { l, j };
        if (accounts is not null)
        {
            query = query.Where(x => accounts.Contains(x.l.AccountId));
        }

        var rows = await query.Select(x => new EntryLine(x.j.Id, x.l.Id, x.l.LineNumber, x.j.EntryDate, x.j.PostedAtUtc, x.j.Number, x.j.Description, x.j.SourceDocumentType, x.l.AccountId,
            x.l.Debit, x.l.Credit, x.l.Memo)).ToListAsync(cancellationToken);
        if (books.Hidden.Count > 0)
        {
            // The text of an entry would give a private expense away as much as its account does.
            var hidden = books.Hidden.ToList();
            var entries = (await db.JournalEntries.AsNoTracking()
                .Where(j => j.EntryDate >= from && j.EntryDate <= to && db.JournalEntryLines.Any(l => l.JournalEntryId == j.Id && hidden.Contains(l.AccountId)))
                .Select(j => j.Id).ToListAsync(cancellationToken)).ToHashSet();
            rows = [.. rows.Select(r => entries.Contains(r.EntryId) ? r with { Description = AccountsAccess.PrivateText, Memo = null } : r)];
        }

        return [.. rows.OrderBy(r => r.Date).ThenBy(r => r.PostedAt).ThenBy(r => r.Number, StringComparer.Ordinal).ThenBy(r => r.LineNumber)];
    }

    private static void Limit(List<EntryLine> lines)
    {
        if (lines.Count > MaxLines)
        {
            throw new AppValidationException($"There are {lines.Count:N0} lines in this period. Choose a shorter one (at most {MaxLines:N0} lines).");
        }
    }

    private static async Task<ReportTable> LedgerAsync(IAppDbContext db, Books books, Guid? accountId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (accountId is not { } id || !books.Accounts.TryGetValue(id, out var account))
        {
            throw new AppValidationException("Choose the account.");
        }

        if (books.Hidden.Contains(id))
        {
            throw new AppValidationException("You may not open the ledger of a private expense.");
        }

        var lines = await LinesAsync(db, books, [id], from, to, cancellationToken);
        Limit(lines);
        var balance = (await Ledger.BalancesAsync(db, from.AddDays(-1), cancellationToken)).GetValueOrDefault(id);
        var rows = new List<object?[]> { new object?[] { null, null, null, $"Balance before {Ledger.Day(from)}", null, null, Side(balance) } };
        foreach (var line in lines)
        {
            balance += line.Debit - line.Credit;
            rows.Add([line.Date.ToDateTime(TimeOnly.MinValue), line.Number, Ledger.SourceName(line.Source), Describe(line), Amount(line.Debit), Amount(line.Credit), Side(balance)]);
        }

        return new ReportTable("General ledger", $"{account.Title} · {Period(from, to)}",
            [
                new("Date", ReportColumnKind.Date), new("Entry"), new("From"), new("Description"), new("Debit", ReportColumnKind.Money), new("Credit", ReportColumnKind.Money), new("Balance"),
            ], rows, ["Total", null, null, null, lines.Sum(l => l.Debit), lines.Sum(l => l.Credit), Side(balance)], null, [0]);
    }

    private static async Task<ReportTable> JournalAsync(IAppDbContext db, Books books, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var lines = await LinesAsync(db, books, null, from, to, cancellationToken);
        Limit(lines);
        var rows = new List<object?[]>();
        Guid? entry = null;
        foreach (var line in lines)
        {
            var first = line.EntryId != entry;
            entry = line.EntryId;
            rows.Add([first ? line.Date.ToDateTime(TimeOnly.MinValue) : null, first ? line.Number : null, (line.Credit > 0 ? "    " : string.Empty) + books.Title(line.AccountId),
                Amount(line.Debit), Amount(line.Credit), first ? Ledger.SourceName(line.Source) : null, first ? line.Description : null]);
        }

        return new ReportTable("Journal", Period(from, to),
            [
                new("Date", ReportColumnKind.Date), new("Entry"), new("Account"), new("Debit", ReportColumnKind.Money), new("Credit", ReportColumnKind.Money), new("From"), new("Description"),
            ], rows, ["Total", null, null, lines.Sum(l => l.Debit), lines.Sum(l => l.Credit), null, null]);
    }

    private static async Task<ReportTable> MoneyBookAsync(IAppDbContext db, Books books, string title, List<LedgerAccount> accounts, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var ids = accounts.Select(a => a.Id).ToList();
        var lines = await LinesAsync(db, books, ids, from, to, cancellationToken);
        Limit(lines);
        var opening = await Ledger.BalancesAsync(db, from.AddDays(-1), cancellationToken);
        var balance = ids.Sum(opening.GetValueOrDefault);
        var rows = new List<object?[]> { new object?[] { null, null, null, null, $"Balance before {Ledger.Day(from)}", null, null, balance } };
        foreach (var line in lines)
        {
            balance += line.Debit - line.Credit;
            rows.Add([line.Date.ToDateTime(TimeOnly.MinValue), line.Number, books.Accounts[line.AccountId].Name, Ledger.SourceName(line.Source), Describe(line), Amount(line.Debit),
                Amount(line.Credit), balance]);
        }

        var closing = accounts.Select(a => (a.Name, Balance: opening.GetValueOrDefault(a.Id) + lines.Where(l => l.AccountId == a.Id).Sum(l => l.Debit - l.Credit)));
        return new ReportTable(title, Period(from, to),
            [
                new("Date", ReportColumnKind.Date), new("Entry"), new("Account"), new("From"), new("Description"), new("In", ReportColumnKind.Money), new("Out", ReportColumnKind.Money),
                new("Balance", ReportColumnKind.Money),
            ], rows, ["Total", null, null, null, null, lines.Sum(l => l.Debit), lines.Sum(l => l.Credit), balance],
            $"On {Ledger.Day(to)}: " + string.Join("; ", closing.Select(c => $"{c.Name} {Ledger.Rs(c.Balance)}")) + ".", [0]);
    }

    private static async Task<ReportTable> ChecksAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var checks = await AccountsChecks.RunAsync(db, organizationId, null, cancellationToken);
        return new ReportTable("Accounts check", "Now", [new("What"), new("Result"), new("In the books", ReportColumnKind.Money), new("In the list", ReportColumnKind.Money), new("Detail")],
            [.. checks.Select(c => new object?[] { c.Name, c.IsOk ? "Agrees" : "DIFFERENT", c.Books, c.List, c.Detail })], null,
            checks.TrueForAll(c => c.IsOk) ? "Everything agrees." : "Something does not agree. Do not close the month, and call support.");
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The rows of a statement, some of them bold.</summary>
    private sealed class Sheet
    {
        public List<object?[]> Rows { get; } = [];
        public List<int> Bold { get; } = [];

        public void Add(params object?[] row) => Rows.Add(row);

        public void AddBold(params object?[] row)
        {
            Bold.Add(Rows.Count);
            Rows.Add(row);
        }
    }

    /// <summary>The period of the same length just before; a whole month or months is compared with the months before.</summary>
    internal static (DateOnly From, DateOnly To) PeriodBefore(DateOnly from, DateOnly to)
    {
        if (from.Day == 1 && to.AddDays(1).Day == 1)
        {
            var months = ((to.Year - from.Year) * 12) + to.Month - from.Month + 1;
            return (from.AddMonths(-months), from.AddDays(-1));
        }

        return (from.AddDays(from.DayNumber - to.DayNumber - 1), from.AddDays(-1));
    }

    private static string Describe(EntryLine line) => line.Memo is null ? line.Description : $"{line.Description} ({line.Memo})";

    private static object? Amount(decimal amount) => amount == 0 ? null : amount;

    private static string Side(decimal net) => net == 0 ? "0.00" : $"{Math.Abs(net).ToString("N2", Invariant)} {(net > 0 ? "Dr" : "Cr")}";

    private static string Period(DateOnly from, DateOnly to) => from == to ? Ledger.Day(from) : $"{Ledger.Day(from)} to {Ledger.Day(to)}";
}

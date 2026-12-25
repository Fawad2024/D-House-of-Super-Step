using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Dashboard;

/// <summary>The operations of <see cref="DashboardAnalysisService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IDashboardAnalysisService
{
    (DateOnly From, DateOnly To) Range(DashboardPeriod period, DateOnly? from = null, DateOnly? to = null);
    Task<DashboardAnalysis> GetAsync(DashboardFilter filter, CancellationToken cancellationToken = default);
}

/// <summary>
/// The dashboard's charts and article analysis. Profit comes from the posted journal entries, as in the accounts. Sales
/// by article, size, colour and so on are added up by the database: one row for each size and colour sold comes back,
/// never the single sales. Sales are after discounts and returns and without sales tax everywhere.
/// </summary>
public sealed class DashboardAnalysisService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, DisplayTimeZone displayTimeZone, IUserContext userContext) : IDashboardAnalysisService
{
    /// <summary>Bars in a ranking; the rest is added up as "Others" where shares matter.</summary>
    public const int RankingSize = 8;

    /// <summary>Articles in the analysis list.</summary>
    public const int ArticleListSize = 100;

    /// <summary>How many days, weeks and months the charts show at least, and how many days at most.</summary>
    public const int MinimumDays = 14;
    public const int MaximumDays = 62;
    public const int MinimumWeeks = 8;
    public const int MinimumMonths = 6;

    /// <summary>The days that decide which sizes are popular.</summary>
    public const int DemandDays = 90;

    /// <summary>A size is popular when at least this many were sold in <see cref="DemandDays"/> days.</summary>
    public const int PopularPieces = 2;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>The first and last day of a choice of the period filter.</summary>
    public (DateOnly From, DateOnly To) Range(DashboardPeriod period, DateOnly? from = null, DateOnly? to = null) =>
        DashboardPeriods.Range(period, DateOnly.FromDateTime(displayTimeZone.ToLocal(Now)), from, to);

    public async Task<DashboardAnalysis> GetAsync(DashboardFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var user = userContext.Demand(Permissions.DashboardView);
        DashboardPeriods.Check(filter.From, filter.To);
        var analysis = new DashboardAnalysis(filter.From, filter.To);
        await using var db = dbFactory.CreateDbContext();
        if (await DashboardScope.FindAsync(db, user.UserId, filter.BranchId, cancellationToken) is not { } scope)
        {
            return analysis;
        }

        analysis = await AddMoneyAsync(db, scope, user, analysis, cancellationToken);
        var sees = new Sees(user.HasPermission(Permissions.DashboardSales), user.HasPermission(Permissions.DashboardGrossProfit), user.HasPermission(Permissions.InventoryViewStock));
        var sold = sees.Sales || sees.Profit ? await SoldAsync(db, scope, filter, cancellationToken) : [];
        var names = await NamesAsync(db, cancellationToken);
        if (sees.Sales)
        {
            analysis = await AddRankingsAsync(db, scope, analysis, sold, names, cancellationToken);
            if (user.HasPermission(Permissions.EmployeesView))
            {
                analysis = analysis with { Employees = await EmployeesAsync(db, scope, filter, cancellationToken) };
            }
        }

        return await AddArticlesAsync(db, scope, analysis, sold, names, sees, cancellationToken);
    }

    private sealed record Sees(bool Sales, bool Profit, bool Stock);

    // ------------------------------------------------------------------ money over time

    private static async Task<DashboardAnalysis> AddMoneyAsync(IAppDbContext db, DashboardScope scope, AuthenticatedUser user, DashboardAnalysis analysis,
        CancellationToken cancellationToken)
    {
        var (sales, gross, net) = (user.HasPermission(Permissions.DashboardSales), user.HasPermission(Permissions.DashboardGrossProfit), user.HasPermission(Permissions.DashboardNetProfit));
        if (!(sales || gross || net))
        {
            return analysis;
        }

        var (from, to) = (analysis.From, analysis.To);
        var days = Buckets.Days(from, to);
        var weeks = Buckets.Weeks(from, to);
        var months = Buckets.Months(from, to);
        var first = new[] { from, days[0].Start, weeks[0].Start, months[0].Start }.Min();
        var accounts = await Ledger.AccountsAsync(db, scope.Context.Organization.Id, cancellationToken);
        var movements = await Ledger.ProfitMovementsAsync(db, first, to, scope.BranchIds, cancellationToken);
        var byDay = movements.GroupBy(m => m.Date).ToDictionary(g => g.Key, g => Ledger.Profit(g, accounts, 0m));

        TrendPoint Point((DateOnly Start, DateOnly End, string Label) bucket)
        {
            var figures = Ledger.Sum(byDay.Where(d => d.Key >= bucket.Start && d.Key <= bucket.End).Select(d => d.Value));
            return new TrendPoint(bucket.Start, bucket.End, bucket.Label, sales ? figures.NetRevenue : null, gross ? figures.GrossProfit : null,
                net ? figures.OperatingExpenses : null, net ? figures.NetProfit : null);
        }

        var total = Ledger.Sum(byDay.Where(d => d.Key >= from).Select(d => d.Value));
        return analysis with
        {
            Sales = sales ? total.NetRevenue : null,
            GrossProfit = gross ? total.GrossProfit : null,
            Expenses = net ? total.OperatingExpenses : null,
            NetProfit = net ? total.NetProfit : null,
            Trend = new DashboardTrend([.. days.Select(Point)], [.. weeks.Select(Point)], [.. months.Select(Point)]),
            ExpenseBreakdown = net ? await ExpensesAsync(db, user, accounts, movements.Where(m => m.Date >= from), cancellationToken) : [],
        };
    }

    /// <summary>Operating expenses by account. The private ones are one line for people who may not see them, as in the accounts.</summary>
    private static async Task<IReadOnlyList<RankedItem>> ExpensesAsync(IAppDbContext db, AuthenticatedUser user, Dictionary<Guid, LedgerAccount> accounts,
        IEnumerable<DayTotal> movements, CancellationToken cancellationToken)
    {
        var hidden = await AccountsAccess.HiddenAccountsAsync(db, user, cancellationToken);
        return WithOthers([.. movements.Where(m => accounts.TryGetValue(m.AccountId, out var a) && a.Group == AccountGroup.OperatingExpenses)
            .GroupBy(m => hidden.Contains(m.AccountId) ? AccountsAccess.PrivateName : accounts[m.AccountId].Name)
            .Select(g => new RankedItem(g.Key, null, null, g.Sum(m => m.Net)))]);
    }

    /// <summary>The days, weeks and months of the charts (pure, so it is unit-tested).</summary>
    internal static class Buckets
    {
        public static List<(DateOnly Start, DateOnly End, string Label)> Days(DateOnly from, DateOnly to)
        {
            var count = Math.Clamp(to.DayNumber - from.DayNumber + 1, MinimumDays, MaximumDays);
            return [.. Enumerable.Range(0, count).Select(i => to.AddDays(i - count + 1)).Select(d => (d, d, d.ToString("dd-MMM", Invariant)))];
        }

        /// <summary>Weeks from Monday; the last one ends with the period.</summary>
        public static List<(DateOnly Start, DateOnly End, string Label)> Weeks(DateOnly from, DateOnly to)
        {
            var last = Monday(to);
            var count = Math.Max((last.DayNumber - Monday(from).DayNumber) / 7 + 1, MinimumWeeks);
            return [.. Enumerable.Range(0, count).Select(i => last.AddDays(7 * (i - count + 1))).Select(d => (d, Earlier(d.AddDays(6), to), d.ToString("dd-MMM", Invariant)))];
        }

        public static List<(DateOnly Start, DateOnly End, string Label)> Months(DateOnly from, DateOnly to)
        {
            var last = new DateOnly(to.Year, to.Month, 1);
            var count = Math.Max((to.Year - from.Year) * 12 + to.Month - from.Month + 1, MinimumMonths);
            return [.. Enumerable.Range(0, count).Select(i => last.AddMonths(i - count + 1)).Select(d => (d, Earlier(d.AddMonths(1).AddDays(-1), to), d.ToString("MMM yy", Invariant)))];
        }

        private static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

        private static DateOnly Earlier(DateOnly a, DateOnly b) => a < b ? a : b;
    }

    // ------------------------------------------------------------------ what was sold

    /// <summary>Sales less returns of one size and colour of an article.</summary>
    private sealed record SoldItem(Guid ProductId, Guid CategoryId, Guid? BrandId, Guid? ColourId, Guid? SizeId, int Pieces, decimal Amount);

    private static async Task<List<SoldItem>> SoldAsync(IAppDbContext db, DashboardScope scope, DashboardFilter filter, CancellationToken cancellationToken)
    {
        var (from, to) = (filter.From, filter.To);
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in db.Sales.AsNoTracking().InBranches(scope.BranchIds) on l.SaleId equals s.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to
            group l by new { v.ProductId, p.CategoryId, p.BrandId, v.ColourId, v.SizeId } into g
            select new { g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.NetAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        var back = await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in db.SaleReturns.AsNoTracking().InBranches(scope.BranchIds) on l.SaleReturnId equals r.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where r.Status == DocumentStatus.Posted && r.BusinessDate >= @from && r.BusinessDate <= to
            group l by new { v.ProductId, p.CategoryId, p.BrandId, v.ColourId, v.SizeId } into g
            select new { g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.RefundAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        return
        [
            .. sold.Select(g => new SoldItem(g.Key.ProductId, g.Key.CategoryId, g.Key.BrandId, g.Key.ColourId, g.Key.SizeId, g.Pieces, g.Amount - g.Tax)),
            .. back.Select(g => new SoldItem(g.Key.ProductId, g.Key.CategoryId, g.Key.BrandId, g.Key.ColourId, g.Key.SizeId, -g.Pieces, g.Tax - g.Amount)),
        ];
    }

    /// <summary>The names used by the rankings: short lists kept by the shop.</summary>
    private sealed record Names(IReadOnlyDictionary<Guid, string> Categories, IReadOnlyDictionary<Guid, string> Brands, IReadOnlyDictionary<Guid, string> Colours,
        IReadOnlyDictionary<Guid, string> Sizes)
    {
        public string? Colour(Guid? id) => id is { } colour ? Colours.GetValueOrDefault(colour) : null;
        public string? Size(Guid? id) => id is { } size ? Sizes.GetValueOrDefault(size) : null;
    }

    private static async Task<Names> NamesAsync(IAppDbContext db, CancellationToken cancellationToken) => new(
        await db.Categories.IgnoreQueryFilters().Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken),
        await db.Brands.IgnoreQueryFilters().Select(b => new { b.Id, b.Name }).ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken),
        await db.Colours.IgnoreQueryFilters().Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken),
        await db.Sizes.IgnoreQueryFilters().Select(s => new { s.Id, s.Label }).ToDictionaryAsync(s => s.Id, s => s.Label, cancellationToken));

    private static async Task<DashboardAnalysis> AddRankingsAsync(IAppDbContext db, DashboardScope scope, DashboardAnalysis analysis, List<SoldItem> sold, Names names,
        CancellationToken cancellationToken)
    {
        List<RankedItem> By(Func<SoldItem, string> name) =>
            [.. sold.GroupBy(name).Select(g => new RankedItem(g.Key, null, g.Sum(s => s.Pieces), g.Sum(s => s.Amount)))];
        var best = sold.GroupBy(s => s.ProductId).Select(g => (g.Key, Pieces: g.Sum(s => s.Pieces), Amount: g.Sum(s => s.Amount))).Where(a => a.Pieces > 0)
            .OrderByDescending(a => a.Pieces).ThenByDescending(a => a.Amount).ThenBy(a => a.Key).Take(RankingSize).ToList();
        var articles = await ArticlesAsync(db, [.. best.Select(a => a.Key)], cancellationToken);
        return analysis with
        {
            Pieces = sold.Sum(s => s.Pieces),
            BestArticles = [.. best.Select(a => new RankedItem(articles[a.Key].Number, articles[a.Key].Name, a.Pieces, a.Amount))],
            Sizes = TopByPieces(By(s => names.Size(s.SizeId) ?? "No size")),
            Colours = TopByPieces(By(s => names.Colour(s.ColourId) ?? "No colour")),
            Categories = WithOthers(By(s => names.Categories.GetValueOrDefault(s.CategoryId) ?? "No category")),
            Brands = WithOthers(By(s => s.BrandId is { } brand ? names.Brands.GetValueOrDefault(brand) ?? "No brand" : "No brand")),
            Payments = await PaymentsAsync(db, scope, analysis, cancellationToken),
        };
    }

    private static List<RankedItem> TopByPieces(IEnumerable<RankedItem> items) =>
        [.. items.Where(i => i.Count > 0).OrderByDescending(i => i.Count).ThenByDescending(i => i.Amount).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Take(RankingSize)];

    /// <summary>The largest amounts first; what does not fit is one last line, so the shares add up.</summary>
    internal static List<RankedItem> WithOthers(IReadOnlyList<RankedItem> items)
    {
        var ordered = items.Where(i => i.Amount != 0 || i.Count is not (null or 0)).OrderByDescending(i => i.Amount).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (ordered.Count <= RankingSize)
        {
            return ordered;
        }

        var rest = ordered.Skip(RankingSize - 1).ToList();
        return [.. ordered.Take(RankingSize - 1), new RankedItem($"Others ({rest.Count})", null, rest[0].Count is null ? null : rest.Sum(i => i.Count ?? 0), rest.Sum(i => i.Amount))];
    }

    /// <summary>How the sales of the period were paid: cash is what was kept after change, and exchanged goods are not money.</summary>
    private static async Task<IReadOnlyList<RankedItem>> PaymentsAsync(IAppDbContext db, DashboardScope scope, DashboardAnalysis period, CancellationToken cancellationToken)
    {
        var sales = db.Sales.AsNoTracking().InBranches(scope.BranchIds).Where(s => s.Status == DocumentStatus.Posted && s.BusinessDate >= period.From && s.BusinessDate <= period.To);
        var paid = await (
            from p in db.SalePayments.AsNoTracking()
            join s in sales on p.SaleId equals s.Id
            where p.Kind != PaymentKind.ExchangeCredit
            group p by new { p.PaymentMethodId, p.Kind } into g
            select new { g.Key.PaymentMethodId, g.Key.Kind, Count = g.Count(), Amount = g.Sum(p => p.Amount) }).ToListAsync(cancellationToken);
        var change = await sales.SumAsync(s => s.ChangeGiven, cancellationToken);
        var methods = await db.PaymentMethods.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var cash = paid.FirstOrDefault(p => p.Kind == PaymentKind.Cash);
        return WithOthers([.. paid.Select(p => new RankedItem(p.PaymentMethodId is { } id ? methods.GetValueOrDefault(id) ?? "Other" : KindName(p.Kind), null, p.Count,
            ReferenceEquals(p, cash) ? p.Amount - change : p.Amount))]);
    }

    private static string KindName(PaymentKind kind) => kind switch
    {
        PaymentKind.GiftCard => "Gift card",
        PaymentKind.CustomerAccount => "Customer account",
        PaymentKind.LoyaltyPoints => "Loyalty points",
        PaymentKind.StoreCredit => "Store credit",
        _ => "Other",
    };

    /// <summary>Sales by the salesperson chosen on the bill; returned items are taken off the person who sold them.</summary>
    private static async Task<IReadOnlyList<RankedItem>> EmployeesAsync(IAppDbContext db, DashboardScope scope, DashboardFilter filter, CancellationToken cancellationToken)
    {
        var (from, to) = (filter.From, filter.To);
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in db.Sales.AsNoTracking().InBranches(scope.BranchIds) on l.SaleId equals s.Id
            where s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to
            group l by s.SalespersonEmployeeId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.NetAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        var back = await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in db.SaleReturns.AsNoTracking().InBranches(scope.BranchIds) on l.SaleReturnId equals r.Id
            join s in db.Sales.AsNoTracking() on r.OriginalSaleId equals s.Id
            where r.Status == DocumentStatus.Posted && r.BusinessDate >= @from && r.BusinessDate <= to
            group l by s.SalespersonEmployeeId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.RefundAmount), Tax = g.Sum(l => l.TaxAmount) }).ToListAsync(cancellationToken);
        var totals = sold.Select(g => (g.Id, g.Pieces, Amount: g.Amount - g.Tax)).Concat(back.Select(g => (g.Id, Pieces: -g.Pieces, Amount: g.Tax - g.Amount)))
            .GroupBy(g => g.Id).Select(g => (Id: g.Key, Pieces: g.Sum(x => x.Pieces), Amount: g.Sum(x => x.Amount))).ToList();
        var ids = totals.Select(t => t.Id).OfType<Guid>().ToList();
        var people = await db.Employees.IgnoreQueryFilters().AsNoTracking().Where(e => ids.Contains(e.Id)).Select(e => new { e.Id, e.FullName, e.Code })
            .ToDictionaryAsync(e => e.Id, cancellationToken);
        var rows = WithOthers([.. totals.Where(t => t.Id is not null).Select(t => new RankedItem(people[t.Id!.Value].FullName, people[t.Id.Value].Code, t.Pieces, t.Amount))]);

        // With nobody chosen on any bill there is nothing to compare.
        if (rows.Count > 0 && totals.FirstOrDefault(t => t.Id is null) is { Pieces: not 0 } none)
        {
            rows.Add(new RankedItem("No salesperson chosen", null, none.Pieces, none.Amount));
        }

        return rows;
    }

    // ------------------------------------------------------------------ articles

    private static async Task<Dictionary<Guid, (string Number, string Name, StockUnit Unit)>> ArticlesAsync(IAppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        (await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.ArticleNumber, p.Name, p.Unit }).ToListAsync(cancellationToken))
        .ToDictionary(p => p.Id, p => (p.ArticleNumber, p.Name, p.Unit));

    private async Task<DashboardAnalysis> AddArticlesAsync(IAppDbContext db, DashboardScope scope, DashboardAnalysis analysis, List<SoldItem> sold, Names names, Sees sees,
        CancellationToken cancellationToken)
    {
        if (sold.Count == 0 && !sees.Stock)
        {
            return analysis;
        }

        var costs = sees.Profit ? await CostsAsync(db, scope, analysis, cancellationToken) : [];
        var sales = sold.GroupBy(s => s.ProductId).ToDictionary(g => g.Key, g => (Pieces: g.Sum(s => s.Pieces), Amount: g.Sum(s => s.Amount), Size: DemandedSize(g, names)));
        var stock = sees.Stock ? await StockAsync(db, scope, cancellationToken) : [];
        var advice = sees.Stock ? await AdviceAsync(db, scope, names, cancellationToken) : [];
        var ids = sales.Keys.Union(stock.Keys).ToList();
        var shown = ids.OrderByDescending(id => sales.GetValueOrDefault(id).Pieces).ThenByDescending(id => advice.GetValueOrDefault(id)?.Pieces ?? 0)
            .ThenByDescending(id => stock.GetValueOrDefault(id)).ThenBy(id => id).Take(ArticleListSize).ToList();
        var highest = sees.Profit && sales.Count > 0 ? sales.Select(s => (Id: s.Key, Profit: s.Value.Amount - costs.GetValueOrDefault(s.Key))).OrderByDescending(p => p.Profit).ThenBy(p => p.Id).First() : default;
        var frequent = sees.Sales ? await FrequentAsync(db, scope, analysis, cancellationToken) : null;
        var articles = await ArticlesAsync(db, [.. shown.Append(highest.Id).Append(frequent?.ProductId ?? Guid.Empty).Distinct()], cancellationToken);
        var days = StockAlertSettings.Default.SlowMovingDays;
        var slow = sees.Stock ? await DashboardStock.Slow(db, scope, Now.AddDays(-days)).FirstOrDefaultAsync(cancellationToken) : null;
        return analysis with
        {
            ArticleCount = ids.Count,
            Articles =
            [
                .. shown.Select(id =>
                {
                    var (article, sale, tip) = (articles[id], sales.GetValueOrDefault(id), advice.GetValueOrDefault(id));
                    return new ArticleRow(id, article.Number, article.Name, article.Unit, sees.Sales ? sale.Pieces : null, sees.Sales ? sale.Amount : null,
                        sees.Profit ? sale.Amount - costs.GetValueOrDefault(id) : null, sees.Sales ? sale.Size : null, sees.Stock ? stock.GetValueOrDefault(id) : null,
                        tip?.Missing, tip?.Pieces ?? 0, tip?.Text);
                }),
            ],
            MostFrequent = frequent is { } f && articles.TryGetValue(f.ProductId, out var often)
                ? new ArticleHighlight(f.ProductId, often.Number, often.Name, $"On {f.Bills:N0} {(f.Bills == 1 ? "bill" : "bills")}") : null,
            HighestProfit = highest.Profit > 0 && articles.TryGetValue(highest.Id, out var top)
                ? new ArticleHighlight(highest.Id, top.Number, top.Name, $"{Ledger.Rs(highest.Profit)} gross profit") : null,
            SlowMoving = slow is null ? null : new ArticleHighlight(slow.ProductId, slow.ArticleNumber, slow.Name, $"{StockUnits.Format(slow.Pieces, slow.Unit)} not sold for {days} days or more"),
        };
    }

    private static string? DemandedSize(IEnumerable<SoldItem> lines, Names names) =>
        lines.Where(l => l.SizeId is not null).GroupBy(l => l.SizeId).Select(g => (Size: names.Size(g.Key), Pieces: g.Sum(l => l.Pieces))).Where(s => s.Pieces > 0)
            .OrderByDescending(s => s.Pieces).ThenBy(s => s.Size, StringComparer.Ordinal).Select(s => $"{s.Size} ({s.Pieces})").FirstOrDefault();

    /// <summary>What the sold articles cost when they left the stock (less what came back): the same value as in the accounts.</summary>
    private static async Task<Dictionary<Guid, decimal>> CostsAsync(IAppDbContext db, DashboardScope scope, DashboardAnalysis period, CancellationToken cancellationToken) =>
        // The kinds of document are told apart here and not by the database: it would then read every sale since the first day.
        (await scope.Movements(db)
            .Where(t => t.BusinessDate >= period.From && t.BusinessDate <= period.To)
            .GroupBy(t => new { t.ProductId, t.SourceDocumentType }).Select(g => new { g.Key.ProductId, g.Key.SourceDocumentType, Value = g.Sum(t => t.ValueChange) }).ToListAsync(cancellationToken))
        .Where(g => g.SourceDocumentType is DocumentType.Sale or DocumentType.SaleReturn)
        .GroupBy(g => g.ProductId).ToDictionary(g => g.Key, g => -g.Sum(x => x.Value));

    /// <summary>Pieces that can be sold now, by article.</summary>
    private static async Task<Dictionary<Guid, int>> StockAsync(IAppDbContext db, DashboardScope scope, CancellationToken cancellationToken) =>
        await (
            from b in scope.Balances(db)
            join v in db.ProductVariants.IgnoreQueryFilters() on b.ProductVariantId equals v.Id
            join p in db.Products on v.ProductId equals p.Id
            where p.IsActive
            group b by v.ProductId into g
            select new { g.Key, Pieces = g.Sum(b => b.QuantityOnHand - b.QuantityReserved) }).ToDictionaryAsync(g => g.Key, g => g.Pieces, cancellationToken);

    private sealed class Frequent
    {
        public Guid ProductId { get; init; }
        public int Bills { get; init; }
    }

    private static Task<Frequent?> FrequentAsync(IAppDbContext db, DashboardScope scope, DashboardAnalysis period, CancellationToken cancellationToken) => (
        from l in db.SaleLines.AsNoTracking()
        join s in db.Sales.AsNoTracking().InBranches(scope.BranchIds) on l.SaleId equals s.Id
        join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
        where s.Status == DocumentStatus.Posted && s.BusinessDate >= period.From && s.BusinessDate <= period.To
        group l by v.ProductId into g
        select new Frequent { ProductId = g.Key, Bills = g.Select(l => l.SaleId).Distinct().Count() })
        .OrderByDescending(f => f.Bills).ThenBy(f => f.ProductId).FirstOrDefaultAsync(cancellationToken);

    /// <summary>The finished popular sizes of an article and what to order.</summary>
    private sealed record Advice(string? Missing, int Pieces, string? Text);

    private async Task<Dictionary<Guid, Advice>> AdviceAsync(IAppDbContext db, DashboardScope scope, Names names, CancellationToken cancellationToken)
    {
        var low = await DashboardStock.Variants(db, scope).Where(v => v.Available <= v.LowAt).ToListAsync(cancellationToken);
        var (demand, month) = (Now.AddDays(-DemandDays), Now.AddDays(-StockAlertSettings.Default.SalesWindowDays));
        var sold = (await scope.Movements(db)
                .Where(t => (t.Type == InventoryTransactionType.Sale || t.Type == InventoryTransactionType.SaleReturn) && t.OccurredAtUtc >= demand)
                .GroupBy(t => t.ProductVariantId)
                .Select(g => new { g.Key, Quarter = -g.Sum(t => t.QuantityChange), Month = -g.Sum(t => t.OccurredAtUtc >= month ? t.QuantityChange : 0) })
                .ToListAsync(cancellationToken))
            .ToDictionary(s => s.Key, s => (s.Quarter, Month: Math.Max(0, s.Month)));
        string Item(VariantStock v) => string.Join(" ", new[] { names.Colour(v.ColourId), names.Size(v.SizeId) }.OfType<string>()) is { Length: > 0 } text ? text : "Standard";
        return low.GroupBy(v => v.ProductId).ToDictionary(g => g.Key, g =>
        {
            var missing = g.Where(v => v.Available <= 0).Select(v => (Item: Item(v), Sold: sold.GetValueOrDefault(v.VariantId).Quarter)).Where(v => v.Sold >= PopularPieces)
                .OrderByDescending(v => v.Sold).ThenBy(v => v.Item, StringComparer.Ordinal).Select(v => v.Item).ToList();
            var order = g.Select(v => (Item: Item(v), Pieces: StockAlertService.Suggest(v.Available, v.InTransit, v.LowAt, v.Maximum, sold.GetValueOrDefault(v.VariantId).Month)))
                .Where(v => v.Pieces > 0).OrderByDescending(v => v.Pieces).ThenBy(v => v.Item, StringComparer.Ordinal).ToList();
            return new Advice(missing.Count == 0 ? null : List(missing), order.Sum(o => o.Pieces),
                order.Count == 0 ? null : $"Order {StockUnits.Format(order.Sum(o => o.Pieces), g.First().Unit)}: {List([.. order.Select(o => $"{o.Pieces} × {o.Item}")])}");
        });
    }

    private static string List(IReadOnlyList<string> items) => items.Count <= 4 ? string.Join(", ", items) : $"{string.Join(", ", items.Take(4))} and {items.Count - 4} more";
}

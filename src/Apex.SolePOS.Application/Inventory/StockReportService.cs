using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Inventory;

public enum ReportColumnKind
{
    Text = 0,
    Number = 1,

    /// <summary>Rupees, two decimals.</summary>
    Money = 2,

    /// <summary>A cost per piece, up to four decimals.</summary>
    UnitCost = 3,
    Date = 4,
    DateTime = 5,

    /// <summary>A percentage, two decimals.</summary>
    Percent = 6,
}

public sealed record ReportColumn(string Name, ReportColumnKind Kind = ReportColumnKind.Text);

/// <summary>A report as a table: the screen shows it in a grid and it can be saved to Excel. Dates are local (Pakistan time).</summary>
/// <param name="BoldRows">Positions of rows that are sub-totals or headings of a statement.</param>
public sealed record ReportTable(string Title, string Subtitle, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<object?[]> Rows, object?[]? Totals = null,
    string? Note = null, IReadOnlyList<int>? BoldRows = null);

public enum StockReportKind
{
    ArticleStock = 0,
    SizeStock = 1,
    ColourStock = 2,
    WarehouseStock = 3,
    Movements = 4,
    Valuation = 5,
    DamagedStock = 6,
    DeadStock = 7,
    Ageing = 8,
    Reorder = 9,
    Reconciliation = 10,
}

public sealed record StockReportQuery(StockReportKind Kind, Guid? WarehouseId = null, DateOnly? From = null, DateOnly? To = null, string? Search = null,
    StockAlertSettings? Settings = null);

/// <summary>One check of the inventory reconciliation that did not agree.</summary>
public sealed record ReconciliationIssue(string Check, string Item, string Location, decimal Expected, decimal Actual)
{
    public decimal Difference => Actual - Expected;
}

/// <summary>
/// Ledger against balances against the accounts: the quantities and values of the stock ledger must add up to every
/// balance; the value of all stock must equal the Inventory account and the value on the way the Goods in transit
/// account.
/// </summary>
public sealed record InventoryReconciliation(int BalancesChecked, int LedgerRows, decimal StockValue, decimal InTransitValue, decimal AccountsInventory,
    decimal AccountsInTransit, IReadOnlyList<ReconciliationIssue> Issues)
{
    public bool LedgerMatchesBalances => Issues.All(i => i.Check is not ("Quantity" or "Value"));
    public bool AccountsMatchStock => AccountsInventory == StockValue && AccountsInTransit == InTransitValue;
    public bool IsBalanced => Issues.Count == 0;
}

/// <summary>The operations of <see cref="StockReportService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IStockReportService
{
    Task<ReportTable> RunAsync(StockReportQuery query, CancellationToken cancellationToken = default);
    Task ExportAsync(StockReportQuery query, Stream destination, CancellationToken cancellationToken = default);
    Task<InventoryReconciliation> ReconcileAsync(CancellationToken cancellationToken = default);
}

/// <summary>Stock reports for this branch (one location or all), and the reconciliation of the stock ledger.</summary>
public sealed class StockReportService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    IReportExporter exporter,
    ILogger<StockReportService> logger) : IStockReportService
{
    public const int MaxMovementRows = 20_000;

    public static IReadOnlyList<(StockReportKind Kind, string Name, string Description)> Catalog { get; } =
    [
        (StockReportKind.ArticleStock, "Article-wise stock", "Pieces of every article: available, reserved, damaged, on the way."),
        (StockReportKind.SizeStock, "Size-wise stock", "Pieces of each size across all articles."),
        (StockReportKind.ColourStock, "Colour-wise stock", "Pieces of each colour across all articles."),
        (StockReportKind.WarehouseStock, "Location stock", "What each shop and store room holds."),
        (StockReportKind.Movements, "Stock movement history", "Every stock movement in a period, with document, user and reason."),
        (StockReportKind.Valuation, "Inventory valuation", "Stock at average cost, by article, colour and size."),
        (StockReportKind.DamagedStock, "Damaged stock", "Damaged pieces waiting to be repaired or written off."),
        (StockReportKind.DeadStock, "Dead and slow-moving stock", "Stock that has not sold for a long time."),
        (StockReportKind.Ageing, "Stock ageing", "How long stock has been in the location, in age bands."),
        (StockReportKind.Reorder, "Reorder report", "Sizes at or below their low-stock level and how many to order."),
        (StockReportKind.Reconciliation, "Stock reconciliation", "Checks that the stock ledger, the balances and the accounts agree."),
    ];

    public static string NameOf(StockReportKind kind) => Catalog.First(c => c.Kind == kind).Name;

    /// <summary>Reports that show money only to people who may see purchase costs.</summary>
    public static bool NeedsCost(StockReportKind kind) => kind is StockReportKind.Valuation or StockReportKind.Reconciliation;

    public async Task<ReportTable> RunAsync(StockReportQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = userContext.HasPermission(Permissions.DashboardPurchaseCosts);
        if (NeedsCost(query.Kind) && !canSeeCost)
        {
            userContext.Demand(Permissions.DashboardPurchaseCosts);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var scope = await StockSnapshot.ScopeAsync(db, query.WarehouseId, cancellationToken);
        var place = query.WarehouseId is null ? "All locations of this branch" : scope.Values.Single();
        var asAt = $"{place} · as at {displayTimeZone.Format(now)}";
        switch (query.Kind)
        {
            case StockReportKind.Movements:
                return await MovementsAsync(db, query, scope, place, canSeeCost, now, cancellationToken);
            case StockReportKind.Reconciliation:
                return ReconciliationTable(await ReconcileAsync(db, cancellationToken), displayTimeZone.Format(now));
        }

        var rows = await StockSnapshot.LoadAsync(db, scope, cancellationToken);
        rows = Filter(rows, query.Search);
        switch (query.Kind)
        {
            case StockReportKind.DeadStock:
            case StockReportKind.Reorder:
                var settings = query.Settings ?? StockAlertSettings.Default;
                var sales = await StockSnapshot.SalesAsync(db, scope.Keys, now.AddDays(-settings.SalesWindowDays), cancellationToken);
                var alerts = StockAlertService.Build(rows, sales, settings, now, canSeeCost);
                return query.Kind == StockReportKind.DeadStock ? DeadStock(alerts, asAt, settings, canSeeCost) : Reorder(alerts, rows, asAt);
            default:
                return Snapshot(query.Kind, rows.Where(r => r.WarehouseId != Guid.Empty).ToList(), asAt, canSeeCost, now);
        }
    }

    /// <summary>Saves a report as an Excel workbook.</summary>
    public async Task ExportAsync(StockReportQuery query, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        userContext.Demand(Permissions.DataExport);
        var report = await RunAsync(query, cancellationToken);
        exporter.Write(report, destination);
        logger.LogInformation("{User} exported the {Report} report ({Rows} rows)", userContext.CurrentUser?.Username, report.Title, report.Rows.Count);
    }

    /// <summary>Checks the stock ledger against the balances and the accounts for the whole business.</summary>
    public async Task<InventoryReconciliation> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        userContext.Demand(Permissions.DashboardPurchaseCosts);
        await using var db = dbFactory.CreateDbContext();
        return await ReconcileAsync(db, cancellationToken);
    }

    internal static async Task<InventoryReconciliation> ReconcileAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var ledger = await db.InventoryTransactions.AsNoTracking()
            .GroupBy(t => new { t.WarehouseId, t.ProductVariantId, t.State })
            .Select(g => new { g.Key.WarehouseId, g.Key.ProductVariantId, g.Key.State, Quantity = g.Sum(t => t.QuantityChange), Value = g.Sum(t => t.ValueChange), Rows = g.Count() })
            .ToListAsync(cancellationToken);
        var balances = await db.InventoryBalances.AsNoTracking()
            .Select(b => new { b.WarehouseId, b.ProductVariantId, b.QuantityOnHand, b.QuantityDamaged, b.QuantityInTransit, b.StockValue })
            .ToListAsync(cancellationToken);
        var names = await db.Warehouses.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, cancellationToken);
        var variantIds = balances.Select(b => b.ProductVariantId).Union(ledger.Select(l => l.ProductVariantId)).ToList();
        var variants = await InventoryPoster.VariantInfoAsync(db, variantIds, cancellationToken);
        string Item(Guid id) => variants.GetValueOrDefault(id)?.Describe() ?? id.ToString();

        var issues = new List<ReconciliationIssue>();
        var keys = balances.Select(b => (b.WarehouseId, b.ProductVariantId)).Union(ledger.Select(l => (l.WarehouseId, l.ProductVariantId))).ToList();
        var byKey = ledger.ToLookup(l => (l.WarehouseId, l.ProductVariantId));
        var balanceByKey = balances.ToDictionary(b => (b.WarehouseId, b.ProductVariantId));
        foreach (var key in keys)
        {
            var rows = byKey[key].ToList();
            var balance = balanceByKey.GetValueOrDefault(key);
            var location = names.GetValueOrDefault(key.WarehouseId) ?? string.Empty;
            foreach (var state in Enum.GetValues<StockState>())
            {
                var expected = rows.Where(r => r.State == state).Sum(r => r.Quantity);
                var actual = state switch
                {
                    StockState.Good => balance?.QuantityOnHand ?? 0,
                    StockState.Damaged => balance?.QuantityDamaged ?? 0,
                    _ => balance?.QuantityInTransit ?? 0,
                };
                if (expected != actual)
                {
                    issues.Add(new ReconciliationIssue("Quantity", $"{Item(key.ProductVariantId)} ({StockService.Describe(state).ToLowerInvariant()})", location, expected, actual));
                }
            }

            var value = rows.Where(r => r.State != StockState.InTransit).Sum(r => r.Value);
            if (value != (balance?.StockValue ?? 0))
            {
                issues.Add(new ReconciliationIssue("Value", Item(key.ProductVariantId), location, value, balance?.StockValue ?? 0));
            }
        }

        var stockValue = balances.Sum(b => b.StockValue);
        var inTransit = ledger.Where(l => l.State == StockState.InTransit).Sum(l => l.Value);
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.OrganizationId == organizationId && (a.Code == SystemAccounts.Inventory || a.Code == SystemAccounts.GoodsInTransit))
            .Select(a => new { a.Id, a.Code }).ToListAsync(cancellationToken);
        var accountIds = accounts.Select(a => a.Id).ToList();
        var totals = await db.JournalEntryLines.AsNoTracking()
            .Where(l => accountIds.Contains(l.AccountId) && db.JournalEntries.Any(j => j.Id == l.JournalEntryId && j.Status == DocumentStatus.Posted))
            .GroupBy(l => l.AccountId)
            .Select(g => new { AccountId = g.Key, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) })
            .ToListAsync(cancellationToken);
        decimal Balance(string code) => accounts.Where(a => a.Code == code).Sum(a => totals.Where(t => t.AccountId == a.Id).Sum(t => t.Debit - t.Credit));
        var glInventory = Balance(SystemAccounts.Inventory);
        var glTransit = Balance(SystemAccounts.GoodsInTransit);
        if (glInventory != stockValue)
        {
            issues.Add(new ReconciliationIssue("Accounts", "Inventory account against the value of all stock", "All locations", stockValue, glInventory));
        }

        if (glTransit != inTransit)
        {
            issues.Add(new ReconciliationIssue("Accounts", "Goods in transit account against the value of stock on the way", "All locations", inTransit, glTransit));
        }

        return new InventoryReconciliation(keys.Count, ledger.Sum(l => l.Rows), stockValue, inTransit, glInventory, glTransit, issues);
    }

    private static List<StockRow> Filter(List<StockRow> rows, string? search)
    {
        var text = search?.Trim();
        return string.IsNullOrEmpty(text)
            ? rows
            : [.. rows.Where(r => r.ArticleNumber.Contains(text, StringComparison.OrdinalIgnoreCase) || r.ProductName.Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Category.Contains(text, StringComparison.OrdinalIgnoreCase) || (r.Brand?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))];
    }

    private ReportTable Snapshot(StockReportKind kind, List<StockRow> rows, string asAt, bool canSeeCost, DateTime now)
    {
        var name = NameOf(kind);
        switch (kind)
        {
            case StockReportKind.ArticleStock:
            {
                var columns = Columns(canSeeCost, ["Article", "Name", "Category", "Brand"], ["Available", "Reserved", "Damaged", "On the way", "Total"],
                    [new("Retail price", ReportColumnKind.Money)], [new("Average cost", ReportColumnKind.UnitCost), new("Stock value", ReportColumnKind.Money)]);
                var data = rows.Ordered().GroupBy(r => r.ProductId).Select(g =>
                {
                    var r = g.First();
                    var owned = g.Sum(x => x.Owned);
                    return Row(canSeeCost, [r.ArticleNumber, r.ProductName, r.Category, r.Brand], Counts(g), [g.Max(x => x.SalePrice)],
                        [owned > 0 ? Money.RoundUnitCost(g.Sum(x => x.Value) / owned) : null, g.Sum(x => x.Value)]);
                }).ToList();
                return new ReportTable(name, asAt, columns, data, Totals(columns, data));
            }

            case StockReportKind.SizeStock:
            case StockReportKind.ColourStock:
            {
                var bySize = kind == StockReportKind.SizeStock;
                var columns = Columns(canSeeCost, [bySize ? "Size" : "Colour", "Articles"], ["Available", "Reserved", "Damaged", "On the way", "Total"], [],
                    [new("Stock value", ReportColumnKind.Money)]);
                var groups = bySize
                    ? rows.GroupBy(r => r.SizeText).OrderBy(g => g.Min(r => r.Size is null ? int.MaxValue : r.SizeOrder)).ThenBy(g => g.Key, StringComparer.CurrentCulture)
                    : rows.GroupBy(r => r.ColourText).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);
                var data = groups.Select(g => Row(canSeeCost, [g.Key, g.Select(r => r.ProductId).Distinct().Count()], Counts(g), [], [g.Sum(r => r.Value)]))
                    .ToList();
                return new ReportTable(name, asAt, columns, data, Totals(columns, data, skip: 2));
            }

            case StockReportKind.WarehouseStock:
            {
                var columns = Columns(canSeeCost, ["Location", "Articles"], ["Available", "Reserved", "Damaged", "On the way", "Total"], [],
                    [new("Stock value", ReportColumnKind.Money)]);
                var data = rows.GroupBy(r => r.Warehouse).OrderBy(g => g.Key, StringComparer.CurrentCulture)
                    .Select(g => Row(canSeeCost, [g.Key, g.Where(r => r.Owned + r.InTransit != 0).Select(r => r.ProductId).Distinct().Count()],
                        Counts(g), [], [g.Sum(r => r.Value)]))
                    .ToList();
                return new ReportTable(name, asAt, columns, data, Totals(columns, data, skip: 2));
            }

            case StockReportKind.Valuation:
            {
                var columns = new List<ReportColumn>
                {
                    new("Article"), new("Name"), new("Colour / size"), new("Location"), new("Good", ReportColumnKind.Number), new("Damaged", ReportColumnKind.Number),
                    new("Average cost", ReportColumnKind.UnitCost), new("Stock value", ReportColumnKind.Money),
                };
                var data = rows.Where(r => r.Owned != 0 || r.Value != 0).Ordered()
                    .Select(r => new object?[] { r.ArticleNumber, r.ProductName, r.Variant, r.Warehouse, r.OnHand, r.Damaged, r.AverageCost, r.Value }).ToList();
                var totals = Totals(columns, data);
                totals![6] = null;
                return new ReportTable(name, asAt, columns, data, totals, "Stock is valued at moving weighted-average cost. Pieces on the way are valued on their transfer.");
            }

            case StockReportKind.DamagedStock:
            {
                var columns = Columns(canSeeCost, ["Article", "Name", "Colour / size", "Location"], ["Damaged"], [], [new("Value", ReportColumnKind.Money)]);
                var data = rows.Where(r => r.Damaged > 0).Ordered()
                    .Select(r => Row(canSeeCost, [r.ArticleNumber, r.ProductName, r.Variant, r.Warehouse], [r.Damaged], [],
                        [r.Owned > 0 ? Money.Round(r.Damaged * r.AverageCost) : 0m])).ToList();
                return new ReportTable(name, asAt, columns, data, Totals(columns, data));
            }

            case StockReportKind.Ageing:
            {
                var columns = Columns(canSeeCost, ["Article", "Name", "Colour / size", "Location"], ["Pieces", "Days"], [new("Age band"), new("Last arrived", ReportColumnKind.Date)],
                    [new("Stock value", ReportColumnKind.Money)]);
                var data = rows.Where(r => r.Owned > 0).Ordered().Select(r =>
                {
                    var days = r.LastReceivedAtUtc is { } at ? (int)Math.Floor((now - at).TotalDays) : (int?)null;
                    return Row(canSeeCost, [r.ArticleNumber, r.ProductName, r.Variant, r.Warehouse], [r.Owned, days],
                        [AgeBand(days), r.LastReceivedAtUtc is { } t ? displayTimeZone.ToLocal(t).Date : null], [r.Value]);
                }).ToList();
                var totals = Totals(columns, data);
                totals![5] = null;
                var summary = data.GroupBy(d => (string?)d[6]).Select(g => $"{g.Key}: {g.Sum(d => (int)d[4]!):N0}").ToList();
                return new ReportTable(name, asAt, columns, data, totals, "Age counts from the last time pieces arrived in the location. " + string.Join(" · ", summary));
            }

            default:
                throw new AppValidationException("Choose a report.");
        }
    }

    private static string AgeBand(int? days) => days switch
    {
        null => "Unknown",
        <= 30 => "0–30 days",
        <= 60 => "31–60 days",
        <= 90 => "61–90 days",
        <= 180 => "91–180 days",
        _ => "Over 180 days",
    };

    private static ReportTable DeadStock(List<StockAlert> alerts, string asAt, StockAlertSettings settings, bool canSeeCost)
    {
        var columns = Columns(canSeeCost, ["Article", "Name", "Colour / size", "Status"], ["Pieces", "Days without a sale"], [], [new("Stock value", ReportColumnKind.Money)]);
        var data = alerts.Where(a => a.Kind is StockAlertKind.DeadStock or StockAlertKind.SlowMoving)
            .OrderByDescending(a => a.DaysWithoutSale)
            .Select(a => Row(canSeeCost, [a.ArticleNumber, a.ProductName, a.Item, a.KindText], [a.Quantity, a.DaysWithoutSale], [], [a.Value])).ToList();
        var totals = Totals(columns, data);
        totals![5] = null;
        return new ReportTable(NameOf(StockReportKind.DeadStock), asAt, columns, data, totals,
            $"Dead stock: not sold for {settings.DeadStockDays} days or more. Slow-moving: {settings.SlowMovingDays} days or more. Counted from the last sale, or from when it arrived if it never sold.");
    }

    private static ReportTable Reorder(List<StockAlert> alerts, List<StockRow> rows, string asAt)
    {
        var columns = new List<ReportColumn>
        {
            new("Article"), new("Name"), new("Colour / size"), new("Available", ReportColumnKind.Number), new("On the way", ReportColumnKind.Number),
            new("Low at", ReportColumnKind.Number), new("Order", ReportColumnKind.Number), new("Note"),
        };
        var transit = rows.GroupBy(r => r.VariantId).ToDictionary(g => g.Key, g => g.Sum(r => r.InTransit));
        var data = alerts.Where(a => a.Kind == StockAlertKind.Reorder)
            .Select(a => new object?[] { a.ArticleNumber, a.ProductName, a.Item, a.Quantity, transit.GetValueOrDefault(a.VariantId ?? Guid.Empty), a.Limit, a.Suggested, a.Message })
            .ToList();
        var totals = new object?[columns.Count];
        totals[0] = "Total";
        totals[6] = data.Sum(d => (int)d[6]!);
        return new ReportTable(NameOf(StockReportKind.Reorder), asAt, columns, data, totals,
            "Suggested order: enough to reach the maximum stock level, or without one twice the low-stock level (or the pieces sold in the last 30 days if more), less what is in stock and on the way.");
    }

    private async Task<ReportTable> MovementsAsync(IAppDbContext db, StockReportQuery query, IReadOnlyDictionary<Guid, string> scope, string place, bool canSeeCost,
        DateTime now, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(displayTimeZone.ToLocal(now));
        var to = query.To ?? today;
        var from = query.From ?? to.AddDays(-30);
        if (from > to)
        {
            throw new AppValidationException("The start date must be on or before the end date.");
        }

        var startUtc = displayTimeZone.LocalDayToUtcRange(from).StartUtc;
        var endUtc = displayTimeZone.LocalDayToUtcRange(to).EndUtc;
        var ids = scope.Keys.ToList();
        var transactions = db.InventoryTransactions.AsNoTracking().Where(t => ids.Contains(t.WarehouseId) && t.OccurredAtUtc >= startUtc && t.OccurredAtUtc < endUtc);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var products = ProductService.Matching(db, db.Products.IgnoreQueryFilters().AsNoTracking(), query.Search).Select(p => p.Id).Take(500);
            transactions = transactions.Where(t => products.Contains(t.ProductId));
        }

        var list = await transactions.OrderBy(t => t.OccurredAtUtc).ThenBy(t => t.Id).Take(MaxMovementRows + 1)
            .Select(t => new
            {
                t.OccurredAtUtc, t.Type, t.State, t.SourceDocumentNumber, t.ProductVariantId, t.WarehouseId, t.QuantityChange, t.BalanceAfter, t.UnitCost, t.ValueChange,
                t.Reason,
                User = db.Users.Where(u => u.Id == t.UserId).Select(u => u.DisplayName).FirstOrDefault(),
                ApprovedBy = db.Users.Where(u => u.Id == t.ApprovedByUserId).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var truncated = list.Count > MaxMovementRows;
        if (truncated)
        {
            list.RemoveAt(list.Count - 1);
        }

        var variants = await InventoryPoster.VariantInfoAsync(db, list.Select(t => t.ProductVariantId).Distinct().ToList(), cancellationToken);
        var columns = new List<ReportColumn>
        {
            new("Date and time", ReportColumnKind.DateTime), new("Document"), new("Movement"), new("Article"), new("Colour / size"), new("Location"), new("Stock"),
            new("Quantity", ReportColumnKind.Number), new("Balance after", ReportColumnKind.Number),
        };
        if (canSeeCost)
        {
            columns.Add(new("Unit cost", ReportColumnKind.UnitCost));
            columns.Add(new("Value", ReportColumnKind.Money));
        }

        columns.AddRange([new("By"), new("Approved by"), new("Reason")]);
        var data = list.Select(t =>
        {
            var v = variants.GetValueOrDefault(t.ProductVariantId);
            var row = new List<object?>
            {
                displayTimeZone.ToLocal(t.OccurredAtUtc), t.SourceDocumentNumber, StockService.Describe(t.Type), v?.ArticleNumber, v?.Label,
                scope.GetValueOrDefault(t.WarehouseId), StockService.Describe(t.State), t.QuantityChange, t.BalanceAfter,
            };
            if (canSeeCost)
            {
                row.Add(t.UnitCost);
                row.Add(t.ValueChange);
            }

            row.AddRange([t.User, t.ApprovedBy, t.Reason]);
            return row.ToArray();
        }).ToList();
        var subtitle = $"{place} · {from:dd-MMM-yyyy} to {to:dd-MMM-yyyy}" + (string.IsNullOrWhiteSpace(query.Search) ? string.Empty : $" · \"{query.Search.Trim()}\"");
        return new ReportTable(NameOf(StockReportKind.Movements), subtitle, columns, data, null,
            truncated ? $"Only the first {MaxMovementRows:N0} movements are shown. Choose a shorter period or an article." : null);
    }

    private static ReportTable ReconciliationTable(InventoryReconciliation result, string asAt)
    {
        var columns = new List<ReportColumn>
        {
            new("Check"), new("Item"), new("Location"), new("Expected", ReportColumnKind.Money), new("Found", ReportColumnKind.Money),
            new("Difference", ReportColumnKind.Money),
        };
        var data = new List<object?[]>
        {
            new object?[] { "Accounts", "Inventory account against the value of all stock", "All locations", result.StockValue, result.AccountsInventory,
                result.AccountsInventory - result.StockValue },
            new object?[] { "Accounts", "Goods in transit account against the value of stock on the way", "All locations", result.InTransitValue, result.AccountsInTransit,
                result.AccountsInTransit - result.InTransitValue },
        };
        data.AddRange(result.Issues.Where(i => i.Check != "Accounts").Select(i => new object?[] { i.Check, i.Item, i.Location, i.Expected, i.Actual, i.Difference }));
        var note = result.IsBalanced
            ? $"Everything agrees: {result.LedgerRows:N0} ledger rows add up to all {result.BalancesChecked:N0} balances, and the accounts match the stock."
            : $"{result.Issues.Count} difference(s) found. The ledger is the record of what happened; report differences to Apex support.";
        return new ReportTable(NameOf(StockReportKind.Reconciliation), $"Whole business · as at {asAt}", columns, data, null, note);
    }

    private static int[] Counts(IEnumerable<StockRow> rows)
    {
        var list = rows as IReadOnlyCollection<StockRow> ?? [.. rows];
        var available = list.Sum(r => r.Available);
        var reserved = list.Sum(r => r.Reserved);
        var damaged = list.Sum(r => r.Damaged);
        return [available, reserved, damaged, list.Sum(r => r.InTransit), available + reserved + damaged];
    }

    private static List<ReportColumn> Columns(bool canSeeCost, string[] text, string[] numbers, ReportColumn[] more, ReportColumn[] cost)
    {
        var columns = text.Select(t => new ReportColumn(t, t == "Articles" ? ReportColumnKind.Number : ReportColumnKind.Text)).ToList();
        columns.AddRange(numbers.Select(n => new ReportColumn(n, ReportColumnKind.Number)));
        columns.AddRange(more);
        if (canSeeCost)
        {
            columns.AddRange(cost);
        }

        return columns;
    }

    private static object?[] Row(bool canSeeCost, object?[] text, IEnumerable<int?> numbers, object?[] more, object?[] cost) =>
        [.. text, .. numbers.Cast<object?>(), .. more, .. canSeeCost ? cost : []];

    private static object?[] Row(bool canSeeCost, object?[] text, int[] numbers, object?[] more, object?[] cost) =>
        Row(canSeeCost, text, numbers.Select(n => (int?)n), more, cost);

    /// <summary>Totals of the quantity and money columns (not of costs per piece, prices or dates).</summary>
    private static object?[]? Totals(IReadOnlyList<ReportColumn> columns, IReadOnlyList<object?[]> rows, int skip = 0)
    {
        var totals = new object?[columns.Count];
        totals[0] = "Total";
        for (var i = 1; i < columns.Count; i++)
        {
            if (i < skip && columns[i].Kind == ReportColumnKind.Number)
            {
                continue;
            }

            totals[i] = columns[i] switch
            {
                { Kind: ReportColumnKind.Number } => rows.Sum(r => r[i] is int n ? n : 0),
                { Kind: ReportColumnKind.Money, Name: not ("Retail price") } => rows.Sum(r => r[i] is decimal d ? d : 0m),
                _ => null,
            };
        }

        return totals;
    }
}

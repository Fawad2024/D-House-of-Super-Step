using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Reports;

/// <summary>The stock reports that were not on the Stock page: available stock, the size and colour matrix, fast movers and count differences.</summary>
internal static class InventoryReports
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static string AsAt(IReadOnlyDictionary<Guid, string> scope, Guid? locationId, DateTime nowUtc, DisplayTimeZone timeZone) =>
        $"{(locationId is null ? "All locations of this branch" : scope.Values.Single())} · as at {timeZone.Format(nowUtc)}";

    public static async Task<ReportTable> AvailableAsync(IAppDbContext db, Guid? locationId, DateTime nowUtc, DisplayTimeZone timeZone, CancellationToken cancellationToken)
    {
        var scope = await StockSnapshot.ScopeAsync(db, locationId, cancellationToken);
        var stock = (await StockSnapshot.LoadAsync(db, scope, cancellationToken)).Where(r => r.Available > 0).Ordered().ToList();
        var rows = stock.Select(r => (object?[])[r.ArticleNumber, r.ProductName, r.Category, r.Brand, r.Colour, r.Size, r.Width, r.Warehouse, r.Available, r.SalePrice]).ToList();
        return new ReportTable("Available stock", AsAt(scope, locationId, nowUtc, timeZone),
            [new("Article"), new("Name"), new("Category"), new("Brand"), new("Colour"), new("Size"), new("Width"), new("Location"), new("Available", ReportColumnKind.Number),
                new("Sale price", ReportColumnKind.Money)],
            rows, [$"{rows.Count} sizes", null, null, null, null, null, null, null, stock.Sum(r => r.Available), null],
            "Pieces that can be sold: on the shelf, less pieces kept for held bills. Damaged pieces are not counted.");
    }

    /// <summary>One row for each article and colour, one column for each size, with the pieces available; a dash where the article has no such size.</summary>
    public static async Task<ReportTable> MatrixAsync(IAppDbContext db, Guid? locationId, DateTime nowUtc, DisplayTimeZone timeZone, CancellationToken cancellationToken)
    {
        var scope = await StockSnapshot.ScopeAsync(db, locationId, cancellationToken);
        var stock = (await StockSnapshot.LoadAsync(db, scope, cancellationToken)).Where(r => r.IsActive).ToList();

        // Articles with nothing left anywhere are left out; their colours without stock are kept, to show what is missing.
        var withStock = stock.GroupBy(r => r.ProductId).Where(g => g.Sum(r => r.Available) > 0).Select(g => g.Key).ToHashSet();
        stock = [.. stock.Where(r => withStock.Contains(r.ProductId))];
        var sizes = stock.GroupBy(r => r.SizeText).Select(g => (Label: g.Key, Order: g.Min(r => r.Size is null ? int.MaxValue : r.SizeOrder)))
            .OrderBy(s => s.Order).ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase).Select(s => s.Label).ToList();
        var rows = new List<object?[]>();
        foreach (var line in stock.Ordered().GroupBy(r => (r.ProductId, r.ColourText)))
        {
            var row = new object?[4 + sizes.Count];
            var first = line.First();
            (row[0], row[1], row[2]) = (first.ArticleNumber, first.ProductName, first.ColourText);
            foreach (var size in line.GroupBy(r => r.SizeText))
            {
                row[3 + sizes.IndexOf(size.Key)] = size.Sum(r => r.Available);
            }

            row[^1] = line.Sum(r => r.Available);
            rows.Add(row);
        }

        var totals = new object?[4 + sizes.Count];
        totals[0] = $"{rows.Count} lines";
        for (var c = 3; c < totals.Length; c++)
        {
            totals[c] = rows.Sum(r => (int?)r[c] ?? 0);
        }

        return new ReportTable("Size and colour matrix", AsAt(scope, locationId, nowUtc, timeZone),
            [new("Article"), new("Name"), new("Colour"), .. sizes.Select(s => new ReportColumn(s, ReportColumnKind.Number)), new("Total", ReportColumnKind.Number)],
            rows, totals, "Pieces available in each size. An empty cell means the article is not made in that size and colour; 0 means it is sold out.");
    }

    /// <summary>The articles that sold most in the period, with the stock left and how many days it lasts at that speed.</summary>
    public static async Task<ReportTable> FastMovingAsync(IAppDbContext db, Guid? locationId, DateOnly from, DateOnly to, ItemFilter filter, CancellationToken cancellationToken)
    {
        var scope = await StockSnapshot.ScopeAsync(db, locationId, cancellationToken);
        var places = scope.Keys.ToList();
        var (article, category) = (filter.NormalizedArticle, filter.CategoryId);
        var sold = await (
            from l in db.SaleLines.AsNoTracking()
            join s in db.Sales.AsNoTracking() on l.SaleId equals s.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to && places.Contains(s.WarehouseId)
                && (article == null || p.NormalizedArticleNumber == article) && (category == null || p.CategoryId == category)
            group l by v.ProductId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity), Bills = g.Select(l => l.SaleId).Distinct().Count() }).ToListAsync(cancellationToken);
        var back = await (
            from l in db.SaleReturnLines.AsNoTracking()
            join r in db.SaleReturns.AsNoTracking() on l.SaleReturnId equals r.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            where r.Status == DocumentStatus.Posted && r.BusinessDate >= @from && r.BusinessDate <= to && places.Contains(r.WarehouseId)
            group l by v.ProductId into g
            select new { Id = g.Key, Pieces = g.Sum(l => l.Quantity) }).ToDictionaryAsync(g => g.Id, g => g.Pieces, cancellationToken);
        var ids = sold.Select(s => s.Id).ToList();
        var stock = await (
            from b in db.InventoryBalances.AsNoTracking()
            join v in db.ProductVariants.IgnoreQueryFilters() on b.ProductVariantId equals v.Id
            where places.Contains(b.WarehouseId) && ids.Contains(v.ProductId)
            group b by v.ProductId into g
            select new { Id = g.Key, Available = g.Sum(b => b.QuantityOnHand - b.QuantityReserved) }).ToDictionaryAsync(g => g.Id, g => g.Available, cancellationToken);
        var articles = await (
            from p in db.Products.IgnoreQueryFilters().AsNoTracking()
            join c in db.Categories.IgnoreQueryFilters() on p.CategoryId equals c.Id
            where ids.Contains(p.Id)
            select new { p.Id, p.ArticleNumber, p.Name, Category = c.Name }).ToDictionaryAsync(p => p.Id, cancellationToken);
        var days = to.DayNumber - from.DayNumber + 1;
        var rows = sold.Select(s => (Net: s.Pieces - back.GetValueOrDefault(s.Id), s))
            .Where(x => x.Net > 0).OrderByDescending(x => x.Net).ThenBy(x => articles[x.s.Id].ArticleNumber, StringComparer.Ordinal)
            .Select(x =>
            {
                var a = articles[x.s.Id];
                var left = stock.GetValueOrDefault(x.s.Id);
                var perDay = Math.Round((decimal)x.Net / days, 2, MidpointRounding.AwayFromZero);
                return (object?[])[a.ArticleNumber, a.Name, a.Category, x.Net, x.s.Bills, perDay, left, perDay == 0 ? null : (int)Math.Floor(left / perDay)];
            }).ToList();
        return new ReportTable("Fast-moving stock", $"{from.ToString("dd-MMM-yyyy", Invariant)} to {to.ToString("dd-MMM-yyyy", Invariant)}",
            [new("Article"), new("Name"), new("Category"), new("Pieces sold", ReportColumnKind.Number), new("Bills", ReportColumnKind.Number),
                new("Pieces a day", ReportColumnKind.UnitCost), new("Available now", ReportColumnKind.Number), new("Days of stock left", ReportColumnKind.Number)],
            rows, [$"{rows.Count} articles", null, null, rows.Sum(r => (int)r[3]!), null, null, rows.Sum(r => (int)r[6]!), null],
            "Pieces sold less pieces returned in these days, best sellers first. Days of stock left = available now ÷ pieces a day.");
    }

    /// <summary>Every counted size of a posted stock count whose count differed from the system.</summary>
    public static async Task<ReportTable> CountsAsync(IAppDbContext db, Guid? locationId, DateOnly from, DateOnly to, ItemFilter filter, bool canSeeCost,
        DisplayTimeZone timeZone, CancellationToken cancellationToken)
    {
        var scope = await StockSnapshot.ScopeAsync(db, locationId, cancellationToken);
        var places = scope.Keys.ToList();
        var (article, category) = (filter.NormalizedArticle, filter.CategoryId);
        var lines = await (
            from l in db.StockCountLines.AsNoTracking()
            join c in db.StockCounts.AsNoTracking() on l.StockCountId equals c.Id
            join v in db.ProductVariants.IgnoreQueryFilters() on l.ProductVariantId equals v.Id
            join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
            where c.Status == DocumentStatus.Posted && c.CountDate >= @from && c.CountDate <= to && places.Contains(c.WarehouseId)
                && l.CountedQuantity != null && l.CountedQuantity != l.ExpectedQuantity
                && (article == null || p.NormalizedArticleNumber == article) && (category == null || p.CategoryId == category)
            orderby c.CountDate, c.Number
            select new { c.Number, c.CountDate, c.WarehouseId, l.ProductVariantId, l.ExpectedQuantity, l.CountedQuantity, l.ValueChange })
            .Take(ReportCenterService.MaxRows + 1).ToListAsync(cancellationToken);
        var more = SalesReports.Cut(lines);
        var items = await ItemInfo.LoadAsync(db, [.. lines.Select(l => l.ProductVariantId).Distinct()], cancellationToken);
        var rows = lines.Select(l =>
        {
            var i = items[l.ProductVariantId];
            var difference = l.CountedQuantity!.Value - l.ExpectedQuantity;
            return (object?[])
            [
                l.Number, new DateTime(l.CountDate, TimeOnly.MinValue), scope.GetValueOrDefault(l.WarehouseId), i.Article, i.Name, i.Item, l.ExpectedQuantity, l.CountedQuantity,
                difference, .. canSeeCost ? [l.ValueChange] : Array.Empty<object?>(),
            ];
        }).ToList();
        List<ReportColumn> columns =
        [
            new("Count"), new("Date", ReportColumnKind.Date), new("Location"), new("Article"), new("Name"), new("Size and colour"), new("Expected", ReportColumnKind.Number),
            new("Counted", ReportColumnKind.Number), new("Difference", ReportColumnKind.Number), .. canSeeCost ? [new ReportColumn("Value change", ReportColumnKind.Money)] : Array.Empty<ReportColumn>(),
        ];
        return new ReportTable("Stock count discrepancies", $"{from.ToString("dd-MMM-yyyy", Invariant)} to {to.ToString("dd-MMM-yyyy", Invariant)}", columns, rows,
            SalesReports.Sum(rows, $"{rows.Count} sizes", 6, columns.Count, columns.Count),
            SalesReports.Join("Only posted counts. Below zero: fewer pieces were found than the system had.", more));
    }
}

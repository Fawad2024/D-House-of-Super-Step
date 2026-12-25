using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Inventory;

/// <summary>
/// The stock of one size and colour in one location, with what the alerts and reports need. A size of a stocked
/// article that has never been in a location of the scope appears once with <see cref="WarehouseId"/> empty and
/// zero quantities (for "missing sizes" and "out of stock").
/// </summary>
internal sealed record StockRow(
    Guid WarehouseId,
    string Warehouse,
    Guid VariantId,
    Guid ProductId,
    string ArticleNumber,
    string ProductName,
    string Category,
    string? Brand,
    string? Colour,
    string? Size,
    int SizeOrder,
    string? Width,
    StockUnit Unit,
    decimal SalePrice,
    int LowAt,
    int? MaximumStockLevel,
    bool IsActive,
    int OnHand,
    int Reserved,
    int Damaged,
    int InTransit,
    decimal AverageCost,
    decimal Value,
    DateTime? LastReceivedAtUtc)
{
    public int Available => OnHand - Reserved;
    public int Owned => OnHand + Damaged;
    public string ColourText => Colour ?? "No colour";
    public string SizeText => Size ?? "No size";

    public string Variant => string.Join(" / ", new[] { Colour, Size, Width }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : "Standard";
}

/// <summary>Sales of one size and colour in the scope: when it last sold and how many sold since a date (net of returns).</summary>
internal sealed record VariantSales(DateTime? LastSoldAtUtc, int SoldSince);

internal static class StockSnapshot
{
    /// <summary>Loads every balance of the locations (and the unstocked sizes of the articles found).</summary>
    public static async Task<List<StockRow>> LoadAsync(IAppDbContext db, IReadOnlyDictionary<Guid, string> warehouses, CancellationToken cancellationToken)
    {
        var ids = warehouses.Keys.ToList();
        var balances = await db.InventoryBalances.AsNoTracking().Where(b => ids.Contains(b.WarehouseId))
            .Select(b => new
            {
                b.WarehouseId, b.ProductVariantId, b.QuantityOnHand, b.QuantityReserved, b.QuantityDamaged, b.QuantityInTransit, b.AverageUnitCost, b.StockValue,
                b.LastReceivedAtUtc,
                ProductId = db.ProductVariants.IgnoreQueryFilters().Where(v => v.Id == b.ProductVariantId).Select(v => v.ProductId).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var productIds = balances.Select(b => b.ProductId).Distinct().ToList();
        var products = (await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => productIds.Contains(p.Id))
                .Select(p => new
                {
                    p.Id, p.ArticleNumber, p.Name, p.ReorderLevel, p.MaximumStockLevel, p.Unit,
                    IsActive = p.IsActive && p.DeletedAtUtc == null,
                    Category = db.Categories.IgnoreQueryFilters().Where(c => c.Id == p.CategoryId).Select(c => c.Name).FirstOrDefault(),
                    Brand = db.Brands.IgnoreQueryFilters().Where(b => b.Id == p.BrandId).Select(b => b.Name).FirstOrDefault(),
                })
                .ToListAsync(cancellationToken))
            .ToDictionary(p => p.Id);
        var variants = await db.ProductVariants.IgnoreQueryFilters().AsNoTracking().Where(v => productIds.Contains(v.ProductId))
            .Select(v => new
            {
                v.Id, v.ProductId, v.Width, v.SalePrice, v.ReorderLevel,
                IsActive = v.IsActive && v.DeletedAtUtc == null,
                Colour = db.Colours.IgnoreQueryFilters().Where(c => c.Id == v.ColourId).Select(c => c.Name).FirstOrDefault(),
                Size = db.Sizes.IgnoreQueryFilters().Where(s => s.Id == v.SizeId).Select(s => s.Label).FirstOrDefault(),
                SizeOrder = db.Sizes.IgnoreQueryFilters().Where(s => s.Id == v.SizeId).Select(s => s.SortOrder).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var byVariant = variants.ToDictionary(v => v.Id);
        var rows = new List<StockRow>(balances.Count + 16);

        StockRow Row(Guid variantId, Guid warehouseId, int onHand, int reserved, int damaged, int inTransit, decimal average, decimal value, DateTime? received)
        {
            var v = byVariant[variantId];
            var p = products[v.ProductId];
            return new StockRow(warehouseId, warehouses.GetValueOrDefault(warehouseId) ?? string.Empty, v.Id, p.Id, p.ArticleNumber, p.Name, p.Category ?? string.Empty,
                p.Brand, v.Colour, v.Size, v.SizeOrder, v.Width, p.Unit, v.SalePrice, v.ReorderLevel ?? p.ReorderLevel ?? StockService.DefaultLowStockLevel,
                p.MaximumStockLevel, v.IsActive && p.IsActive, onHand, reserved, damaged, inTransit, average, value, received);
        }

        foreach (var b in balances.Where(b => byVariant.ContainsKey(b.ProductVariantId)))
        {
            rows.Add(Row(b.ProductVariantId, b.WarehouseId, b.QuantityOnHand, b.QuantityReserved, b.QuantityDamaged, b.QuantityInTransit, b.AverageUnitCost,
                b.StockValue, b.LastReceivedAtUtc));
        }

        var present = balances.Select(b => b.ProductVariantId).ToHashSet();
        foreach (var v in variants.Where(v => v.IsActive && !present.Contains(v.Id)))
        {
            rows.Add(Row(v.Id, Guid.Empty, 0, 0, 0, 0, 0, 0, null));
        }

        return rows;
    }

    /// <summary>Last sale and net pieces sold since <paramref name="sinceUtc"/>, per size and colour, in the locations.</summary>
    public static async Task<Dictionary<Guid, VariantSales>> SalesAsync(IAppDbContext db, IReadOnlyCollection<Guid> warehouseIds, DateTime sinceUtc,
        CancellationToken cancellationToken)
    {
        var ids = warehouseIds.ToList();
        var last = (await db.InventoryTransactions.AsNoTracking()
            .Where(t => ids.Contains(t.WarehouseId) && t.Type == InventoryTransactionType.Sale)
            .GroupBy(t => t.ProductVariantId)
            .Select(g => new { VariantId = g.Key, Last = g.Max(t => t.OccurredAtUtc) })
            .ToListAsync(cancellationToken)).ToDictionary(l => l.VariantId, l => l.Last);
        var since = await db.InventoryTransactions.AsNoTracking()
            .Where(t => ids.Contains(t.WarehouseId) && t.OccurredAtUtc >= sinceUtc
                && (t.Type == InventoryTransactionType.Sale || t.Type == InventoryTransactionType.SaleReturn))
            .GroupBy(t => t.ProductVariantId)
            .Select(g => new { VariantId = g.Key, Net = g.Sum(t => t.QuantityChange) })
            .ToListAsync(cancellationToken);
        var sold = since.ToDictionary(s => s.VariantId, s => Math.Max(0, -s.Net));
        return last.Keys.Union(sold.Keys)
            .ToDictionary(id => id, id => new VariantSales(last.TryGetValue(id, out var at) ? at : null, sold.GetValueOrDefault(id)));
    }

    /// <summary>Orders rows the way people read stock: article number, colour, size, location.</summary>
    public static IOrderedEnumerable<StockRow> Ordered(this IEnumerable<StockRow> rows) =>
        rows.OrderBy(r => r.ArticleNumber.Length).ThenBy(r => r.ArticleNumber, StringComparer.Ordinal)
            .ThenBy(r => r.Colour is null ? 1 : 0).ThenBy(r => r.Colour, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Size is null ? 1 : 0).ThenBy(r => r.SizeOrder).ThenBy(r => r.Width, StringComparer.Ordinal).ThenBy(r => r.Warehouse, StringComparer.CurrentCulture);

    /// <summary>The locations of this branch in scope (one, or all of them) by name.</summary>
    public static async Task<Dictionary<Guid, string>> ScopeAsync(IAppDbContext db, Guid? warehouseId, CancellationToken cancellationToken)
    {
        var all = await StockService.BranchWarehousesAsync(db, cancellationToken);
        if (warehouseId is { } id)
        {
            var one = all.FirstOrDefault(w => w.Id == id) ?? throw new Common.AppValidationException("Choose a stock location of this branch.");
            return new Dictionary<Guid, string> { [one.Id] = one.Name };
        }

        return all.ToDictionary(w => w.Id, w => w.Name);
    }
}

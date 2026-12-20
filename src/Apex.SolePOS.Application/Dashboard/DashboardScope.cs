using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Dashboard;

/// <summary>The branches a dashboard figure covers.</summary>
/// <param name="Branches">The branches the person works in (the choices of the filter).</param>
/// <param name="BranchIds">The branches to read; null when it is the whole business, so nothing has to be filtered.</param>
internal sealed record DashboardScope(BranchContext Context, IReadOnlyList<Branch> Branches, IReadOnlyList<Guid>? BranchIds)
{
    /// <summary>Null before first-run setup.</summary>
    public static async Task<DashboardScope?> FindAsync(IAppDbContext db, Guid userId, Guid? branchId, CancellationToken cancellationToken)
    {
        if (await BranchContext.FindAsync(db, tracking: false, cancellationToken) is not { } context)
        {
            return null;
        }

        var branches = await ExpensePosting.BranchesAsync(db, context.Organization.Id, userId, cancellationToken);
        if (branchId is { } one)
        {
            return branches.Any(b => b.Id == one) ? new DashboardScope(context, branches, [one]) : throw new AppValidationException("Choose a branch you work in.");
        }

        var all = await db.Branches.CountAsync(b => b.OrganizationId == context.Organization.Id && b.IsActive, cancellationToken);
        return new DashboardScope(context, branches, branches.Count == all ? null : [.. branches.Select(b => b.Id)]);
    }

    /// <summary>The balances in the stock locations of the branches.</summary>
    public IQueryable<InventoryBalance> Balances(IAppDbContext db) => BranchIds is null
        ? db.InventoryBalances.AsNoTracking()
        : db.InventoryBalances.AsNoTracking().Where(b => db.Warehouses.IgnoreQueryFilters().Any(w => w.Id == b.WarehouseId && BranchIds.Contains(w.BranchId)));

    /// <summary>The stock movements of the branches.</summary>
    public IQueryable<InventoryTransaction> Movements(IAppDbContext db) =>
        BranchIds is null ? db.InventoryTransactions.AsNoTracking() : db.InventoryTransactions.AsNoTracking().Where(t => BranchIds.Contains(t.BranchId));
}

/// <summary>The stock of one size and colour, over the locations of the scope.</summary>
internal sealed class VariantStock
{
    public Guid VariantId { get; init; }
    public Guid ProductId { get; init; }
    public Guid? ColourId { get; init; }
    public Guid? SizeId { get; init; }
    public StockUnit Unit { get; init; }
    public int LowAt { get; init; }
    public int? Maximum { get; init; }
    public int Available { get; init; }
    public int InTransit { get; init; }
}

/// <summary>Stock questions answered by the database, so the dashboard never loads the whole stock.</summary>
internal static class DashboardStock
{
    /// <summary>Every active size and colour that has been in stock, with its low level. The same rules as the stock alerts.</summary>
    public static IQueryable<VariantStock> Variants(IAppDbContext db, DashboardScope scope) =>
        from b in scope.Balances(db)
        join v in db.ProductVariants on b.ProductVariantId equals v.Id
        join p in db.Products on v.ProductId equals p.Id
        where v.IsActive && p.IsActive
        group b by new { v.Id, v.ProductId, v.ColourId, v.SizeId, p.Unit, p.MaximumStockLevel, LowAt = v.ReorderLevel ?? p.ReorderLevel ?? StockService.DefaultLowStockLevel } into g
        select new VariantStock
        {
            VariantId = g.Key.Id, ProductId = g.Key.ProductId, ColourId = g.Key.ColourId, SizeId = g.Key.SizeId, Unit = g.Key.Unit, LowAt = g.Key.LowAt,
            Maximum = g.Key.MaximumStockLevel, Available = g.Sum(b => b.QuantityOnHand - b.QuantityReserved), InTransit = g.Sum(b => b.QuantityInTransit),
        };

    /// <summary>Articles in stock that arrived before <paramref name="cutoffUtc"/> and have not sold since, with their pieces; most pieces first.</summary>
    public static IQueryable<SlowArticle> Slow(IAppDbContext db, DashboardScope scope, DateTime cutoffUtc)
    {
        var sold = scope.Movements(db).Where(t => t.Type == InventoryTransactionType.Sale && t.OccurredAtUtc >= cutoffUtc);
        var stock =
            from b in scope.Balances(db)
            join v in db.ProductVariants.IgnoreQueryFilters() on b.ProductVariantId equals v.Id
            group b by v.ProductId into g
            select new { ProductId = g.Key, Pieces = g.Sum(b => b.QuantityOnHand), Received = g.Max(b => b.LastReceivedAtUtc) };
        return from s in stock
               join p in db.Products on s.ProductId equals p.Id
               where s.Pieces > 0 && s.Received != null && s.Received < cutoffUtc && !sold.Any(t => t.ProductId == s.ProductId)
               orderby s.Pieces descending, p.ArticleNumber
               select new SlowArticle { ProductId = p.Id, ArticleNumber = p.ArticleNumber, Name = p.Name, Unit = p.Unit, Pieces = s.Pieces, ReceivedAtUtc = s.Received!.Value };
    }
}

internal sealed class SlowArticle
{
    public Guid ProductId { get; init; }
    public string ArticleNumber { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public StockUnit Unit { get; init; }
    public int Pieces { get; init; }
    public DateTime ReceivedAtUtc { get; init; }
}

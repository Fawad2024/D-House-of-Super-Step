using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Catalog;

public sealed record WarehouseOption(Guid Id, string Name, bool IsDefault)
{
    /// <summary>The branch of the warehouse (for transfers to other branches).</summary>
    public Guid BranchId { get; init; }
    public string? BranchName { get; init; }

    /// <summary>"Main Store" in this branch, "Main Store (Gulberg branch)" elsewhere.</summary>
    public string DisplayName => BranchName is null ? Name : $"{Name} ({BranchName})";
}

public enum StockLevel
{
    /// <summary>The article has no such size and colour.</summary>
    NotStocked = 0,
    OutOfStock = 1,
    Low = 2,
    Available = 3,
}

/// <summary>
/// Stock of one size and colour. <see cref="Available"/> = good pieces not reserved; <see cref="Total"/> = good
/// (available and reserved) and damaged pieces in the warehouse. In-transit pieces are on the way and not yet counted.
/// </summary>
public sealed record StockCell(Guid? VariantId, int Available, int LowAt, StockLevel Level, bool IsActive)
{
    public int Reserved { get; init; }
    public int Damaged { get; init; }
    public int InTransit { get; init; }
    public int Total => Available + Reserved + Damaged;
}

public sealed record StockMatrixRow(string Colour, string? Width, IReadOnlyList<StockCell> Cells)
{
    public int Total => Cells.Sum(c => c.Available);
}

/// <summary>Stock of one article: rows are colours (and widths), columns are sizes, cells are pairs available.</summary>
public sealed record StockMatrix(IReadOnlyList<string> Sizes, IReadOnlyList<StockMatrixRow> Rows)
{
    public int Total => Rows.Sum(r => r.Total);

    public IReadOnlyList<int> SizeTotals => [.. Sizes.Select((_, i) => Rows.Sum(r => r.Cells[i].Available))];
}

/// <summary>Pieces of one article in one warehouse, by kind of stock.</summary>
public sealed record WarehouseStock(Guid WarehouseId, string Warehouse, int Available, int Reserved, int Damaged, int InTransit, decimal? Value)
{
    public int Total => Available + Reserved + Damaged;
}

/// <summary>The stock screen for one article.</summary>
public sealed record ArticleStock(
    Guid ProductId,
    string ArticleNumber,
    string Name,
    string Category,
    string? Brand,
    StockUnit Unit,
    byte[]? Thumbnail,
    decimal RetailPrice,
    decimal? RetailPriceTo,
    StockMatrix Matrix,
    IReadOnlyList<WarehouseStock> Warehouses,
    decimal? AverageCost,
    decimal? StockValue,
    bool IsActive)
{
    public int Available => Warehouses.Sum(w => w.Available);
    public int Reserved => Warehouses.Sum(w => w.Reserved);
    public int Damaged => Warehouses.Sum(w => w.Damaged);
    public int InTransit => Warehouses.Sum(w => w.InTransit);
    public int Total => Warehouses.Sum(w => w.Total);
}

public enum StockFilter
{
    All = 0,
    InStock = 1,
    Low = 2,
    OutOfStock = 3,
    Damaged = 4,
}

public sealed record StockQuery(string? Search = null, Guid? CategoryId = null, Guid? WarehouseId = null, StockFilter Filter = StockFilter.All, int Page = 1,
    int PageSize = StockQuery.DefaultPageSize)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
}

/// <summary>One article in the stock list.</summary>
public sealed record StockListItem(Guid ProductId, string ArticleNumber, string Name, string Category, string? Brand, StockUnit Unit, byte[]? Thumbnail,
    int Available, int Reserved, int Damaged, int InTransit, int LowItems, int OutItems, decimal RetailPrice, decimal? Value, bool IsExactMatch)
{
    public int Total => Available + Reserved + Damaged;
}

public sealed record StockPage(IReadOnlyList<StockListItem> Items, int TotalCount, int Page, int PageSize, bool CanSeeCost, int TotalAvailable,
    decimal? TotalValue);

public sealed record OpeningStockLine(Guid VariantId, int Quantity);

public sealed record OpeningStockRequest(Guid ProductId, Guid WarehouseId, IReadOnlyList<OpeningStockLine> Lines, string? Notes = null);

public sealed record OpeningStockResult(string DocumentNumber, int Pairs, int Lines, string ApprovedBy);

public sealed record StockMovementItem(DateTime OccurredAtUtc, string Movement, string? DocumentNumber, string Variant, string Warehouse, int QuantityChange,
    int BalanceAfter, decimal? UnitCost, string? User)
{
    public string State { get; init; } = "Good";
    public string? Reason { get; init; }
    public decimal? Value { get; init; }
}

/// <summary>The operations of <see cref="StockService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IStockService
{
    Task<IReadOnlyList<WarehouseOption>> GetWarehousesAsync(CancellationToken cancellationToken = default);
    Task<StockMatrix> GetMatrixAsync(Guid productId, Guid? warehouseId = null, CancellationToken cancellationToken = default);
    Task<ArticleStock> GetArticleStockAsync(Guid productId, Guid? warehouseId = null, CancellationToken cancellationToken = default);
    Task<StockPage> SearchStockAsync(StockQuery query, CancellationToken cancellationToken = default);
    Task<OpeningStockResult> PostOpeningStockAsync(OpeningStockRequest request, ManagerApprovalRequest? approval = null,
            CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StockMovementItem>> GetMovementsAsync(Guid productId, int take = 500, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stock of articles by size and colour, the stock list, and opening stock. Stock is never typed over: every change
/// is a posted document with ledger rows (<c>InventoryTransactions</c>), updated balances and a journal entry, in one
/// database transaction (see <see cref="InventoryPoster"/>).
/// </summary>
public sealed class StockService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<StockService> logger) : IStockService
{
    public const int MaxPairsPerLine = 100_000;

    /// <summary>When neither the size nor the article sets a re-order level, a single pair left counts as low.</summary>
    public const int DefaultLowStockLevel = 1;

    private bool CanSeeCost => userContext.HasPermission(Permissions.DashboardPurchaseCosts);

    /// <summary>The active warehouses of this computer's branch, the default first.</summary>
    public async Task<IReadOnlyList<WarehouseOption>> GetWarehousesAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        return await db.Warehouses.AsNoTracking().Where(w => w.BranchId == branch.Id && w.IsActive).OrderByDescending(w => w.IsDefault).ThenBy(w => w.Name)
            .Select(w => new WarehouseOption(w.Id, w.Name, w.IsDefault) { BranchId = w.BranchId }).ToListAsync(cancellationToken);
    }

    /// <summary>The colour × size grid of an article, for one warehouse or all of this branch's (null).</summary>
    public async Task<StockMatrix> GetMatrixAsync(Guid productId, Guid? warehouseId = null, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId, cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
        var variants = await ProductService.VariantRowsAsync(db, [productId], cancellationToken);
        var warehouses = await ScopeAsync(db, warehouseId, cancellationToken);
        var balances = await BalancesAsync(db, variants.Select(v => v.Id).ToList(), warehouses, cancellationToken);
        return Build(variants, balances, product.ReorderLevel);
    }

    /// <summary>The stock screen of one article: photo, prices, the matrix and the stock per warehouse.</summary>
    public async Task<ArticleStock> GetArticleStockAsync(Guid productId, Guid? warehouseId = null, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = CanSeeCost;
        await using var db = dbFactory.CreateDbContext();
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId, cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
        var category = await db.Categories.IgnoreQueryFilters().Where(c => c.Id == product.CategoryId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
        var brand = product.BrandId is { } brandId ? await db.Brands.IgnoreQueryFilters().Where(b => b.Id == brandId).Select(b => b.Name).FirstOrDefaultAsync(cancellationToken) : null;
        var variants = await ProductService.VariantRowsAsync(db, [productId], cancellationToken);
        var variantIds = variants.Select(v => v.Id).ToList();
        var branchWarehouses = await BranchWarehousesAsync(db, cancellationToken);
        var scope = warehouseId is { } one ? branchWarehouses.Where(w => w.Id == one).ToList() : branchWarehouses;
        var scopeIds = scope.Select(w => w.Id).ToList();
        var balances = await BalancesAsync(db, variantIds, scopeIds, cancellationToken);
        var rows = await db.InventoryBalances.AsNoTracking().Where(b => variantIds.Contains(b.ProductVariantId) && scopeIds.Contains(b.WarehouseId))
            .Select(b => new { b.WarehouseId, b.QuantityOnHand, b.QuantityReserved, b.QuantityDamaged, b.QuantityInTransit, b.StockValue })
            .ToListAsync(cancellationToken);
        var perWarehouse = scope.Select(w =>
        {
            var own = rows.Where(r => r.WarehouseId == w.Id).ToList();
            return new WarehouseStock(w.Id, w.Name, own.Sum(r => r.QuantityOnHand - r.QuantityReserved), own.Sum(r => r.QuantityReserved),
                own.Sum(r => r.QuantityDamaged), own.Sum(r => r.QuantityInTransit), canSeeCost ? own.Sum(r => r.StockValue) : null);
        }).ToList();
        var owned = rows.Sum(r => r.QuantityOnHand + r.QuantityDamaged);
        var value = rows.Sum(r => r.StockValue);
        var prices = variants.Where(v => v.IsActive).Select(v => v.SalePrice).DefaultIfEmpty(product.DefaultSalePrice).ToList();
        var thumbnail = await db.ProductImages.AsNoTracking().Where(i => i.ProductId == productId && i.ThumbnailData != null).OrderBy(i => i.SortOrder)
            .Select(i => i.ThumbnailData).FirstOrDefaultAsync(cancellationToken);
        return new ArticleStock(product.Id, product.ArticleNumber, product.Name, category ?? string.Empty, brand, product.Unit, thumbnail,
            prices.Min(), prices.Max() != prices.Min() ? prices.Max() : null, Build(variants, balances, product.ReorderLevel), perWarehouse,
            canSeeCost && owned > 0 ? Money.RoundUnitCost(value / owned) : null, canSeeCost ? value : null, product.IsActive);
    }

    /// <summary>A page of the stock list: one row per article with its stock in this branch (or one warehouse).</summary>
    public async Task<StockPage> SearchStockAsync(StockQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = CanSeeCost;
        var pageSize = Math.Clamp(query.PageSize, 1, StockQuery.MaxPageSize);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var scope = await ScopeAsync(db, query.WarehouseId, cancellationToken);
        var products = db.Products.AsNoTracking().Where(p => p.OrganizationId == context.Organization.Id && p.IsActive);
        if (query.CategoryId is { } categoryId)
        {
            products = products.Where(p => p.CategoryId == categoryId);
        }

        var balances = db.InventoryBalances.Where(b => scope.Contains(b.WarehouseId));
        products = query.Filter switch
        {
            StockFilter.InStock => products.Where(p => balances.Any(b => b.QuantityOnHand > 0 && db.ProductVariants.Any(v => v.Id == b.ProductVariantId && v.ProductId == p.Id))),
            StockFilter.Damaged => products.Where(p => balances.Any(b => b.QuantityDamaged > 0 && db.ProductVariants.Any(v => v.Id == b.ProductVariantId && v.ProductId == p.Id))),
            _ => products,
        };

        var text = (query.Search ?? string.Empty).Trim();
        var article = ArticleNumber.Normalize(text);
        var ids = await ProductService.Matching(db, products, text).Select(p => p.Id).ToListAsync(cancellationToken);
        if (query.Filter is StockFilter.Low or StockFilter.OutOfStock)
        {
            // Low and out of stock depend on each size's own re-order level: filter in memory over the matching ids.
            var levels = await LevelsAsync(db, ids, scope, cancellationToken);
            var wanted = query.Filter == StockFilter.Low ? StockLevel.Low : StockLevel.OutOfStock;
            ids = [.. ids.Where(id => levels.TryGetValue(id, out var l) && l.Contains(wanted))];
        }

        return await PageAsync(db, ids, scope, query.Page, pageSize, canSeeCost, article, cancellationToken);
    }

    private static async Task<StockPage> PageAsync(IAppDbContext db, List<Guid> orderedIds, IReadOnlyCollection<Guid> scope, int requestedPage, int pageSize,
        bool canSeeCost, string article, CancellationToken cancellationToken)
    {
        var total = orderedIds.Count;
        var page = Math.Clamp(requestedPage, 1, Math.Max(1, (total + pageSize - 1) / pageSize));
        var ids = orderedIds.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new
            {
                p.Id, p.ArticleNumber, p.NormalizedArticleNumber, p.Name, p.Unit, p.DefaultSalePrice, p.ReorderLevel,
                Category = db.Categories.IgnoreQueryFilters().Where(c => c.Id == p.CategoryId).Select(c => c.Name).FirstOrDefault(),
                Brand = db.Brands.IgnoreQueryFilters().Where(b => b.Id == p.BrandId).Select(b => b.Name).FirstOrDefault(),
            })
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var variants = await ProductService.VariantRowsAsync(db, ids, cancellationToken);
        var variantIds = variants.Select(v => v.Id).ToList();
        var balances = await db.InventoryBalances.AsNoTracking().Where(b => variantIds.Contains(b.ProductVariantId) && scope.Contains(b.WarehouseId))
            .Select(b => new { b.ProductVariantId, b.QuantityOnHand, b.QuantityReserved, b.QuantityDamaged, b.QuantityInTransit, b.StockValue })
            .ToListAsync(cancellationToken);
        var byVariant = balances.GroupBy(b => b.ProductVariantId).ToDictionary(g => g.Key, g => g.ToList());
        var thumbnails = await ThumbnailsAsync(db, ids, cancellationToken);
        var items = ids.Where(products.ContainsKey).Select(id =>
        {
            var p = products[id];
            var own = variants.Where(v => v.ProductId == id).ToList();
            var rows = own.SelectMany(v => byVariant.GetValueOrDefault(v.Id) ?? []).ToList();
            var levels = own.Where(v => v.IsActive).Select(v => Level(rows.Where(r => r.ProductVariantId == v.Id).Sum(r => r.QuantityOnHand - r.QuantityReserved),
                v.ReorderLevel ?? p.ReorderLevel ?? DefaultLowStockLevel)).ToList();
            var prices = own.Where(v => v.IsActive).Select(v => v.SalePrice).DefaultIfEmpty(p.DefaultSalePrice).ToList();
            return new StockListItem(p.Id, p.ArticleNumber, p.Name, p.Category ?? string.Empty, p.Brand, p.Unit, thumbnails.GetValueOrDefault(p.Id),
                rows.Sum(r => r.QuantityOnHand - r.QuantityReserved), rows.Sum(r => r.QuantityReserved), rows.Sum(r => r.QuantityDamaged),
                rows.Sum(r => r.QuantityInTransit), levels.Count(l => l == StockLevel.Low), levels.Count(l => l == StockLevel.OutOfStock), prices.Min(),
                canSeeCost ? rows.Sum(r => r.StockValue) : null, article.Length > 0 && p.NormalizedArticleNumber == article);
        }).ToList();

        // Totals of the whole result (every page), so the footer shows the stock of everything that matches.
        var allVariantIds = db.ProductVariants.Where(v => orderedIds.Contains(v.ProductId)).Select(v => v.Id);
        var totals = await db.InventoryBalances.AsNoTracking().Where(b => scope.Contains(b.WarehouseId) && allVariantIds.Contains(b.ProductVariantId))
            .Select(b => new { b.QuantityOnHand, b.QuantityReserved, b.StockValue }).ToListAsync(cancellationToken);
        return new StockPage(items, total, page, pageSize, canSeeCost, totals.Sum(t => t.QuantityOnHand - t.QuantityReserved),
            canSeeCost ? totals.Sum(t => t.StockValue) : null);
    }

    /// <summary>The stock levels of each article's active sizes (for the low and out-of-stock filters).</summary>
    private static async Task<Dictionary<Guid, List<StockLevel>>> LevelsAsync(IAppDbContext db, IReadOnlyCollection<Guid> productIds,
        IReadOnlyCollection<Guid> scope, CancellationToken cancellationToken)
    {
        var reorder = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.ReorderLevel, cancellationToken);
        var variants = await db.ProductVariants.AsNoTracking().Where(v => productIds.Contains(v.ProductId) && v.IsActive)
            .Select(v => new { v.Id, v.ProductId, v.ReorderLevel }).ToListAsync(cancellationToken);
        var ids = variants.Select(v => v.Id).ToList();
        var available = (await db.InventoryBalances.AsNoTracking().Where(b => ids.Contains(b.ProductVariantId) && scope.Contains(b.WarehouseId))
                .Select(b => new { b.ProductVariantId, Available = b.QuantityOnHand - b.QuantityReserved }).ToListAsync(cancellationToken))
            .GroupBy(b => b.ProductVariantId).ToDictionary(g => g.Key, g => g.Sum(b => b.Available));
        return variants.GroupBy(v => v.ProductId).ToDictionary(g => g.Key,
            g => g.Select(v => Level(available.GetValueOrDefault(v.Id), v.ReorderLevel ?? reorder.GetValueOrDefault(g.Key) ?? DefaultLowStockLevel)).ToList());
    }

    internal static StockLevel Level(int available, int lowAt) =>
        available <= 0 ? StockLevel.OutOfStock : available <= lowAt ? StockLevel.Low : StockLevel.Available;

    internal sealed record BalanceTotals(int Available, int Reserved, int Damaged, int InTransit);

    internal static StockMatrix Build(IReadOnlyList<ProductService.VariantRow> variants, IReadOnlyDictionary<Guid, int> stock, int? articleReorderLevel) =>
        Build(variants, stock.ToDictionary(s => s.Key, s => new BalanceTotals(s.Value, 0, 0, 0)), articleReorderLevel);

    internal static StockMatrix Build(IReadOnlyList<ProductService.VariantRow> variants, IReadOnlyDictionary<Guid, BalanceTotals> stock, int? articleReorderLevel)
    {
        var sizes = variants.Select(v => (v.Size, v.SizeOrder)).Distinct().OrderBy(s => s.Size is null ? 1 : 0).ThenBy(s => s.SizeOrder).ThenBy(s => s.Size)
            .Select(s => s.Size).ToList();
        var rows = variants.Select(v => (v.Colour, v.Width)).Distinct()
            .OrderBy(r => r.Colour is null ? 1 : 0).ThenBy(r => r.Colour, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Width, StringComparer.Ordinal)
            .Select(r => new StockMatrixRow(
                r.Colour ?? "No colour",
                r.Width,
                [.. sizes.Select(size =>
                {
                    var v = variants.FirstOrDefault(x => x.Colour == r.Colour && x.Width == r.Width && x.Size == size);
                    if (v is null)
                    {
                        return new StockCell(null, 0, 0, StockLevel.NotStocked, false);
                    }

                    var totals = stock.GetValueOrDefault(v.Id) ?? new BalanceTotals(0, 0, 0, 0);
                    var lowAt = v.ReorderLevel ?? articleReorderLevel ?? DefaultLowStockLevel;
                    return new StockCell(v.Id, totals.Available, lowAt, Level(totals.Available, lowAt), v.IsActive)
                    {
                        Reserved = totals.Reserved,
                        Damaged = totals.Damaged,
                        InTransit = totals.InTransit,
                    };
                })]))
            .ToList();
        return new StockMatrix([.. sizes.Select(s => s ?? "One size")], rows);
    }

    /// <summary>
    /// Records opening stock: the pairs are <em>added</em> to the warehouse with a posted stock adjustment (reason
    /// "Opening stock"), one ledger row per size and colour, the balances and a journal entry (Inventory against
    /// Opening balance equity), in one transaction. Needs "Adjust stock"; a person who may not also approve
    /// adjustments needs a manager's approval on the spot.
    /// </summary>
    public async Task<OpeningStockResult> PostOpeningStockAsync(OpeningStockRequest request, ManagerApprovalRequest? approval = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lines = (request.Lines ?? []).Where(l => l.Quantity != 0).ToList();
        if (lines.Count == 0)
        {
            throw new AppValidationException("Enter the number of pairs for at least one size.");
        }

        if (lines.Any(l => l.Quantity < 0))
        {
            throw new AppValidationException("Opening stock adds pairs: enter positive numbers. Corrections are made with a stock adjustment.");
        }

        if (lines.Any(l => l.Quantity > MaxPairsPerLine))
        {
            throw new AppValidationException($"Enter at most {MaxPairsPerLine:N0} pairs per size.");
        }

        if (lines.GroupBy(l => l.VariantId).Any(g => g.Count() > 1))
        {
            throw new AppValidationException("Each size and colour can appear only once.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAdjustStock, cancellationToken);
        Guid approverId;
        Guid? managerApprovalId = null;
        string approvedBy;
        if (actor.Permissions.Contains(Permissions.InventoryApproveAdjustment))
        {
            approverId = actor.User.Id;
            approvedBy = actor.User.DisplayName;
        }
        else
        {
            if (approval is null)
            {
                throw new AppValidationException("A manager must approve opening stock. Ask a manager to enter their username and password.");
            }

            var outcome = await ManagerApprovals.VerifyAsync(db, passwordHasher, now,
                approval with { Permission = Permissions.InventoryApproveAdjustment, Action = "Opening stock", EntityType = "Product", EntityId = request.ProductId.ToString() },
                actor.User.Id, $"{actor.User.DisplayName} ({actor.User.Username})", cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (outcome.Approval is not { } granted)
            {
                throw new AppValidationException(outcome.Error!);
            }

            approverId = granted.ApprovedByUserId;
            managerApprovalId = granted.Id;
            approvedBy = granted.ApprovedByName;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.ProductId, cancellationToken)
            ?? throw new NotFoundException("The article no longer exists.");
        if (!product.IsActive)
        {
            throw new AppValidationException($"Article {product.ArticleNumber} is deactivated. Activate it before adding stock.");
        }

        var warehouse = await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == request.WarehouseId && w.IsActive, cancellationToken)
            ?? throw new AppValidationException("Choose the shop or store room that receives the stock.");
        var variantIds = lines.Select(l => l.VariantId).ToList();
        var variants = await db.ProductVariants.AsNoTracking().Where(v => variantIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, cancellationToken);
        if (variants.Count != lines.Count || variants.Values.Any(v => v.ProductId != product.Id))
        {
            throw new AppValidationException("Some of the sizes or colours no longer belong to this article. Open the article again.");
        }

        var businessDate = DateOnly.FromDateTime(displayTimeZone.ToLocal(now));
        var adjustment = new StockAdjustment(warehouse.BranchId, warehouse.Id, businessDate, AdjustmentReason.OpeningStock);
        Guard.Domain(() =>
        {
            adjustment.SetNotes(string.IsNullOrWhiteSpace(request.Notes) ? $"Opening stock of article {product.ArticleNumber}" : request.Notes);
            adjustment.RecordApproval(approverId, managerApprovalId);
            foreach (var line in lines)
            {
                adjustment.AddLine(line.VariantId, line.Quantity, variants[line.VariantId].CostPrice);
            }
        });
        db.StockAdjustments.Add(adjustment);
        await db.SaveChangesAsync(cancellationToken); // lines are saved while the document is a draft

        var number = await NextNumberAsync(db, warehouse.BranchId, DocumentType.StockAdjustment, cancellationToken);
        var posted = await InventoryPoster.PostAsync(db,
            new StockPostingContext(DocumentType.StockAdjustment, adjustment.Id, number, actor.User.Id, approverId, now, businessDate),
            [.. adjustment.Lines.Select(l => new StockChange(warehouse.Id, l.ProductVariantId, StockState.Good, InventoryTransactionType.Opening, l.QuantityChange)
            {
                UnitCost = l.UnitCost,
                LineId = l.Id,
                Reason = "Opening stock",
            })],
            cancellationToken);
        var value = posted.Sum(p => p.Value.Value);
        var journal = await InventoryJournal.PostAsync(db, warehouse.BranchId, businessDate, $"{number}: opening stock of article {product.ArticleNumber}",
            DocumentType.StockAdjustment, adjustment.Id, [new InventoryJournalLine(SystemAccounts.Inventory, SystemAccounts.OpeningBalanceEquity, value)],
            now, actor.User.Id, cancellationToken);
        Guard.Domain(() => adjustment.Post(number, now, actor.User.Id));

        var pairs = lines.Sum(l => l.Quantity);
        AuditTrail.Record(db, now, actor.Session, AuditActions.OpeningStockPosted, nameof(StockAdjustment), adjustment.Id.ToString(),
            $"{number}: opening stock of article {product.ArticleNumber}, {pairs} pair(s) in {lines.Count} size/colour item(s) into {warehouse.Name}; approved by {approvedBy}"
            + (journal is null ? "." : $"; journal {journal}."));
        await SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} posted opening stock {Number} for article {Article}: {Pairs} pairs", actor.Session.Username, number, product.ArticleNumber, pairs);
        return new OpeningStockResult(number, pairs, lines.Count, approvedBy);
    }

    /// <summary>Every stock movement of the article in this branch, newest first (costs only for people who may see costs).</summary>
    public async Task<IReadOnlyList<StockMovementItem>> GetMovementsAsync(Guid productId, int take = 500, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = CanSeeCost;
        await using var db = dbFactory.CreateDbContext();
        var variants = (await ProductService.VariantRowsAsync(db, [productId], cancellationToken)).ToDictionary(v => v.Id);
        var branchWarehouses = (await BranchWarehousesAsync(db, cancellationToken)).Select(w => w.Id).ToList();
        var rows = await db.InventoryTransactions.AsNoTracking().Where(t => t.ProductId == productId && branchWarehouses.Contains(t.WarehouseId))
            .OrderByDescending(t => t.OccurredAtUtc).Take(Math.Clamp(take, 1, 5000))
            .Select(t => new
            {
                t.OccurredAtUtc, t.Type, t.State, t.SourceDocumentNumber, t.ProductVariantId, t.QuantityChange, t.BalanceAfter, t.UnitCost, t.ValueChange,
                t.Reason,
                Warehouse = db.Warehouses.IgnoreQueryFilters().Where(w => w.Id == t.WarehouseId).Select(w => w.Name).FirstOrDefault(),
                User = db.Users.Where(u => u.Id == t.UserId).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        // Lines posted together (one document) read in colour and size order.
        rows = [.. rows.OrderByDescending(r => r.OccurredAtUtc)
            .ThenBy(r => variants.GetValueOrDefault(r.ProductVariantId)?.Colour ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => variants.GetValueOrDefault(r.ProductVariantId)?.Width ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => variants.GetValueOrDefault(r.ProductVariantId)?.SizeOrder ?? 0)
            .ThenBy(r => r.State)];
        return [.. rows.Select(r => new StockMovementItem(r.OccurredAtUtc, Describe(r.Type), r.SourceDocumentNumber,
            variants.GetValueOrDefault(r.ProductVariantId)?.Label ?? string.Empty, r.Warehouse ?? string.Empty, r.QuantityChange, r.BalanceAfter,
            canSeeCost ? r.UnitCost : null, r.User)
        {
            State = Describe(r.State),
            Reason = r.Reason,
            Value = canSeeCost ? r.ValueChange : null,
        })];
    }

    public static string Describe(InventoryTransactionType type) => type switch
    {
        InventoryTransactionType.Opening => "Opening stock",
        InventoryTransactionType.GoodsReceipt => "Goods received",
        InventoryTransactionType.Sale => "Sale",
        InventoryTransactionType.SaleReturn => "Customer return",
        InventoryTransactionType.PurchaseReturn => "Returned to supplier",
        InventoryTransactionType.AdjustmentIn => "Adjustment (added)",
        InventoryTransactionType.AdjustmentOut => "Adjustment (removed)",
        InventoryTransactionType.TransferOut => "Transfer out",
        InventoryTransactionType.TransferIn => "Transfer in",
        InventoryTransactionType.CountCorrection => "Stock count correction",
        InventoryTransactionType.Damaged => "Damaged",
        InventoryTransactionType.DamagedWriteOff => "Damaged written off",
        InventoryTransactionType.DamagedRepaired => "Damaged repaired",
        InventoryTransactionType.Missing => "Missing",
        InventoryTransactionType.BranchTransferOut => "Branch transfer out",
        InventoryTransactionType.BranchTransferIn => "Branch transfer in",
        _ => type.ToString(),
    };

    public static string Describe(StockState state) => state switch
    {
        StockState.Damaged => "Damaged",
        StockState.InTransit => "In transit",
        _ => "Good",
    };

    /// <summary>Takes the branch's next number for a document type inside the posting transaction (no gaps).</summary>
    internal static async Task<string> NextNumberAsync(IAppDbContext db, Guid branchId, DocumentType type, CancellationToken cancellationToken)
    {
        var sequence = db.DocumentSequences.Local.FirstOrDefault(s => s.BranchId == branchId && s.DocumentType == type && s.Period == 0)
            ?? await db.DocumentSequences.SingleOrDefaultAsync(s => s.BranchId == branchId && s.DocumentType == type && s.Period == 0, cancellationToken);
        if (sequence is null)
        {
            sequence = new DocumentSequence(branchId, type, DocumentSequence.DefaultPrefix(type));
            db.DocumentSequences.Add(sequence);
        }

        return sequence.Allocate();
    }

    /// <summary>Saves a posting; a simultaneous change of the same stock on another computer becomes a clear message.</summary>
    internal static async Task SaveAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new AppValidationException(InventoryPoster.ConcurrencyMessage, ex);
        }
    }

    /// <summary>The active and inactive warehouses of this computer's branch.</summary>
    internal static async Task<List<Warehouse>> BranchWarehousesAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        return await db.Warehouses.AsNoTracking().Where(w => w.BranchId == branch.Id).OrderByDescending(w => w.IsDefault).ThenBy(w => w.Name)
            .ToListAsync(cancellationToken);
    }

    /// <summary>The warehouses a stock figure covers: one of this branch's, or all of them.</summary>
    internal static async Task<List<Guid>> ScopeAsync(IAppDbContext db, Guid? warehouseId, CancellationToken cancellationToken)
    {
        var all = (await BranchWarehousesAsync(db, cancellationToken)).Select(w => w.Id).ToList();
        return warehouseId is { } one ? (all.Contains(one) ? [one] : throw new AppValidationException("Choose a stock location of this branch.")) : all;
    }

    internal static async Task<Dictionary<Guid, BalanceTotals>> BalancesAsync(IAppDbContext db, IReadOnlyCollection<Guid> variantIds,
        IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken) =>
        (await db.InventoryBalances.AsNoTracking().Where(b => variantIds.Contains(b.ProductVariantId) && warehouseIds.Contains(b.WarehouseId))
            .Select(b => new { b.ProductVariantId, b.QuantityOnHand, b.QuantityReserved, b.QuantityDamaged, b.QuantityInTransit })
            .ToListAsync(cancellationToken))
        .GroupBy(b => b.ProductVariantId)
        .ToDictionary(g => g.Key, g => new BalanceTotals(g.Sum(b => b.QuantityOnHand - b.QuantityReserved), g.Sum(b => b.QuantityReserved),
            g.Sum(b => b.QuantityDamaged), g.Sum(b => b.QuantityInTransit)));

    private static async Task<Dictionary<Guid, byte[]>> ThumbnailsAsync(IAppDbContext db, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        var images = await db.ProductImages.AsNoTracking().Where(i => productIds.Contains(i.ProductId) && i.ThumbnailData != null)
            .Select(i => new { i.Id, i.ProductId, i.SortOrder }).ToListAsync(cancellationToken);
        var main = images.GroupBy(i => i.ProductId).Select(g => g.OrderBy(i => i.SortOrder).First().Id).ToList();
        return (await db.ProductImages.AsNoTracking().Where(i => main.Contains(i.Id)).Select(i => new { i.ProductId, i.ThumbnailData }).ToListAsync(cancellationToken))
            .ToDictionary(i => i.ProductId, i => i.ThumbnailData!);
    }
}

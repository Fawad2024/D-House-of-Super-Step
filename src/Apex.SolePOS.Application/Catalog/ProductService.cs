using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Catalog;

/// <summary>The operations of <see cref="ProductService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IProductService
{
    bool CanSeeCost { get; }
    Task<ProductPage> SearchAsync(ProductQuery query, CancellationToken cancellationToken = default);
    Task<Guid?> FindExactAsync(string code, CancellationToken cancellationToken = default);
    Task<ProductDetails> GetDetailsAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<Guid> CreateAsync(ProductInput input, VariantPlan? variants = null, IReadOnlyList<PhotoInput>? photos = null,
            CancellationToken cancellationToken = default);
    Task UpdateAsync(Guid productId, ProductInput input, CancellationToken cancellationToken = default);
    Task SetActiveAsync(Guid productId, bool active, CancellationToken cancellationToken = default);
    Task<Guid> DuplicateAsync(Guid sourceProductId, string newArticleNumber, string? newName = null, CancellationToken cancellationToken = default);
    Task<VariantsAdded> AddVariantsAsync(Guid productId, VariantPlan plan, CancellationToken cancellationToken = default);
    Task UpdateVariantAsync(Guid variantId, VariantUpdate update, CancellationToken cancellationToken = default);
    Task<BulkPriceResult> BulkChangeRetailPricesAsync(IReadOnlyCollection<Guid> productIds, PriceChange change, string? reason,
            CancellationToken cancellationToken = default);
    Task<BulkPriceResult> BulkChangeCostsAsync(IReadOnlyCollection<Guid> productIds, PriceChange change, string? reason,
            CancellationToken cancellationToken = default);
    Task AddBarcodeAsync(Guid variantId, string barcode, CancellationToken cancellationToken = default);
    Task<int> GenerateBarcodesAsync(Guid productId, CancellationToken cancellationToken = default);
    Task RemoveBarcodeAsync(Guid barcodeId, CancellationToken cancellationToken = default);
    Task AddPhotoAsync(Guid productId, PhotoInput photo, CancellationToken cancellationToken = default);
    Task RemovePhotoAsync(Guid photoId, CancellationToken cancellationToken = default);
    Task SetMainPhotoAsync(Guid photoId, CancellationToken cancellationToken = default);
    Task<byte[]> GetPhotoAsync(Guid photoId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PriceHistoryItem>> GetPriceHistoryAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProductExportRow>> GetExportRowsAsync(ProductQuery filter, CancellationToken cancellationToken = default);
}

/// <summary>
/// Footwear articles, identified by their article number. Staff never need the SKU or database id: they search and
/// pick articles by article number (exact match first, then partial matches, then names), or scan a barcode.
/// Purchase costs are returned only to people with "View purchase costs".
/// </summary>
public sealed class ProductService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    IUserContext userContext,
    ILogger<ProductService> logger) : IProductService
{
    private const int SkuRetries = 3;

    public bool CanSeeCost => userContext.HasPermission(Permissions.DashboardPurchaseCosts);

    /// <summary>
    /// A page of articles. With a search text the order is: the exact article number, then items whose barcode or
    /// SKU is the text, then article numbers starting with it, containing it, the supplier's article number, and
    /// finally names containing it. Leading zeros count ("00125" is not "125"); case and spaces do not.
    /// </summary>
    public async Task<ProductPage> SearchAsync(ProductQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = CanSeeCost;
        var pageSize = Math.Clamp(query.PageSize, 1, ProductQuery.MaxPageSize);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;

        var products = db.Products.AsNoTracking().Where(p => p.OrganizationId == organizationId);
        products = query.Status switch
        {
            ProductStatusFilter.Active => products.Where(p => p.IsActive),
            ProductStatusFilter.Inactive => products.Where(p => !p.IsActive),
            _ => products,
        };
        if (query.CategoryId is { } categoryId)
        {
            products = products.Where(p => p.CategoryId == categoryId);
        }

        var text = (query.Search ?? string.Empty).Trim();
        var article = ArticleNumber.Normalize(text);
        var ordered = Matching(db, products, text);

        var total = await ordered.CountAsync(cancellationToken);
        var page = Math.Clamp(query.Page, 1, Math.Max(1, (total + pageSize - 1) / pageSize));
        var rows = await ordered.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                p.Id,
                p.ArticleNumber,
                p.NormalizedArticleNumber,
                p.Name,
                Category = db.Categories.Where(c => c.Id == p.CategoryId).Select(c => c.Name).FirstOrDefault(),
                Brand = db.Brands.Where(b => b.Id == p.BrandId).Select(b => b.Name).FirstOrDefault(),
                p.DefaultSalePrice,
                p.PurchaseCost,
                p.IsActive,
            })
            .ToListAsync(cancellationToken);

        var ids = rows.Select(r => r.Id).ToList();
        var variants = await VariantRowsAsync(db, ids, cancellationToken);
        var stock = await AvailableAsync(db, variants.Select(v => v.Id).ToList(), cancellationToken);
        var thumbnails = await ThumbnailsAsync(db, ids, cancellationToken);
        var items = rows.Select(r =>
        {
            var own = variants.Where(v => v.ProductId == r.Id).ToList();
            var prices = own.Where(v => v.IsActive).Select(v => v.SalePrice).DefaultIfEmpty(r.DefaultSalePrice).ToList();
            return new ProductListItem(
                r.Id, r.ArticleNumber, r.Name, r.Category ?? string.Empty, r.Brand,
                string.Join(", ", own.Where(v => v.Size is not null).OrderBy(v => v.SizeOrder).Select(v => v.Size!).Distinct()),
                string.Join(", ", own.Where(v => v.Colour is not null).Select(v => v.Colour!).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)),
                own.Sum(v => stock.GetValueOrDefault(v.Id)),
                prices.Min(), prices.Max() != prices.Min() ? prices.Max() : null,
                canSeeCost ? r.PurchaseCost : null,
                r.IsActive,
                thumbnails.GetValueOrDefault(r.Id),
                article.Length > 0 && r.NormalizedArticleNumber == article);
        }).ToList();
        return new ProductPage(items, total, page, pageSize, canSeeCost);
    }

    /// <summary>
    /// The article for a typed or scanned code: the exact article number, a barcode, a SKU or a supplier's article
    /// number. Null when nothing matches exactly (the caller then shows the search results).
    /// </summary>
    public async Task<Guid?> FindExactAsync(string code, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var text = (code ?? string.Empty).Trim();
        var article = ArticleNumber.Normalize(text);
        if (article.Length == 0)
        {
            return null;
        }

        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var byArticle = await db.Products.AsNoTracking().Where(p => p.OrganizationId == organizationId && p.NormalizedArticleNumber == article)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(cancellationToken);
        if (byArticle is not null)
        {
            return byArticle;
        }

        var upper = text.ToUpperInvariant();
        var byCode = await db.ProductBarcodes.AsNoTracking().Where(b => b.Value == text).Join(db.ProductVariants, b => b.ProductVariantId, v => v.Id, (b, v) => (Guid?)v.ProductId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? await db.ProductVariants.AsNoTracking().Where(v => v.Sku == upper).Select(v => (Guid?)v.ProductId).FirstOrDefaultAsync(cancellationToken);
        if (byCode is not null)
        {
            return byCode;
        }

        var bySupplier = await db.SupplierProductReferences.AsNoTracking().Where(r => r.NormalizedSupplierArticleNumber == article).Select(r => r.ProductId)
            .Distinct().Take(2).ToListAsync(cancellationToken);
        return bySupplier.Count == 1 ? bySupplier[0] : null;
    }

    public async Task<ProductDetails> GetDetailsAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = CanSeeCost;
        await using var db = dbFactory.CreateDbContext();
        var p = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == productId, cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
        var variants = await VariantRowsAsync(db, [p.Id], cancellationToken);
        var stock = await AvailableAsync(db, variants.Select(v => v.Id).ToList(), cancellationToken);
        var variantIds = variants.Select(v => v.Id).ToList();
        var barcodes = await db.ProductBarcodes.AsNoTracking().Where(b => variantIds.Contains(b.ProductVariantId))
            .Select(b => new { b.ProductVariantId, Item = new BarcodeItem(b.Id, b.Value, b.Kind, b.IsPrimary) }).ToListAsync(cancellationToken);
        var photos = await db.ProductImages.AsNoTracking().Where(i => i.ProductId == p.Id).OrderBy(i => i.SortOrder)
            .Select(i => new PhotoSummary(i.Id, i.ThumbnailData, i.SortOrder)).ToListAsync(cancellationToken);
        var reference = await db.SupplierProductReferences.AsNoTracking().Where(r => r.ProductId == p.Id).Select(r => r.SupplierArticleNumber).FirstOrDefaultAsync(cancellationToken);
        var system = p.SizeGroupId is { } groupId
            ? await db.SizeGroups.AsNoTracking().Where(g => g.Id == groupId).Select(g => g.System).FirstOrDefaultAsync(cancellationToken)
            : SizeSystem.EU;

        return new ProductDetails(
            p.Id, p.ArticleNumber, p.Name, p.CategoryId,
            await NameAsync(db.Categories, p.CategoryId) ?? string.Empty,
            await NameAsync(db.Brands, p.BrandId),
            p.SupplierId is { } supplierId ? await db.Suppliers.AsNoTracking().Where(s => s.Id == supplierId).Select(s => s.Name).FirstOrDefaultAsync(cancellationToken) : null,
            reference,
            await NameAsync(db.Materials, p.MaterialId),
            p.Audience,
            await NameAsync(db.Seasons, p.SeasonId),
            await NameAsync(db.Collections, p.CollectionId),
            p.DefaultSalePrice, canSeeCost ? p.PurchaseCost : null, p.WholesalePrice, p.MinimumSalePrice, p.ReorderLevel, p.Description, p.IsActive, system,
            p.CreatedAtUtc,
            [.. variants.OrderBy(v => v.Colour ?? string.Empty, StringComparer.CurrentCultureIgnoreCase).ThenBy(v => v.Width ?? string.Empty).ThenBy(v => v.SizeOrder)
                .Select(v => new VariantDetails(v.Id, v.ColourId, v.Colour, v.SizeId, v.Size, v.SizeOrder, v.Width, v.Sku, v.SalePrice, canSeeCost ? v.CostPrice : null,
                    v.ReorderLevel, v.IsActive, stock.GetValueOrDefault(v.Id),
                    [.. barcodes.Where(b => b.ProductVariantId == v.Id).Select(b => b.Item).OrderByDescending(b => b.IsPrimary)]))],
            photos,
            canSeeCost)
        {
            MaximumStockLevel = p.MaximumStockLevel,
            Unit = p.Unit,
            TaxCategoryId = p.TaxCategoryId,
        };

        Task<string?> NameAsync<T>(IQueryable<T> set, Guid? id) where T : NamedMasterEntity =>
            id is null ? Task.FromResult<string?>(null) : set.AsNoTracking().Where(e => e.Id == id).Select(e => e.Name).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Creates an article with its sizes and colours (every combination) and optional photos.</summary>
    public Task<Guid> CreateAsync(ProductInput input, VariantPlan? variants = null, IReadOnlyList<PhotoInput>? photos = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.PurchaseCost is null)
        {
            throw new AppValidationException("Enter the purchase cost.");
        }

        return WithSkuRetryAsync(async () =>
        {
            await using var db = dbFactory.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAddProduct, cancellationToken);
            var writer = await WriterAsync(db, actor, Now, cancellationToken);
            var product = await NewProductAsync(db, writer, input, cancellationToken);
            var plan = variants ?? VariantPlan.None;
            var created = await AddPlanAsync(db, writer, product, [], plan, cancellationToken);
            if (created.Count == 0)
            {
                await writer.AddVariantAsync(product, [], null, null, null, product.DefaultSalePrice, product.PurchaseCost, cancellationToken);
            }

            AddPhotos(db, product.Id, photos, 0);
            AuditTrail.Record(db, writer.NowUtc, actor.Session, AuditActions.ProductCreated, nameof(Domain.Catalog.Product), product.Id.ToString(),
                $"Added article {product.ArticleNumber} '{product.Name}' with {Math.Max(1, created.Count)} size/colour item(s).");
            await SaveAsync(db, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Article {Article} created by {User}", product.ArticleNumber, actor.Session.Username);
            return product.Id;
        });
    }

    /// <summary>
    /// Changes the article's details. A new retail price (or purchase cost) is also given to every size and colour
    /// that had the old one; sizes with their own price keep it. Price changes need "Change prices"; costs also need
    /// "View purchase costs" (a null cost leaves it unchanged).
    /// </summary>
    public async Task UpdateAsync(Guid productId, ProductInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var writer = await WriterAsync(db, actor, Now, cancellationToken);
        var product = await db.Products.SingleOrDefaultAsync(p => p.Id == productId, cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
        var oldRetail = product.DefaultSalePrice;
        var oldCost = product.PurchaseCost;
        var oldArticle = product.ArticleNumber;
        var oldName = product.Name;
        var oldWholesale = product.WholesalePrice;
        var oldMinimum = product.MinimumSalePrice;
        var newCost = input.PurchaseCost ?? oldCost;
        if (input.RetailPrice != oldRetail || input.WholesalePrice != product.WholesalePrice || input.MinimumSalePrice != product.MinimumSalePrice)
        {
            Demand(actor, Permissions.InventoryChangePrices);
        }

        if (newCost != oldCost)
        {
            Demand(actor, Permissions.InventoryChangePrices);
            Demand(actor, Permissions.DashboardPurchaseCosts);
        }

        if (!string.Equals(ArticleNumber.Normalize(input.ArticleNumber), product.NormalizedArticleNumber, StringComparison.Ordinal))
        {
            await writer.EnsureArticleFreeAsync(input.ArticleNumber, product.Id, cancellationToken);
        }

        if (product.CategoryId != input.CategoryId)
        {
            await writer.ActiveCategoryAsync(input.CategoryId, cancellationToken);
        }

        await ApplyInputAsync(db, writer, product, input with { PurchaseCost = newCost }, cancellationToken);
        var variants = await db.ProductVariants.Where(v => v.ProductId == product.Id).ToListAsync(cancellationToken);
        var changed = 0;
        foreach (var variant in variants)
        {
            if (product.DefaultSalePrice != oldRetail && variant.SalePrice == oldRetail)
            {
                variant.ChangeSalePrice(product.DefaultSalePrice);
                db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.SalePrice, oldRetail, product.DefaultSalePrice, writer.NowUtc, actor.Session.UserId, "Article price changed"));
                changed++;
            }

            if (product.PurchaseCost != oldCost && variant.CostPrice == oldCost)
            {
                variant.ChangeCostPrice(product.PurchaseCost);
                db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.CostPrice, oldCost, product.PurchaseCost, writer.NowUtc, actor.Session.UserId, "Article cost changed"));
            }
        }

        var details = oldArticle == product.ArticleNumber ? $"Updated article {product.ArticleNumber}." : $"Updated article {oldArticle}, now {product.ArticleNumber}.";
        if (product.DefaultSalePrice != oldRetail)
        {
            details += $" Retail price {Rs(oldRetail)} → {Rs(product.DefaultSalePrice)} ({changed} item(s)).";
        }

        if (product.PurchaseCost != oldCost)
        {
            details += " Purchase cost changed.";
        }

        AuditTrail.Record(db, writer.NowUtc, actor.Session, AuditActions.ProductUpdated, nameof(Domain.Catalog.Product), product.Id.ToString(), details)
            .With(
                AuditValues.Of(("Article number", oldArticle == product.ArticleNumber ? null : oldArticle), ("Name", oldName == product.Name ? null : oldName),
                    ("Retail price", product.DefaultSalePrice == oldRetail ? null : oldRetail), ("Wholesale price", oldWholesale == product.WholesalePrice ? null : oldWholesale),
                    ("Lowest price", oldMinimum == product.MinimumSalePrice ? null : oldMinimum?.ToString("0.00", CultureInfo.InvariantCulture) ?? "none"),
                    (AuditValues.CostPrefix + " (purchase)", product.PurchaseCost == oldCost ? null : oldCost)),
                AuditValues.Of(("Article number", oldArticle == product.ArticleNumber ? null : product.ArticleNumber), ("Name", oldName == product.Name ? null : product.Name),
                    ("Retail price", product.DefaultSalePrice == oldRetail ? null : product.DefaultSalePrice),
                    ("Wholesale price", oldWholesale == product.WholesalePrice ? null : product.WholesalePrice),
                    ("Lowest price", oldMinimum == product.MinimumSalePrice ? null : product.MinimumSalePrice?.ToString("0.00", CultureInfo.InvariantCulture) ?? "none"),
                    (AuditValues.CostPrefix + " (purchase)", product.PurchaseCost == oldCost ? null : product.PurchaseCost)));
        await SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Switches an article (and so all its sizes) off or on. Off: not sold or offered, history and stock kept.</summary>
    public async Task SetActiveAsync(Guid productId, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var product = await db.Products.SingleOrDefaultAsync(p => p.Id == productId, cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
        if (product.IsActive == active)
        {
            return;
        }

        product.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.ProductStatusChanged, nameof(Domain.Catalog.Product), product.Id.ToString(),
            $"{(active ? "Activated" : "Deactivated")} article {product.ArticleNumber}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Copies an article under a new article number: details, prices, sizes, colours and photos. Stock, barcodes,
    /// history and the supplier's article number are not copied.
    /// </summary>
    public Task<Guid> DuplicateAsync(Guid sourceProductId, string newArticleNumber, string? newName = null, CancellationToken cancellationToken = default) =>
        WithSkuRetryAsync(async () =>
        {
            await using var db = dbFactory.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAddProduct, cancellationToken);
            var writer = await WriterAsync(db, actor, Now, cancellationToken);
            var source = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == sourceProductId, cancellationToken)
                ?? throw new NotFoundException("The article to copy no longer exists.");
            await writer.EnsureArticleFreeAsync(newArticleNumber, null, cancellationToken);
            var category = await db.Categories.AsNoTracking().SingleAsync(c => c.Id == source.CategoryId, cancellationToken);
            var categoryId = category.IsActive ? category.Id : (await writer.ActiveCategoryAsync(category.Id, cancellationToken)).Id;
            var copy = Guard.Domain(() => new Domain.Catalog.Product(source.OrganizationId, newArticleNumber, string.IsNullOrWhiteSpace(newName) ? source.Name : newName,
                categoryId, source.DefaultSalePrice, source.PurchaseCost));
            Guard.Domain(() =>
            {
                copy.Describe(source.Description);
                copy.Classify(categoryId, source.SubCategoryId, source.BrandId, source.SizeGroupId, source.MaterialId, source.CollectionId, source.SeasonId,
                    source.TaxCategoryId, source.Audience);
                copy.SetPricing(source.PurchaseCost, source.DefaultSalePrice, source.WholesalePrice, source.MinimumSalePrice);
                copy.SetSupplier(source.SupplierId);
                copy.SetReorderLevel(source.ReorderLevel);
                copy.SetMaximumStockLevel(source.MaximumStockLevel);
                copy.SetUnit(source.Unit);
            });
            db.Products.Add(copy);

            var created = new List<Domain.Catalog.ProductVariant>();
            var colours = await db.Colours.IgnoreQueryFilters().AsNoTracking().Where(c => c.OrganizationId == source.OrganizationId).ToDictionaryAsync(c => c.Id, cancellationToken);
            var sizes = await db.Sizes.IgnoreQueryFilters().AsNoTracking().Where(s => db.ProductVariants.Any(v => v.ProductId == source.Id && v.SizeId == s.Id))
                .ToDictionaryAsync(s => s.Id, cancellationToken);
            foreach (var v in await db.ProductVariants.AsNoTracking().Where(v => v.ProductId == source.Id).OrderBy(v => v.CreatedAtUtc).ToListAsync(cancellationToken))
            {
                var sku = await writer.NewSkuAsync(copy.NormalizedArticleNumber, v.ColourId is { } c ? colours[c].Code : null, v.SizeId is { } s ? sizes[s].Code : null,
                    v.Width, cancellationToken);
                var variant = new Domain.Catalog.ProductVariant(copy.Id, v.ColourId, v.SizeId, sku, v.SalePrice, v.CostPrice, v.Width);
                variant.SetReorderLevel(v.ReorderLevel);
                variant.SetActive(v.IsActive);
                db.ProductVariants.Add(variant);
                db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.SalePrice, null, v.SalePrice, writer.NowUtc, actor.Session.UserId, $"Copied from article {source.ArticleNumber}"));
                db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.CostPrice, null, v.CostPrice, writer.NowUtc, actor.Session.UserId, $"Copied from article {source.ArticleNumber}"));
                created.Add(variant);
            }

            if (created.Count == 0)
            {
                await writer.AddVariantAsync(copy, [], null, null, null, copy.DefaultSalePrice, copy.PurchaseCost, cancellationToken);
            }

            foreach (var image in await db.ProductImages.AsNoTracking().Where(i => i.ProductId == source.Id).OrderBy(i => i.SortOrder).ToListAsync(cancellationToken))
            {
                db.ProductImages.Add(new ProductImage(copy.Id, image.ColourId, image.Data, image.SortOrder, image.ThumbnailData));
            }

            AuditTrail.Record(db, writer.NowUtc, actor.Session, AuditActions.ProductDuplicated, nameof(Domain.Catalog.Product), copy.Id.ToString(),
                $"Copied article {source.ArticleNumber} as {copy.ArticleNumber} ({created.Count} size/colour item(s)).");
            await SaveAsync(db, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return copy.Id;
        });

    /// <summary>Adds every combination of the given colours, sizes and widths that the article does not have yet.</summary>
    public Task<VariantsAdded> AddVariantsAsync(Guid productId, VariantPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return WithSkuRetryAsync(async () =>
        {
            await using var db = dbFactory.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAddProduct, cancellationToken);
            var writer = await WriterAsync(db, actor, Now, cancellationToken);
            var product = await db.Products.SingleOrDefaultAsync(p => p.Id == productId, cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
            var existing = await db.ProductVariants.Where(v => v.ProductId == product.Id).ToListAsync(cancellationToken);
            if (plan.Colours.Count == 0 && plan.Sizes.Count == 0 && (plan.Widths?.Count ?? 0) == 0)
            {
                throw new AppValidationException("Enter the sizes or colours to add.");
            }

            var created = await AddPlanAsync(db, writer, product, existing, plan, cancellationToken);
            if (created.Count > 0)
            {
                AuditTrail.Record(db, writer.NowUtc, actor.Session, AuditActions.ProductVariantsAdded, nameof(Domain.Catalog.Product), product.Id.ToString(),
                    $"Added {created.Count} size/colour item(s) to article {product.ArticleNumber}: {string.Join(", ", created.Select(v => v.Sku).Take(30))}.");
                await SaveAsync(db, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            return new VariantsAdded(created.Count, plan.Count - created.Count, [.. created.Select(v => v.Sku)]);
        });
    }

    /// <summary>Changes one size/colour item: price (needs "Change prices"), cost (also "View purchase costs"), re-order level, on/off.</summary>
    public async Task UpdateVariantAsync(Guid variantId, VariantUpdate update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var variant = await db.ProductVariants.SingleOrDefaultAsync(v => v.Id == variantId, cancellationToken) ?? throw new NotFoundException("The item no longer exists.");
        var product = await db.Products.SingleAsync(p => p.Id == variant.ProductId, cancellationToken);
        var now = Now;
        var changes = new List<string>();
        var (oldPrice, oldCostPrice) = (variant.SalePrice, variant.CostPrice);
        if (update.RetailPrice != variant.SalePrice)
        {
            Demand(actor, Permissions.InventoryChangePrices);
            if (product.MinimumSalePrice is { } minimum && update.RetailPrice < minimum)
            {
                throw new AppValidationException($"The price cannot be below the article's minimum selling price ({Rs(minimum)}).");
            }

            var old = Guard.Domain(() => variant.ChangeSalePrice(update.RetailPrice));
            db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.SalePrice, old, variant.SalePrice, now, actor.Session.UserId, "Price of one size/colour"));
            changes.Add($"price {Rs(old)} → {Rs(variant.SalePrice)}");
        }

        if (update.PurchaseCost is { } cost && cost != variant.CostPrice)
        {
            Demand(actor, Permissions.InventoryChangePrices);
            Demand(actor, Permissions.DashboardPurchaseCosts);
            var old = Guard.Domain(() => variant.ChangeCostPrice(cost));
            db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.CostPrice, old, variant.CostPrice, now, actor.Session.UserId, "Cost of one size/colour"));
            changes.Add("purchase cost changed");
        }

        if (update.ReorderLevel != variant.ReorderLevel)
        {
            Guard.Domain(() => variant.SetReorderLevel(update.ReorderLevel));
            changes.Add($"re-order level {update.ReorderLevel?.ToString(CultureInfo.InvariantCulture) ?? "as article"}");
        }

        if (update.IsActive != variant.IsActive)
        {
            variant.SetActive(update.IsActive);
            changes.Add(update.IsActive ? "switched on" : "switched off");
        }

        if (changes.Count == 0)
        {
            return;
        }

        AuditTrail.Record(db, now, actor.Session, AuditActions.ProductVariantUpdated, nameof(Domain.Catalog.ProductVariant), variant.Id.ToString(),
                $"{variant.Sku}: {string.Join(", ", changes)}.")
            .With(AuditValues.Of(("Retail price", oldPrice == variant.SalePrice ? null : oldPrice), (AuditValues.CostPrefix + " (purchase)", oldCostPrice == variant.CostPrice ? null : oldCostPrice)),
                AuditValues.Of(("Retail price", oldPrice == variant.SalePrice ? null : variant.SalePrice), (AuditValues.CostPrefix + " (purchase)", oldCostPrice == variant.CostPrice ? null : variant.CostPrice)));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Changes the retail prices of several articles at once (all their sizes and colours), in one transaction with a
    /// price-history row per item. Nothing changes when any new price would be invalid.
    /// </summary>
    public Task<BulkPriceResult> BulkChangeRetailPricesAsync(IReadOnlyCollection<Guid> productIds, PriceChange change, string? reason,
        CancellationToken cancellationToken = default) =>
        BulkChangeAsync(productIds, change, reason, PriceType.SalePrice, cancellationToken);

    /// <summary>Changes the purchase costs of several articles at once (needs "Change prices" and "View purchase costs").</summary>
    public Task<BulkPriceResult> BulkChangeCostsAsync(IReadOnlyCollection<Guid> productIds, PriceChange change, string? reason,
        CancellationToken cancellationToken = default) =>
        BulkChangeAsync(productIds, change, reason, PriceType.CostPrice, cancellationToken);

    /// <summary>Adds a manufacturer's barcode (EAN-13, UPC-A, EAN-8 checked by their check digit; anything else Code 128).</summary>
    public async Task AddBarcodeAsync(Guid variantId, string barcode, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var variant = await db.ProductVariants.AsNoTracking().SingleOrDefaultAsync(v => v.Id == variantId, cancellationToken) ?? throw new NotFoundException("The item no longer exists.");
        var writer = await WriterAsync(db, actor, Now, cancellationToken);
        var (value, kind) = await writer.FreeBarcodeAsync(barcode, variant.Id, cancellationToken);
        var isPrimary = !await db.ProductBarcodes.AnyAsync(b => b.ProductVariantId == variant.Id, cancellationToken);
        db.ProductBarcodes.Add(new ProductBarcode(variant.Id, value, kind, isPrimary));
        AuditTrail.Record(db, writer.NowUtc, actor.Session, AuditActions.ProductBarcodeAdded, nameof(ProductBarcode), variant.Id.ToString(), $"{variant.Sku}: barcode {value} ({kind}).");
        await SaveBarcodeAsync(db, value, cancellationToken);
    }

    /// <summary>
    /// Gives every size and colour of the article that has no barcode yet the shop's own Code 128 barcode, which
    /// encodes its SKU. Returns how many were created.
    /// </summary>
    public async Task<int> GenerateBarcodesAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId, cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
        var variants = await db.ProductVariants.AsNoTracking().Where(v => v.ProductId == productId && !db.ProductBarcodes.Any(b => b.ProductVariantId == v.Id))
            .OrderBy(v => v.Sku).ToListAsync(cancellationToken);
        var skus = variants.Select(v => v.Sku).ToList();
        var taken = (await db.ProductBarcodes.Where(b => skus.Contains(b.Value)).Select(b => b.Value).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var count = 0;
        foreach (var variant in variants.Where(v => !taken.Contains(v.Sku)))
        {
            db.ProductBarcodes.Add(new ProductBarcode(variant.Id, variant.Sku, BarcodeKind.Code128, isPrimary: true));
            count++;
        }

        if (count == 0)
        {
            return 0;
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.ProductBarcodeAdded, nameof(Domain.Catalog.Product), product.Id.ToString(),
            $"Created {count} Code 128 barcode(s) for article {product.ArticleNumber}.");
        await SaveBarcodeAsync(db, null, cancellationToken);
        return count;
    }

    public async Task RemoveBarcodeAsync(Guid barcodeId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var barcode = await db.ProductBarcodes.SingleOrDefaultAsync(b => b.Id == barcodeId, cancellationToken) ?? throw new NotFoundException("The barcode was already removed.");
        db.ProductBarcodes.Remove(barcode);
        if (barcode.IsPrimary)
        {
            var next = await db.ProductBarcodes.Where(b => b.ProductVariantId == barcode.ProductVariantId && b.Id != barcode.Id).OrderBy(b => b.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
            if (next is not null)
            {
                await db.SaveChangesAsync(cancellationToken); // the single-primary index needs the old primary gone first
                next.SetPrimary(true);
            }
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.ProductBarcodeRemoved, nameof(ProductBarcode), barcode.ProductVariantId.ToString(), $"Removed barcode {barcode.Value}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task AddPhotoAsync(Guid productId, PhotoInput photo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(photo);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId, cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
        var orders = await db.ProductImages.Where(i => i.ProductId == productId).Select(i => i.SortOrder).ToListAsync(cancellationToken);
        if (orders.Count >= ProductImage.MaxPerProduct)
        {
            throw new AppValidationException($"An article can have at most {ProductImage.MaxPerProduct} photos. Remove one first.");
        }

        AddPhotos(db, productId, [photo], orders.Count == 0 ? 0 : orders.Max() + 1);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.ProductPhotoAdded, nameof(Domain.Catalog.Product), productId.ToString(), $"Added a photo to article {product.ArticleNumber}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RemovePhotoAsync(Guid photoId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var photo = await db.ProductImages.SingleOrDefaultAsync(i => i.Id == photoId, cancellationToken) ?? throw new NotFoundException("The photo was already removed.");
        db.ProductImages.Remove(photo);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.ProductPhotoRemoved, nameof(Domain.Catalog.Product), photo.ProductId.ToString(), "Removed a product photo.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Makes a photo the main one (shown in lists); the others keep their order behind it.</summary>
    public async Task SetMainPhotoAsync(Guid photoId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryEditProduct, cancellationToken);
        var photo = await db.ProductImages.SingleOrDefaultAsync(i => i.Id == photoId, cancellationToken) ?? throw new NotFoundException("The photo no longer exists.");
        var photos = await db.ProductImages.Where(i => i.ProductId == photo.ProductId).OrderBy(i => i.SortOrder).ToListAsync(cancellationToken);
        var order = 1;
        foreach (var other in photos.Where(p => p.Id != photo.Id))
        {
            other.SetSortOrder(order++);
        }

        photo.SetSortOrder(0);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.ProductUpdated, nameof(Domain.Catalog.Product), photo.ProductId.ToString(), "Chose the main photo.");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<byte[]> GetPhotoAsync(Guid photoId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        return await db.ProductImages.AsNoTracking().Where(i => i.Id == photoId).Select(i => i.Data).FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("The photo no longer exists.");
    }

    /// <summary>Price changes of the article, newest first. Cost changes only for people who may see costs.</summary>
    public async Task<IReadOnlyList<PriceHistoryItem>> GetPriceHistoryAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = CanSeeCost;
        await using var db = dbFactory.CreateDbContext();
        var variants = (await VariantRowsAsync(db, [productId], cancellationToken)).ToDictionary(v => v.Id);
        var ids = variants.Keys.ToList();
        var rows = await db.PriceHistories.AsNoTracking().Where(h => ids.Contains(h.ProductVariantId) && (canSeeCost || h.PriceType == PriceType.SalePrice))
            .OrderByDescending(h => h.ChangedAtUtc).Take(1000)
            .Select(h => new { h.ChangedAtUtc, h.ProductVariantId, h.PriceType, h.OldPrice, h.NewPrice, h.Reason, User = db.Users.Where(u => u.Id == h.ChangedByUserId).Select(u => u.DisplayName).FirstOrDefault() })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new PriceHistoryItem(r.ChangedAtUtc, variants[r.ProductVariantId].Label, r.PriceType, r.OldPrice, r.NewPrice, r.User, r.Reason))];
    }

    /// <summary>Rows for a spreadsheet of the articles matching the filter (one row per size and colour).</summary>
    public async Task<IReadOnlyList<ProductExportRow>> GetExportRowsAsync(ProductQuery filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.DataExport, cancellationToken);
        Demand(actor, Permissions.InventoryViewStock);
        var canSeeCost = actor.Permissions.Contains(Permissions.DashboardPurchaseCosts);
        var all = new List<ProductListItem>();
        for (var page = 1; ; page++)
        {
            var result = await SearchAsync(filter with { Page = page, PageSize = ProductQuery.MaxPageSize }, cancellationToken);
            all.AddRange(result.Items);
            if (page >= result.PageCount || all.Count >= 20_000)
            {
                break;
            }
        }

        var rows = new List<ProductExportRow>();
        foreach (var item in all)
        {
            var d = await GetDetailsAsync(item.Id, cancellationToken);
            foreach (var v in d.Variants)
            {
                rows.Add(new ProductExportRow(d.ArticleNumber, d.Name, d.Category, canSeeCost ? v.PurchaseCost : null, v.RetailPrice, v.Colour, v.Size,
                    SizeLabels.SystemName(d.SizeSystem), v.Width, d.Brand, d.Supplier, d.SupplierArticleReference, d.Material, CatalogText.Gender(d.Gender), d.Season,
                    d.Collection, d.WholesalePrice, d.MinimumSalePrice, v.ReorderLevel ?? d.ReorderLevel, (v.Barcodes.Count > 0 ? v.Barcodes[0].Value : null), d.Notes, v.Sku, v.Available,
                    d.IsActive && v.IsActive) { MaximumStock = d.MaximumStockLevel, Unit = d.Unit });
            }
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.ProductsExported, nameof(Domain.Catalog.Product), null,
            $"Exported {all.Count} article(s), {rows.Count} row(s){(canSeeCost ? " with costs" : string.Empty)}.");
        await db.SaveChangesAsync(cancellationToken);
        return rows;
    }

    // ----- shared with the import -----

    internal static async Task<Domain.Catalog.Product> NewProductAsync(IAppDbContext db, CatalogWriter writer, ProductInput input, CancellationToken cancellationToken)
    {
        await writer.EnsureArticleFreeAsync(input.ArticleNumber, null, cancellationToken);
        var category = await writer.ActiveCategoryAsync(input.CategoryId, cancellationToken);
        var product = Guard.Domain(() => new Domain.Catalog.Product(writer.OrganizationId, input.ArticleNumber, input.Name, category.Id, input.RetailPrice,
            input.PurchaseCost ?? 0));
        db.Products.Add(product);
        await ApplyInputAsync(db, writer, product, input, cancellationToken);
        return product;
    }

    internal static async Task<List<Domain.Catalog.ProductVariant>> AddPlanAsync(IAppDbContext db, CatalogWriter writer, Domain.Catalog.Product product,
        IReadOnlyCollection<Domain.Catalog.ProductVariant> existing, VariantPlan plan, CancellationToken cancellationToken,
        Func<string?, string?, string?, (decimal Retail, decimal Cost)>? priceOf = null)
    {
        if (plan.Count > VariantPlan.MaxVariants)
        {
            throw new AppValidationException($"That makes {plan.Count} sizes and colours. Add at most {VariantPlan.MaxVariants} at a time.");
        }

        var sizeLabels = plan.SizeSystem == SizeSystem.FreeSize && plan.Sizes.Count == 0 ? [SizeLabels.FreeSize] : plan.Sizes;
        var group = sizeLabels.Count > 0 ? await writer.SizeGroupAsync(plan.SizeSystem, cancellationToken) : null;
        if (group is not null && product.SizeGroupId is null)
        {
            Guard.Domain(() => product.Classify(product.CategoryId, product.SubCategoryId, product.BrandId, group.Id, product.MaterialId, product.CollectionId,
                product.SeasonId, product.TaxCategoryId, product.Audience));
        }

        var colours = new List<Colour?>();
        foreach (var name in plan.Colours)
        {
            colours.Add(await writer.ColourAsync(name, cancellationToken));
        }

        var sizes = new List<Size?>();
        foreach (var label in sizeLabels)
        {
            sizes.Add(await writer.SizeAsync(group!, label, cancellationToken));
        }

        IReadOnlyList<string?> widths = plan.Widths is { Count: > 0 } w ? [.. w] : [null];
        colours = colours.Count == 0 ? [null] : colours;
        sizes = sizes.Count == 0 ? [null] : sizes;
        var all = existing.ToList();
        var created = new List<Domain.Catalog.ProductVariant>();
        foreach (var colour in colours)
        {
            foreach (var width in widths)
            {
                foreach (var size in sizes)
                {
                    if (colour is null && size is null && width is null)
                    {
                        continue;
                    }

                    var (retail, cost) = priceOf?.Invoke(colour?.Name, size?.Label, width) ?? (product.DefaultSalePrice, product.PurchaseCost);
                    var variant = await writer.AddVariantAsync(product, all, colour, size, width, retail, cost, cancellationToken);
                    if (variant is not null)
                    {
                        all.Add(variant);
                        created.Add(variant);
                    }
                }
            }
        }

        return created;
    }

    internal static async Task ApplyInputAsync(IAppDbContext db, CatalogWriter writer, Domain.Catalog.Product product, ProductInput input, CancellationToken cancellationToken)
    {
        var brand = await writer.BrandAsync(input.Brand, cancellationToken);
        var material = await writer.MaterialAsync(input.Material, cancellationToken);
        var season = await writer.SeasonAsync(input.Season, cancellationToken);
        var collection = await writer.CollectionAsync(input.Collection, cancellationToken);
        var supplier = await writer.SupplierAsync(input.Supplier, cancellationToken);
        var taxCategoryId = product.TaxCategoryId;
        if (input.ChangesTaxCategory && input.TaxCategoryId != product.TaxCategoryId)
        {
            taxCategoryId = input.TaxCategoryId is { } wanted
                ? await db.TaxCategories.AsNoTracking().Where(t => t.Id == wanted && t.IsActive).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(cancellationToken)
                  ?? throw new AppValidationException("The chosen tax group no longer exists or is switched off. Choose another one.")
                : null;
        }

        Guard.Domain(() =>
        {
            product.ChangeArticleNumber(input.ArticleNumber);
            product.Rename(input.Name);
            product.Describe(input.Notes);
            product.Classify(input.CategoryId, product.SubCategoryId, brand?.Id, product.SizeGroupId, material?.Id, collection?.Id, season?.Id, taxCategoryId,
                input.Gender);
            product.SetPricing(input.PurchaseCost ?? product.PurchaseCost, input.RetailPrice, input.WholesalePrice, input.MinimumSalePrice);
            product.SetSupplier(supplier?.Id);
            product.SetMaximumStockLevel(null);
            product.SetReorderLevel(input.ReorderLevel);
            product.SetMaximumStockLevel(input.MaximumStockLevel);
            product.SetUnit(input.Unit);
        });
        await writer.SetSupplierReferenceAsync(product, supplier, input.SupplierArticleReference, cancellationToken);
    }

    internal static void AddPhotos(IAppDbContext db, Guid productId, IReadOnlyList<PhotoInput>? photos, int firstOrder)
    {
        if (photos is null)
        {
            return;
        }

        if (photos.Count > ProductImage.MaxPerProduct)
        {
            throw new AppValidationException($"An article can have at most {ProductImage.MaxPerProduct} photos.");
        }

        var order = firstOrder;
        foreach (var photo in photos)
        {
            db.ProductImages.Add(Guard.Domain(() => new ProductImage(productId, null, photo.Photo, order++, photo.Thumbnail)));
        }
    }

    internal static async Task<CatalogWriter> WriterAsync(IAppDbContext db, Actor actor, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        return new CatalogWriter(db, organizationId, nowUtc, actor.Session.UserId);
    }

    internal static async Task SaveAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (UniqueViolation.Involves(ex, "NormalizedArticleNumber"))
        {
            throw new AppValidationException("Another person has just added an article with this article number. Use another article number.", ex);
        }
        catch (DbUpdateException ex) when (UniqueViolation.Involves(ex, "ProductBarcodes"))
        {
            throw new AppValidationException("One of the barcodes is already used by another item.", ex);
        }
    }

    private static void Demand(Actor actor, string permission)
    {
        if (!actor.Permissions.Contains(permission))
        {
            throw new PermissionDeniedException(
                $"Your role does not allow this ({Permissions.All.GetValueOrDefault(permission, permission)}). Ask an administrator if you need it.")
            {
                Permission = permission,
            };
        }
    }

    private static async Task SaveBarcodeAsync(IAppDbContext db, string? value, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (UniqueViolation.Involves(ex, "ProductBarcodes"))
        {
            throw new AppValidationException(value is null ? "A barcode is already used by another item." : $"The barcode {value} is already used by another item.", ex);
        }
    }

    private static string Rs(decimal amount) => Sales.TillMath.Rs(amount);

    private async Task<BulkPriceResult> BulkChangeAsync(IReadOnlyCollection<Guid> productIds, PriceChange change, string? reason, PriceType type,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        ArgumentNullException.ThrowIfNull(change);
        if (productIds.Count == 0)
        {
            throw new AppValidationException("Select the articles to change.");
        }

        if (change.Mode == PriceChangeMode.SetTo && change.Value < 0)
        {
            throw new AppValidationException("A price cannot be negative.");
        }

        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryChangePrices, cancellationToken);
        if (type == PriceType.CostPrice)
        {
            Demand(actor, Permissions.DashboardPurchaseCosts);
        }

        var now = Now;
        var ids = productIds.Distinct().ToList();
        var products = await db.Products.Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken);
        var variants = await db.ProductVariants.Where(v => ids.Contains(v.ProductId)).ToListAsync(cancellationToken);
        var note = string.IsNullOrWhiteSpace(reason) ? "Bulk price change" : reason.Trim();
        var changed = 0;
        foreach (var product in products)
        {
            var name = $"Article {product.ArticleNumber}";
            if (type == PriceType.SalePrice)
            {
                var newDefault = NewPrice(change, product.DefaultSalePrice, name);
                if (product.MinimumSalePrice is { } minimum && newDefault < minimum)
                {
                    throw new AppValidationException($"{name}: the new retail price {Rs(newDefault)} is below its minimum selling price {Rs(minimum)}.");
                }

                Guard.Domain(() => product.SetPricing(product.PurchaseCost, newDefault, product.WholesalePrice, product.MinimumSalePrice));
            }
            else
            {
                var newCost = NewPrice(change, product.PurchaseCost, name);
                Guard.Domain(() => product.SetPricing(newCost, product.DefaultSalePrice, product.WholesalePrice, product.MinimumSalePrice));
            }

            foreach (var variant in variants.Where(v => v.ProductId == product.Id))
            {
                var current = type == PriceType.SalePrice ? variant.SalePrice : variant.CostPrice;
                var updated = NewPrice(change, current, $"{name} ({variant.Sku})");
                if (updated == current)
                {
                    continue;
                }

                if (type == PriceType.SalePrice && product.MinimumSalePrice is { } min && updated < min)
                {
                    throw new AppValidationException($"{name} ({variant.Sku}): the new price {Rs(updated)} is below the minimum selling price {Rs(min)}.");
                }

                var old = type == PriceType.SalePrice ? variant.ChangeSalePrice(updated) : variant.ChangeCostPrice(updated);
                db.PriceHistories.Add(new PriceHistory(variant.Id, type, old, updated, now, actor.Session.UserId, Truncate(note)));
                changed++;
            }
        }

        var what = type == PriceType.SalePrice ? "retail prices" : "purchase costs";
        var how = change.Mode switch
        {
            PriceChangeMode.SetTo => $"set to {Rs(change.Value)}",
            PriceChangeMode.ChangeByAmount => $"changed by {Rs(change.Value)}",
            _ => $"changed by {change.Value.ToString("0.##", CultureInfo.InvariantCulture)}%",
        };
        AuditTrail.Record(db, now, actor.Session, type == PriceType.SalePrice ? AuditActions.ProductPricesChanged : AuditActions.ProductCostsChanged,
            nameof(Domain.Catalog.Product), null,
            $"{char.ToUpperInvariant(what[0])}{what[1..]} of {products.Count} article(s) {(type == PriceType.SalePrice ? how : "changed")}: {changed} item(s). {string.Join(", ", products.Select(p => p.ArticleNumber).Take(40))}. {note}")
            .With(newValues: AuditValues.Of((type == PriceType.SalePrice ? "Retail price" : AuditValues.CostPrefix + " (purchase)", how)), reason: reason);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} changed {What} of {Count} articles", actor.Session.Username, what, products.Count);
        return new BulkPriceResult(products.Count, changed);

        static decimal NewPrice(PriceChange change, decimal current, string name)
        {
            var value = change.Apply(current);
            return value < 0 ? throw new AppValidationException($"{name}: the new price would be below zero.")
                : decimal.Round(value, Money.AmountDecimals) != value ? Money.Round(value) : value;
        }

        static string Truncate(string text) => text.Length > PriceHistory.ReasonMaxLength ? text[..PriceHistory.ReasonMaxLength] : text;
    }

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private async Task<T> WithSkuRetryAsync<T>(Func<Task<T>> body)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await body();
            }
            catch (DbUpdateException ex) when (attempt < SkuRetries && UniqueViolation.Involves(ex, "Sku"))
            {
                // Someone saved the same SKU between our check and our save: build the SKUs again.
                logger.LogInformation("SKU collision while saving, attempt {Attempt}", attempt);
            }
        }
    }

    /// <summary>
    /// Articles matching a typed or scanned text (article number, name, SKU, barcode or supplier's article number),
    /// best matches first: the exact article number, then codes, then article numbers starting with the text.
    /// </summary>
    internal static IOrderedQueryable<Domain.Catalog.Product> Matching(IAppDbContext db, IQueryable<Domain.Catalog.Product> products, string? search)
    {
        var text = (search ?? string.Empty).Trim();
        var article = ArticleNumber.Normalize(text);
        if (article.Length == 0)
        {
            return products.OrderBy(p => p.NormalizedArticleNumber.Length).ThenBy(p => p.NormalizedArticleNumber);
        }

        var upper = text.ToUpperInvariant();
        var codeMatches = db.ProductVariants.Where(v => v.Sku == upper || db.ProductBarcodes.Any(b => b.ProductVariantId == v.Id && b.Value == text))
            .Select(v => v.ProductId);
        var supplierMatches = db.SupplierProductReferences.Where(r => r.NormalizedSupplierArticleNumber == article).Select(r => r.ProductId);
#pragma warning disable CA1862 // EF Core translates ToUpper() to SQL; a comparison type cannot be translated
        products = products.Where(p => p.NormalizedArticleNumber.Contains(article) || p.Name.ToUpper().Contains(upper)
            || codeMatches.Contains(p.Id) || supplierMatches.Contains(p.Id));
#pragma warning restore CA1862
        return products
            .OrderBy(p => p.NormalizedArticleNumber == article ? 0
                : codeMatches.Contains(p.Id) ? 1
                : p.NormalizedArticleNumber.StartsWith(article) ? 2
                : p.NormalizedArticleNumber.Contains(article) ? 3
                : supplierMatches.Contains(p.Id) ? 4 : 5)
            .ThenBy(p => p.NormalizedArticleNumber.Length)
            .ThenBy(p => p.NormalizedArticleNumber);
    }

    internal sealed record VariantRow(Guid Id, Guid ProductId, Guid? ColourId, string? Colour, Guid? SizeId, string? Size, int SizeOrder, string? Width, string Sku,
        decimal SalePrice, decimal CostPrice, int? ReorderLevel, bool IsActive)
    {
        public string Label => string.Join(" / ", new[] { Colour, Size, Width }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : "Standard";
    }

    internal static async Task<List<VariantRow>> VariantRowsAsync(IAppDbContext db, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        await db.ProductVariants.AsNoTracking().Where(v => productIds.Contains(v.ProductId))
            .Select(v => new VariantRow(
                v.Id, v.ProductId, v.ColourId,
                db.Colours.Where(c => c.Id == v.ColourId).Select(c => c.Name).FirstOrDefault(),
                v.SizeId,
                db.Sizes.Where(s => s.Id == v.SizeId).Select(s => s.Label).FirstOrDefault(),
                db.Sizes.Where(s => s.Id == v.SizeId).Select(s => s.SortOrder).FirstOrDefault(),
                v.Width, v.Sku, v.SalePrice, v.CostPrice, v.ReorderLevel, v.IsActive))
            .ToListAsync(cancellationToken);

    /// <summary>Pairs available (on hand less reserved) per variant, over all warehouses or one.</summary>
    internal static async Task<Dictionary<Guid, int>> AvailableAsync(IAppDbContext db, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken,
        Guid? warehouseId = null) =>
        (await db.InventoryBalances.AsNoTracking().Where(b => variantIds.Contains(b.ProductVariantId) && (warehouseId == null || b.WarehouseId == warehouseId))
            .GroupBy(b => b.ProductVariantId)
            .Select(g => new { g.Key, Quantity = g.Sum(b => b.QuantityOnHand - b.QuantityReserved) })
            .ToListAsync(cancellationToken)).ToDictionary(x => x.Key, x => x.Quantity);

    internal static async Task<Dictionary<Guid, byte[]>> ThumbnailsAsync(IAppDbContext db, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        var images = await db.ProductImages.AsNoTracking().Where(i => productIds.Contains(i.ProductId) && i.ThumbnailData != null)
            .Select(i => new { i.Id, i.ProductId, i.SortOrder }).ToListAsync(cancellationToken);
        var main = images.GroupBy(i => i.ProductId).Select(g => g.OrderBy(i => i.SortOrder).First().Id).ToList();
        return (await db.ProductImages.AsNoTracking().Where(i => main.Contains(i.Id)).Select(i => new { i.ProductId, i.ThumbnailData }).ToListAsync(cancellationToken))
            .ToDictionary(i => i.ProductId, i => i.ThumbnailData!);
    }
}

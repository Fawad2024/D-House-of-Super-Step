using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Purchasing;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Catalog;

/// <summary>
/// Shared work of creating articles inside one unit of work: finding or creating brands, suppliers, materials,
/// seasons, collections, colours and sizes by name, and generating unique SKUs. Entities added in the same unit of
/// work are remembered, because database queries do not see unsaved rows.
/// </summary>
internal sealed class CatalogWriter(IAppDbContext db, Guid organizationId, DateTime nowUtc, Guid? userId)
{
    private readonly Dictionary<string, object> _named = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Colour> _colours = new(StringComparer.Ordinal);
    private readonly HashSet<string> _colourCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<SizeSystem, SizeGroup> _groups = [];
    private readonly Dictionary<(Guid, string), Size> _sizes = [];
    private readonly Dictionary<Guid, int> _sizeCounts = [];
    private readonly HashSet<string> _skus = new(StringComparer.Ordinal);
    private readonly HashSet<string> _barcodes = new(StringComparer.Ordinal);

    public Guid OrganizationId => organizationId;

    public DateTime NowUtc => nowUtc;

    public async Task<Category> ActiveCategoryAsync(Guid categoryId, CancellationToken cancellationToken)
    {
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId && c.OrganizationId == organizationId, cancellationToken)
            ?? throw new AppValidationException("Choose a category.");
        return category.IsActive ? category : throw new AppValidationException($"The category '{category.Name}' is switched off. Choose another category.");
    }

    public async Task<Category?> CategoryByNameAsync(string name, CancellationToken cancellationToken)
    {
        var key = Check.NormalizeKey(name);
        return await db.Categories.SingleOrDefaultAsync(c => c.OrganizationId == organizationId && c.NormalizedName == key, cancellationToken);
    }

    public Task<Brand?> BrandAsync(string? name, CancellationToken cancellationToken) =>
        NamedAsync(db.Brands, name, "brand", n => new Brand(organizationId, n), cancellationToken);

    public Task<Material?> MaterialAsync(string? name, CancellationToken cancellationToken) =>
        NamedAsync(db.Materials, name, "material", n => new Material(organizationId, n), cancellationToken);

    public Task<Season?> SeasonAsync(string? name, CancellationToken cancellationToken) =>
        NamedAsync(db.Seasons, name, "season", n => new Season(organizationId, n), cancellationToken);

    public Task<Collection?> CollectionAsync(string? name, CancellationToken cancellationToken) =>
        NamedAsync(db.Collections, name, "collection", n => new Collection(organizationId, n), cancellationToken);

    /// <summary>Finds a supplier by name, or creates one with the next free code (S0001…); details are added on the Suppliers page.</summary>
    public async Task<Supplier?> SupplierAsync(string? name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var display = Guard.Domain(() => Check.Required(name, Supplier.NameMaxLength, "Supplier name"));
        var key = "supplier:" + Check.NormalizeKey(display);
        if (_named.TryGetValue(key, out var cached))
        {
            return (Supplier)cached;
        }

        var upper = display.ToUpperInvariant();
#pragma warning disable CA1862 // EF Core translates ToUpper() to SQL; string.Equals with a comparison type cannot be translated
        var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.OrganizationId == organizationId && s.Name.ToUpper() == upper, cancellationToken);
#pragma warning restore CA1862
        if (supplier is null)
        {
            var codes = (await db.Suppliers.IgnoreQueryFilters().Where(s => s.OrganizationId == organizationId).Select(s => s.NormalizedCode)
                .ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
            codes.UnionWith(_named.Values.OfType<Supplier>().Select(s => s.NormalizedCode));
            var number = codes.Count + 1;
            while (codes.Contains($"S{number:0000}"))
            {
                number++;
            }

            supplier = Guard.Domain(() => new Supplier(organizationId, $"S{number:0000}", display));
            db.Suppliers.Add(supplier);
        }
        else if (!supplier.IsActive)
        {
            throw new AppValidationException($"The supplier '{supplier.Name}' is switched off.");
        }

        _named[key] = supplier;
        return supplier;
    }

    /// <summary>Finds a colour by name, or creates it with a unique short code (Black → BLK).</summary>
    public async Task<Colour?> ColourAsync(string? name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var display = Guard.Domain(() => Check.Required(name, NamedMasterEntity.NameMaxLength, "Colour"));
        var key = Check.NormalizeKey(display);
        if (_colours.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var colour = await db.Colours.IgnoreQueryFilters().SingleOrDefaultAsync(c => c.OrganizationId == organizationId && c.NormalizedName == key, cancellationToken);
        if (colour is null)
        {
            if (_colourCodes.Count == 0)
            {
                _colourCodes.UnionWith(await db.Colours.IgnoreQueryFilters().Where(c => c.OrganizationId == organizationId).Select(c => c.Code)
                    .ToListAsync(cancellationToken));
            }

            var suggested = Guard.Domain(() => ColourCodes.Suggest(display));
            var code = suggested;
            for (var n = 2; _colourCodes.Contains(code); n++)
            {
                code = $"{suggested}{n}";
            }

            colour = Guard.Domain(() => new Colour(organizationId, display, code));
            db.Colours.Add(colour);
        }
        else if (colour.IsDeleted || !colour.IsActive)
        {
            colour.Restore();
            colour.SetActive(true);
        }

        _colourCodes.Add(colour.Code);
        _colours[key] = colour;
        return colour;
    }

    /// <summary>The shop's size group for a size system (EU, UK… one shared list per system).</summary>
    public async Task<SizeGroup> SizeGroupAsync(SizeSystem system, CancellationToken cancellationToken)
    {
        if (_groups.TryGetValue(system, out var cached))
        {
            return cached;
        }

        var group = await db.SizeGroups.Where(g => g.OrganizationId == organizationId && g.System == system).OrderBy(g => g.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (group is null)
        {
            var name = SizeLabels.SystemName(system);
            var key = Check.NormalizeKey(name);
            group = await db.SizeGroups.IgnoreQueryFilters().SingleOrDefaultAsync(g => g.OrganizationId == organizationId && g.NormalizedName == key, cancellationToken);
            if (group is null)
            {
                group = new SizeGroup(organizationId, name, system);
                db.SizeGroups.Add(group);
            }
        }

        _groups[system] = group;
        return group;
    }

    public async Task<Size> SizeAsync(SizeGroup group, string label, CancellationToken cancellationToken)
    {
        var display = Guard.Domain(() => SizeLabels.Normalize(label));
        var key = Check.NormalizeKey(display);
        if (_sizes.TryGetValue((group.Id, key), out var cached))
        {
            return cached;
        }

        var size = await db.Sizes.IgnoreQueryFilters().SingleOrDefaultAsync(s => s.SizeGroupId == group.Id && s.NormalizedLabel == key, cancellationToken);
        if (size is null)
        {
            if (!_sizeCounts.TryGetValue(group.Id, out var count))
            {
                count = await db.Sizes.IgnoreQueryFilters().CountAsync(s => s.SizeGroupId == group.Id, cancellationToken);
            }

            _sizeCounts[group.Id] = count + 1;
            size = Guard.Domain(() => new Size(group.Id, display, SizeLabels.SortOrder(display, count), SizeLabels.Code(display)));
            db.Sizes.Add(size);
        }
        else if (size.IsDeleted || !size.IsActive)
        {
            size.Restore();
            size.SetActive(true);
        }

        _sizes[(group.Id, key)] = size;
        return size;
    }

    /// <summary>
    /// A SKU from the article number and the colour, size and width codes that no other variant uses. When the
    /// natural SKU is taken (for example article "1056-BLK" size 36 and article "1056" black 36 both give
    /// 1056-BLK-36), a suffix is added: 1056-BLK-36-2. The unique index still guards against a simultaneous save.
    /// </summary>
    public async Task<string> NewSkuAsync(string normalizedArticleNumber, string? colourCode, string? sizeCode, string? width, CancellationToken cancellationToken)
    {
        var baseSku = Guard.Domain(() => Sku.Create(normalizedArticleNumber, colourCode, sizeCode, width));
        var prefix = baseSku + "-";
        var taken = (await db.ProductVariants.IgnoreQueryFilters().Where(v => v.Sku == baseSku || v.Sku.StartsWith(prefix)).Select(v => v.Sku)
            .ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        for (var attempt = 1; ; attempt++)
        {
            var candidate = Sku.WithSuffix(baseSku, attempt);
            if (!taken.Contains(candidate) && _skus.Add(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>Adds a variant (colour × size × width) unless the article already has it; returns null when it exists.</summary>
    public async Task<ProductVariant?> AddVariantAsync(Product product, IReadOnlyCollection<ProductVariant> existing, Colour? colour, Size? size, string? width,
        decimal retailPrice, decimal purchaseCost, CancellationToken cancellationToken)
    {
        var normalizedWidth = Guard.Domain(() => ProductVariant.NormalizeWidth(width));
        var key = ProductVariant.KeyFor(colour?.Id, size?.Id, normalizedWidth);
        if (existing.Any(v => v.VariantKey == key))
        {
            return null;
        }

        var sku = await NewSkuAsync(product.NormalizedArticleNumber, colour?.Code, size?.Code, normalizedWidth, cancellationToken);
        var variant = Guard.Domain(() => new ProductVariant(product.Id, colour?.Id, size?.Id, sku, retailPrice, purchaseCost, normalizedWidth));
        db.ProductVariants.Add(variant);
        db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.SalePrice, null, retailPrice, nowUtc, userId, "New size or colour"));
        db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.CostPrice, null, purchaseCost, nowUtc, userId, "New size or colour"));
        return variant;
    }

    public async Task EnsureArticleFreeAsync(string articleNumber, Guid? exceptProductId, CancellationToken cancellationToken)
    {
        var (display, normalized) = Guard.Domain(() => ArticleNumber.Parse(articleNumber));
        var existing = await db.Products.IgnoreQueryFilters().Where(p => p.OrganizationId == organizationId && p.NormalizedArticleNumber == normalized && p.Id != exceptProductId)
            .Select(p => p.ArticleNumber).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            throw new AppValidationException(existing == display
                ? $"Article {display} already exists. Open it from the product list, or use another article number."
                : $"Article {display} is the same as the existing article {existing}. Open it from the product list, or use another article number.");
        }
    }

    /// <summary>Checks a barcode is valid and free: not used by another variant's barcode or SKU.</summary>
    public async Task<(string Value, BarcodeKind Kind)> FreeBarcodeAsync(string value, Guid? exceptVariantId, CancellationToken cancellationToken)
    {
        var kind = Barcodes.Detect(value);
        var code = Guard.Domain(() => Barcodes.Parse(value, kind));
        var upper = code.ToUpperInvariant();
        if (!_barcodes.Add(code)
            || await db.ProductBarcodes.AnyAsync(b => b.Value == code, cancellationToken)
            || await db.ProductVariants.IgnoreQueryFilters().AnyAsync(v => v.Sku == upper && v.Id != exceptVariantId, cancellationToken))
        {
            throw new AppValidationException($"The barcode {code} is already used by another item.");
        }

        return (code, kind);
    }

    /// <summary>Links the supplier's own article number to the article (one article per supplier reference).</summary>
    public async Task SetSupplierReferenceAsync(Product product, Supplier? supplier, string? reference, CancellationToken cancellationToken)
    {
        var current = await db.SupplierProductReferences.Where(r => r.ProductId == product.Id).ToListAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(reference))
        {
            db.SupplierProductReferences.RemoveRange(current);
            return;
        }

        if (supplier is null)
        {
            throw new AppValidationException("Choose the supplier for the supplier's article reference.");
        }

        var normalized = Guard.Domain(() => ArticleNumber.Parse(reference)).Normalized;
        if (current.Any(r => r.SupplierId == supplier.Id && r.NormalizedSupplierArticleNumber == normalized))
        {
            db.SupplierProductReferences.RemoveRange(current.Where(r => r.SupplierId != supplier.Id || r.NormalizedSupplierArticleNumber != normalized));
            return;
        }

        var other = await db.SupplierProductReferences.Where(r => r.SupplierId == supplier.Id && r.NormalizedSupplierArticleNumber == normalized && r.ProductId != product.Id)
            .Join(db.Products, r => r.ProductId, p => p.Id, (r, p) => p.ArticleNumber).FirstOrDefaultAsync(cancellationToken);
        if (other is not null)
        {
            throw new AppValidationException($"{supplier.Name}'s article {reference.Trim()} is already linked to article {other}.");
        }

        db.SupplierProductReferences.RemoveRange(current);
        db.SupplierProductReferences.Add(Guard.Domain(() => new SupplierProductReference(supplier.Id, product.Id, reference)));
    }

    private async Task<T?> NamedAsync<T>(DbSet<T> set, string? name, string what, Func<string, T> create, CancellationToken cancellationToken)
        where T : NamedMasterEntity
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var display = Guard.Domain(() => Check.Required(name, NamedMasterEntity.NameMaxLength, what));
        var key = $"{typeof(T).Name}:{Check.NormalizeKey(display)}";
        if (_named.TryGetValue(key, out var cached))
        {
            return (T)cached;
        }

        var normalized = Check.NormalizeKey(display);
        var entity = await set.IgnoreQueryFilters().SingleOrDefaultAsync(e => e.OrganizationId == organizationId && e.NormalizedName == normalized, cancellationToken);
        if (entity is null)
        {
            entity = Guard.Domain(() => create(display));
            set.Add(entity);
        }
        else if (entity.IsDeleted || !entity.IsActive)
        {
            throw new AppValidationException($"The {what} '{entity.Name}' is switched off. Switch it on first, or choose another {what}.");
        }

        _named[key] = entity;
        return entity;
    }
}

/// <summary>Detects a duplicate key reported by the database (SQLite or PostgreSQL) for an index or column.</summary>
internal static class UniqueViolation
{
    public static bool Involves(DbUpdateException exception, string indexOrColumn)
    {
        for (Exception? e = exception; e is not null; e = e.InnerException)
        {
            var message = e.Message;
            if ((message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) || message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase))
                && message.Contains(indexOrColumn, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

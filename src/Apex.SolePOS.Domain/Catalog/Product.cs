using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Catalog;

public enum ProductAudience
{
    Unisex = 0,
    Women = 1,
    Men = 2,
    Girls = 3,
    Boys = 4,
    Kids = 5,
}

/// <summary>How an article's stock is counted: footwear in pairs, accessories (socks, polish, bags) in pieces.</summary>
public enum StockUnit
{
    Pair = 0,
    Piece = 1,
}

/// <summary>Words for quantities in the article's unit ("1 pair", "3 pieces").</summary>
public static class StockUnits
{
    public static string Plural(StockUnit unit) => unit == StockUnit.Piece ? "pieces" : "pairs";

    public static string Format(int quantity, StockUnit unit) =>
        $"{quantity:N0} {(Math.Abs(quantity) == 1 ? (unit == StockUnit.Piece ? "piece" : "pair") : Plural(unit))}";

    public static string Describe(StockUnit unit) => unit == StockUnit.Piece ? "Pieces" : "Pairs";
}

/// <summary>
/// An article: one design identified by the shop's article number (see <see cref="ArticleNumber"/>). Each colour and
/// size of it is a <see cref="ProductVariant"/> with its own SKU, price and stock. The article number is unique within
/// the organization (on its normalized form); the database id is separate.
/// </summary>
public sealed class Product : SoftDeletableEntity
{
    public const int NameMaxLength = 150;
    public const int DescriptionMaxLength = 1000;
    public const int ArticleNumberMaxLength = Catalog.ArticleNumber.MaxLength;

    private Product()
    {
        ArticleNumber = string.Empty;
        NormalizedArticleNumber = string.Empty;
        Name = string.Empty;
    }

    public Product(Guid organizationId, string articleNumber, string name, Guid categoryId, decimal defaultSalePrice, decimal purchaseCost = 0)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        ChangeArticleNumber(articleNumber);
        Rename(name);
        CategoryId = Check.Id(categoryId, "category");
        SetPricing(purchaseCost, defaultSalePrice, null, null);
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }

    /// <summary>As entered and printed, e.g. "00125" or "B-2081" (leading zeros and formatting kept).</summary>
    public string ArticleNumber { get; private set; }

    /// <summary>Upper case, without spaces, for uniqueness and searching.</summary>
    public string NormalizedArticleNumber { get; private set; }
    public string Name { get; private set; }
    public string? Description { get; private set; }
    public Guid CategoryId { get; private set; }
    public Guid? SubCategoryId { get; private set; }
    public Guid? BrandId { get; private set; }
    public Guid? SizeGroupId { get; private set; }
    public Guid? MaterialId { get; private set; }
    public Guid? CollectionId { get; private set; }
    public Guid? SeasonId { get; private set; }
    public Guid? TaxCategoryId { get; private set; }
    public ProductAudience Audience { get; private set; }

    /// <summary>Retail price for new variants; each variant has its own selling price.</summary>
    public decimal DefaultSalePrice { get; private set; }

    /// <summary>Purchase cost per pair for new variants (confidential: shown only to people who may see costs).</summary>
    public decimal PurchaseCost { get; private set; }

    /// <summary>Price for wholesale customers (optional).</summary>
    public decimal? WholesalePrice { get; private set; }

    /// <summary>The lowest price a pair may be sold for without a price override (optional).</summary>
    public decimal? MinimumSalePrice { get; private set; }

    /// <summary>The main supplier (optional); the supplier's own article number is in <c>SupplierProductReferences</c>.</summary>
    public Guid? SupplierId { get; private set; }

    /// <summary>Pairs per size and colour at or below which stock is shown as low (a variant may set its own).</summary>
    public int? ReorderLevel { get; private set; }

    /// <summary>Pieces per size and colour above which stock is reported as overstock (optional).</summary>
    public int? MaximumStockLevel { get; private set; }

    /// <summary>Pairs for footwear (the default), pieces for accessories.</summary>
    public StockUnit Unit { get; private set; }
    public bool IsActive { get; private set; }

    public void ChangeArticleNumber(string articleNumber) =>
        (ArticleNumber, NormalizedArticleNumber) = Catalog.ArticleNumber.Parse(articleNumber);

    public void Rename(string name) => Name = Check.Required(name, NameMaxLength, "Product name");

    public void Describe(string? description) => Description = Check.Optional(description, DescriptionMaxLength, "Description");

    public void Classify(Guid categoryId, Guid? subCategoryId, Guid? brandId, Guid? sizeGroupId, Guid? materialId,
        Guid? collectionId, Guid? seasonId, Guid? taxCategoryId, ProductAudience audience)
    {
        CategoryId = Check.Id(categoryId, "category");
        SubCategoryId = Check.OptionalId(subCategoryId);
        BrandId = Check.OptionalId(brandId);
        SizeGroupId = Check.OptionalId(sizeGroupId);
        MaterialId = Check.OptionalId(materialId);
        CollectionId = Check.OptionalId(collectionId);
        SeasonId = Check.OptionalId(seasonId);
        TaxCategoryId = Check.OptionalId(taxCategoryId);
        Audience = Check.Defined(audience, "audience");
    }

    /// <summary>The article's sales-tax group (null: no group, no tax).</summary>
    public void SetTaxCategory(Guid? taxCategoryId) => TaxCategoryId = Check.OptionalId(taxCategoryId);

    public void SetDefaultSalePrice(decimal price) => SetPricing(PurchaseCost, price, WholesalePrice, MinimumSalePrice);

    /// <summary>Sets the product's prices; the minimum selling price cannot be above the retail price.</summary>
    public void SetPricing(decimal purchaseCost, decimal retailPrice, decimal? wholesalePrice, decimal? minimumSalePrice)
    {
        var cost = Check.Amount(purchaseCost, "Purchase cost");
        var retail = Check.Amount(retailPrice, "Retail price");
        var wholesale = wholesalePrice is { } w ? Check.Amount(w, "Wholesale price") : (decimal?)null;
        var minimum = minimumSalePrice is { } m ? Check.Amount(m, "Minimum selling price") : (decimal?)null;
        if (minimum > retail)
        {
            throw new DomainException("The minimum selling price cannot be higher than the retail price.");
        }

        (PurchaseCost, DefaultSalePrice, WholesalePrice, MinimumSalePrice) = (cost, retail, wholesale, minimum);
    }

    public void SetSupplier(Guid? supplierId) => SupplierId = Check.OptionalId(supplierId);

    public void SetReorderLevel(int? level) =>
        ReorderLevel = level is < 0 ? throw new DomainException("The re-order level cannot be negative.") : level;

    /// <summary>Sets the maximum stock per size and colour (null for none); it cannot be below the re-order level.</summary>
    public void SetMaximumStockLevel(int? level)
    {
        if (level is < 1)
        {
            throw new DomainException("The maximum stock must be at least 1.");
        }

        if (level is { } max && ReorderLevel is { } reorder && max <= reorder)
        {
            throw new DomainException("The maximum stock must be higher than the re-order level.");
        }

        MaximumStockLevel = level;
    }

    public void SetUnit(StockUnit unit) => Unit = Check.Defined(unit, "unit");

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>
/// One sellable item: an article in one colour and one size. The combination is unique per product
/// (<see cref="VariantKey"/>); the SKU is generated by <see cref="Sku"/> and unique in the database. Barcodes are
/// optional (<see cref="ProductBarcode"/>).
/// </summary>
public sealed class ProductVariant : SoftDeletableEntity
{
    public const int VariantKeyMaxLength = 80;
    public const int WidthMaxLength = 10;

    private ProductVariant()
    {
        VariantKey = string.Empty;
        Sku = string.Empty;
    }

    public ProductVariant(Guid productId, Guid? colourId, Guid? sizeId, string sku, decimal salePrice, decimal costPrice = 0, string? width = null)
        : this()
    {
        ProductId = Check.Id(productId, "product");
        ColourId = Check.OptionalId(colourId);
        SizeId = Check.OptionalId(sizeId);
        Width = NormalizeWidth(width);
        VariantKey = KeyFor(ColourId, SizeId, Width);
        SetSku(sku);
        SalePrice = Check.Amount(salePrice, "Sale price");
        CostPrice = Check.Amount(costPrice, "Purchase cost");
        IsActive = true;
    }

    public Guid ProductId { get; private set; }
    public Guid? ColourId { get; private set; }
    public Guid? SizeId { get; private set; }

    /// <summary>Optional fitting width ("W", "EE", "Wide"), upper case. Part of the variant's identity.</summary>
    public string? Width { get; private set; }

    /// <summary>Purchase cost per pair (confidential). The stock value uses the ledger's average cost.</summary>
    public decimal CostPrice { get; private set; }

    /// <summary>
    /// "colourId|sizeId" (a dash for none), followed by "|WIDTH" when the variant has a width. Unique with the product, so the same colour and size cannot be added twice,
    /// also when an article has no colour or no size (a NULL would not be caught by a unique index).
    /// </summary>
    public string VariantKey { get; private set; }
    public string Sku { get; private set; }
    public decimal SalePrice { get; private set; }

    /// <summary>Stock level at which the item is reported for re-ordering (optional).</summary>
    public int? ReorderLevel { get; private set; }
    public bool IsActive { get; private set; }

    public static string KeyFor(Guid? colourId, Guid? sizeId, string? width = null)
    {
        var key = $"{colourId?.ToString("N") ?? "-"}|{sizeId?.ToString("N") ?? "-"}";
        return NormalizeWidth(width) is { } w ? $"{key}|{w}" : key;
    }

    /// <summary>Upper case, single spaced; null for none. Letters, digits, spaces and "-" only.</summary>
    public static string? NormalizeWidth(string? width)
    {
        var value = Check.Optional(width, WidthMaxLength, "Width");
        if (value is null)
        {
            return null;
        }

        value = Check.NormalizeKey(value);
        return value.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-')
            ? value
            : throw new DomainException("A width may contain only letters, digits, spaces and '-'.");
    }

    public void SetSku(string sku)
    {
        var value = Check.Required(sku, Catalog.Sku.MaxLength, "SKU").ToUpperInvariant();
        Sku = value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? value : throw new DomainException("A SKU may contain only letters, digits and '-'.");
    }

    /// <summary>Changes the selling price; the caller records the change in <see cref="PriceHistory"/>.</summary>
    public decimal ChangeSalePrice(decimal price)
    {
        var old = SalePrice;
        SalePrice = Check.Amount(price, "Sale price");
        return old;
    }

    /// <summary>Changes the purchase cost; the caller records the change in <see cref="PriceHistory"/>.</summary>
    public decimal ChangeCostPrice(decimal cost)
    {
        var old = CostPrice;
        CostPrice = Check.Amount(cost, "Purchase cost");
        return old;
    }

    public void SetReorderLevel(int? level) =>
        ReorderLevel = level is < 0 ? throw new DomainException("The re-order level cannot be negative.") : level;

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>A barcode printed on or attached to a variant. Optional; each value is unique in the database.</summary>
public sealed class ProductBarcode : AuditableEntity
{
    private ProductBarcode()
    {
        Value = string.Empty;
    }

    public ProductBarcode(Guid productVariantId, string value, BarcodeKind kind, bool isPrimary)
        : this()
    {
        ProductVariantId = Check.Id(productVariantId, "product variant");
        Kind = Check.Defined(kind, "barcode type");
        Value = Barcodes.Parse(value, kind);
        IsPrimary = isPrimary;
    }

    public Guid ProductVariantId { get; private set; }
    public string Value { get; private set; }
    public BarcodeKind Kind { get; private set; }

    /// <summary>The barcode printed on new labels (at most one per variant).</summary>
    public bool IsPrimary { get; private set; }

    public void SetPrimary(bool isPrimary) => IsPrimary = isPrimary;
}

/// <summary>A product photo (optionally for one colour), stored in the database so backups include it.</summary>
public sealed class ProductImage : AuditableEntity
{
    public const int MaxBytes = 1024 * 1024;
    public const int ThumbnailMaxBytes = 64 * 1024;
    public const int MaxPerProduct = 8;

    private ProductImage()
    {
        ContentType = Settings.BusinessLogo.Jpeg;
        Data = [];
    }

    public ProductImage(Guid productId, Guid? colourId, byte[] data, int sortOrder, byte[]? thumbnail = null)
        : this()
    {
        ArgumentNullException.ThrowIfNull(data);
        ProductId = Check.Id(productId, "product");
        ColourId = Check.OptionalId(colourId);
        ContentType = Settings.BusinessLogo.DetectContentType(data) ?? throw new DomainException("A product photo must be a PNG or JPEG image.");
        Data = data.Length is > 0 and <= MaxBytes ? data.ToArray() : throw new DomainException("A product photo must be at most 1 MB.");
        if (thumbnail is not null)
        {
            ThumbnailData = thumbnail.Length is > 0 and <= ThumbnailMaxBytes && Settings.BusinessLogo.DetectContentType(thumbnail) is not null
                ? thumbnail.ToArray()
                : throw new DomainException("A photo preview must be a PNG or JPEG image of at most 64 KB.");
        }

        SortOrder = sortOrder;
    }

    public Guid ProductId { get; private set; }
    public Guid? ColourId { get; private set; }
    public string ContentType { get; private set; }
    public byte[] Data { get; private set; }

    /// <summary>A small copy for lists (so a list never loads full photos).</summary>
    public byte[]? ThumbnailData { get; private set; }

    /// <summary>0 is the main photo.</summary>
    public int SortOrder { get; private set; }

    public void SetSortOrder(int sortOrder) => SortOrder = sortOrder;
}

public enum PriceType
{
    SalePrice = 0,
    CostPrice = 1,
}

/// <summary>A change of a variant's selling or cost price (append-only), for price audits and reports.</summary>
public sealed class PriceHistory : Entity, IAppendOnly
{
    public const int ReasonMaxLength = 200;

    private PriceHistory()
    {
    }

    public PriceHistory(Guid productVariantId, PriceType priceType, decimal? oldPrice, decimal newPrice, DateTime changedAtUtc, Guid? changedByUserId, string? reason)
    {
        ProductVariantId = Check.Id(productVariantId, "product variant");
        PriceType = Check.Defined(priceType, "price type");
        OldPrice = oldPrice is { } old ? Check.UnitCost(old, "Old price") : null;
        NewPrice = Check.UnitCost(newPrice, "New price");
        ChangedAtUtc = changedAtUtc;
        ChangedByUserId = changedByUserId;
        Reason = Check.Optional(reason, ReasonMaxLength, "Reason");
    }

    public Guid ProductVariantId { get; private set; }
    public PriceType PriceType { get; private set; }
    public decimal? OldPrice { get; private set; }
    public decimal NewPrice { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }
    public Guid? ChangedByUserId { get; private set; }
    public string? Reason { get; private set; }
}

using Apex.SolePOS.Domain.Catalog;

namespace Apex.SolePOS.Application.Catalog;

public enum ProductStatusFilter
{
    Active = 0,
    Inactive = 1,
    All = 2,
}

/// <summary>A page of the product list. <see cref="Search"/> matches article numbers first (see <see cref="ProductService"/>).</summary>
public sealed record ProductQuery(string? Search = null, Guid? CategoryId = null, ProductStatusFilter Status = ProductStatusFilter.Active, int Page = 1,
    int PageSize = ProductQuery.DefaultPageSize)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
}

public sealed record ProductListItem(
    Guid Id,
    string ArticleNumber,
    string Name,
    string Category,
    string? Brand,
    string Sizes,
    string Colours,
    int TotalStock,
    decimal RetailPrice,
    decimal? HighestRetailPrice,
    decimal? PurchaseCost,
    bool IsActive,
    byte[]? Thumbnail,
    bool IsExactArticleMatch);

public sealed record ProductPage(IReadOnlyList<ProductListItem> Items, int TotalCount, int Page, int PageSize, bool CanSeeCost)
{
    public int PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);
}

/// <summary>What a person types in the product form. Names that do not exist yet (brand, supplier…) are created.</summary>
public sealed record ProductInput(
    string ArticleNumber,
    string Name,
    Guid CategoryId,
    decimal? PurchaseCost,
    decimal RetailPrice,
    string? Brand = null,
    string? Supplier = null,
    string? SupplierArticleReference = null,
    string? Material = null,
    ProductAudience Gender = ProductAudience.Unisex,
    string? Season = null,
    string? Collection = null,
    decimal? WholesalePrice = null,
    decimal? MinimumSalePrice = null,
    int? ReorderLevel = null,
    string? Notes = null,
    int? MaximumStockLevel = null,
    StockUnit Unit = StockUnit.Pair)
{
    /// <summary>True when the form sets the tax group (<see cref="TaxCategoryId"/>; null: no group, no tax). Imports leave it as it is.</summary>
    public bool ChangesTaxCategory { get; init; }

    public Guid? TaxCategoryId { get; init; }
}

/// <summary>
/// Sizes, colours and widths to create as variants: every combination of them. Empty lists mean "none" (an article
/// with no colours gets one variant per size, an article with neither gets a single variant).
/// </summary>
public sealed record VariantPlan(SizeSystem SizeSystem, IReadOnlyList<string> Colours, IReadOnlyList<string> Sizes, IReadOnlyList<string>? Widths = null)
{
    public const int MaxVariants = 500;

    public static VariantPlan None { get; } = new(SizeSystem.EU, [], []);

    public int Count => Math.Max(1, Colours.Count) * Math.Max(1, Sizes.Count) * Math.Max(1, Widths?.Count ?? 0);
}

/// <summary>A product photo prepared by the client: the photo (≤ 1 MB) and a small preview (≤ 64 KB).</summary>
public sealed record PhotoInput(byte[] Photo, byte[] Thumbnail);

public sealed record BarcodeItem(Guid Id, string Value, BarcodeKind Kind, bool IsPrimary);

public sealed record VariantDetails(
    Guid Id,
    Guid? ColourId,
    string? Colour,
    Guid? SizeId,
    string? Size,
    int SizeOrder,
    string? Width,
    string Sku,
    decimal RetailPrice,
    decimal? PurchaseCost,
    int? ReorderLevel,
    bool IsActive,
    int Available,
    IReadOnlyList<BarcodeItem> Barcodes)
{
    public string Label => string.Join(" / ", new[] { Colour, Size, Width }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : "Standard";
}

public sealed record PhotoSummary(Guid Id, byte[]? Thumbnail, int SortOrder);

public sealed record ProductDetails(
    Guid Id,
    string ArticleNumber,
    string Name,
    Guid CategoryId,
    string Category,
    string? Brand,
    string? Supplier,
    string? SupplierArticleReference,
    string? Material,
    ProductAudience Gender,
    string? Season,
    string? Collection,
    decimal RetailPrice,
    decimal? PurchaseCost,
    decimal? WholesalePrice,
    decimal? MinimumSalePrice,
    int? ReorderLevel,
    string? Notes,
    bool IsActive,
    SizeSystem SizeSystem,
    DateTime CreatedAtUtc,
    IReadOnlyList<VariantDetails> Variants,
    IReadOnlyList<PhotoSummary> Photos,
    bool CanSeeCost)
{
    public int? MaximumStockLevel { get; init; }
    public StockUnit Unit { get; init; }

    /// <summary>The article's tax group (null: none, no tax).</summary>
    public Guid? TaxCategoryId { get; init; }
    public int TotalStock => Variants.Sum(v => v.Available);
}

public sealed record VariantUpdate(decimal RetailPrice, decimal? PurchaseCost, int? ReorderLevel, bool IsActive);

public sealed record VariantsAdded(int Created, int AlreadyExisted, IReadOnlyList<string> Skus);

public enum PriceChangeMode
{
    /// <summary>Every selected item gets this price.</summary>
    SetTo = 0,

    /// <summary>Adds the amount (negative to lower).</summary>
    ChangeByAmount = 1,

    /// <summary>Adds the percentage (negative to lower); rounded to paisa.</summary>
    ChangeByPercent = 2,
}

public sealed record PriceChange(PriceChangeMode Mode, decimal Value)
{
    public decimal Apply(decimal current) => Mode switch
    {
        PriceChangeMode.SetTo => Value,
        PriceChangeMode.ChangeByAmount => current + Value,
        PriceChangeMode.ChangeByPercent => Domain.Common.Money.Round(current * (1 + (Value / 100m))),
        _ => current,
    };
}

public sealed record BulkPriceResult(int Products, int VariantsChanged);

public sealed record PriceHistoryItem(DateTime ChangedAtUtc, string Variant, PriceType PriceType, decimal? OldPrice, decimal NewPrice, string? ChangedBy, string? Reason);

/// <summary>One row of a product spreadsheet (one size and colour of an article).</summary>
public sealed record ProductExportRow(
    string ArticleNumber,
    string Name,
    string Category,
    decimal? PurchaseCost,
    decimal RetailPrice,
    string? Colour,
    string? Size,
    string SizeSystem,
    string? Width,
    string? Brand,
    string? Supplier,
    string? SupplierArticleReference,
    string? Material,
    string Gender,
    string? Season,
    string? Collection,
    decimal? WholesalePrice,
    decimal? MinimumSalePrice,
    int? ReorderLevel,
    string? Barcode,
    string? Notes,
    string Sku,
    int Stock,
    bool IsActive)
{
    public int? MaximumStock { get; init; }
    public StockUnit Unit { get; init; }
}

/// <summary>Display names of the product enums, shared by screens and spreadsheets.</summary>
public static class CatalogText
{
    public static string Gender(ProductAudience audience) => audience switch
    {
        ProductAudience.Women => "Ladies",
        ProductAudience.Men => "Men",
        ProductAudience.Girls => "Girls",
        ProductAudience.Boys => "Boys",
        ProductAudience.Kids => "Kids",
        _ => "Unisex",
    };

    public static ProductAudience? ParseGender(string? text) => (text ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "" or "UNISEX" or "ALL" => ProductAudience.Unisex,
        "WOMEN" or "WOMAN" or "LADIES" or "LADY" or "FEMALE" or "F" or "W" => ProductAudience.Women,
        "MEN" or "MAN" or "GENTS" or "GENT" or "MALE" or "M" => ProductAudience.Men,
        "GIRLS" or "GIRL" => ProductAudience.Girls,
        "BOYS" or "BOY" => ProductAudience.Boys,
        "KIDS" or "KID" or "CHILDREN" or "CHILD" => ProductAudience.Kids,
        _ => null,
    };

    public static SizeSystem? ParseSizeSystem(string? text) => (text ?? string.Empty).Trim().ToUpperInvariant().Replace(" ", string.Empty, StringComparison.Ordinal) switch
    {
        "" or "EU" or "EURO" or "EUROPEAN" => SizeSystem.EU,
        "UK" => SizeSystem.UK,
        "US" or "USA" => SizeSystem.US,
        "KIDS" or "KID" or "CHILDREN" => SizeSystem.Kids,
        "CUSTOM" or "OTHER" => SizeSystem.Custom,
        "FREESIZE" or "FREE" or "FS" => SizeSystem.FreeSize,
        _ => null,
    };
}

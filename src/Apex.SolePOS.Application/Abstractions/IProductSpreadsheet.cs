using Apex.SolePOS.Application.Catalog;

namespace Apex.SolePOS.Application.Abstractions;

/// <summary>One data row of a product spreadsheet, as text (row number as shown in Excel).</summary>
public sealed record ProductSheetRow(int RowNumber, IReadOnlyDictionary<string, string?> Cells)
{
    public string? this[string column] => Cells.TryGetValue(column, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}

/// <summary>Reads and writes product spreadsheets (Excel .xlsx); see <see cref="ProductSheetColumns"/> for the layout.</summary>
public interface IProductSpreadsheet
{
    /// <summary>Reads the rows of the first sheet whose header row has the article number column. Throws <see cref="Common.AppValidationException"/> for an unreadable file.</summary>
    IReadOnlyList<ProductSheetRow> Read(Stream stream);

    /// <summary>An empty import sheet with the columns, notes on each column and the shop's categories.</summary>
    void WriteTemplate(Stream stream, IReadOnlyList<string> categories);

    /// <summary>Articles in the import layout plus SKU, stock and status (cost columns only when <paramref name="includeCosts"/>).</summary>
    void WriteProducts(Stream stream, IReadOnlyList<ProductExportRow> rows, bool includeCosts);
}

/// <summary>The columns of product spreadsheets, in order. Starred columns are required for an import.</summary>
public static class ProductSheetColumns
{
    public const string ArticleNumber = "Article number*";
    public const string Name = "Product name*";
    public const string Category = "Category*";
    public const string PurchaseCost = "Purchase cost*";
    public const string RetailPrice = "Retail price*";
    public const string Colour = "Colour";
    public const string Size = "Size";
    public const string SizeSystem = "Size system";
    public const string Width = "Width";
    public const string Brand = "Brand";
    public const string Supplier = "Supplier";
    public const string SupplierArticleReference = "Supplier article reference";
    public const string Material = "Material";
    public const string Gender = "Gender";
    public const string Season = "Season";
    public const string Collection = "Collection";
    public const string WholesalePrice = "Wholesale price";
    public const string MinimumSalePrice = "Minimum selling price";
    public const string ReorderLevel = "Reorder level";
    public const string MaximumStock = "Maximum stock";
    public const string Unit = "Unit";
    public const string Barcode = "Barcode";
    public const string Notes = "Notes";

    // Export only (ignored by the import).
    public const string Sku = "SKU";
    public const string Stock = "Stock";
    public const string Status = "Status";

    public static IReadOnlyList<string> Import { get; } =
    [
        ArticleNumber, Name, Category, PurchaseCost, RetailPrice, Colour, Size, SizeSystem, Width, Brand, Supplier, SupplierArticleReference, Material,
        Gender, Season, Collection, WholesalePrice, MinimumSalePrice, ReorderLevel, Barcode, Notes, MaximumStock, Unit,
    ];

    /// <summary>Columns kept as text in Excel so leading zeros and long numbers survive.</summary>
    public static IReadOnlyList<string> Text { get; } = [ArticleNumber, Size, Barcode, SupplierArticleReference, Sku];

    public static IReadOnlyDictionary<string, string> Help { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ArticleNumber] = "Required. As printed on the box, e.g. 1056 or 00125 (leading zeros are kept). One row per size and colour: repeat the article number.",
        [Name] = "Required. Short description, e.g. Ladies Formal Heel. The same on every row of the article.",
        [Category] = "Required. One of the shop's categories (see the Categories sheet).",
        [PurchaseCost] = "Required. Cost of one pair in rupees.",
        [RetailPrice] = "Required. Selling price of one pair in rupees.",
        [Colour] = "Optional. e.g. Black. New colours are added.",
        [Size] = "Optional. e.g. 37 or 37.5 or 10K. Leave empty for accessories.",
        [SizeSystem] = "Optional. EU (default), UK, US, Kids, Custom or Free Size.",
        [Width] = "Optional. Fitting width, e.g. W or EE.",
        [Brand] = "Optional. New brands are added.",
        [Supplier] = "Optional. New suppliers are added.",
        [SupplierArticleReference] = "Optional. The supplier's own article number (needs the Supplier).",
        [Material] = "Optional. e.g. Leather.",
        [Gender] = "Optional. Ladies, Men, Unisex, Girls, Boys or Kids.",
        [Season] = "Optional. e.g. Summer 2026.",
        [Collection] = "Optional. e.g. Bridal.",
        [WholesalePrice] = "Optional. Price for wholesale customers.",
        [MinimumSalePrice] = "Optional. Lowest selling price; not above the retail price.",
        [ReorderLevel] = "Optional. Pairs at or below which stock shows as low.",
        [MaximumStock] = "Optional. Most pairs to hold of each size and colour (above the reorder level); more shows as overstock.",
        [Unit] = "Optional. Pair (default, for footwear) or Piece (for accessories such as bags, socks and polish).",
        [Barcode] = "Optional. Manufacturer barcode (EAN-13, UPC-A, EAN-8 are checked).",
        [Notes] = "Optional.",
    };
}

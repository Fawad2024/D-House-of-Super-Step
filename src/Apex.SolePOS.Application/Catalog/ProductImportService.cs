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
using Columns = Apex.SolePOS.Application.Abstractions.ProductSheetColumns;

namespace Apex.SolePOS.Application.Catalog;

public enum ImportRowStatus
{
    Ready = 0,

    /// <summary>The article number is already in the shop: the row is skipped (duplicate).</summary>
    AlreadyExists = 1,
    Error = 2,
}

public sealed record ImportRowResult(int RowNumber, string ArticleNumber, string Name, string Item, ImportRowStatus Status, string Message);

public sealed record ImportPreview(IReadOnlyList<ImportRowResult> Rows)
{
    public int ArticlesReady => Rows.Where(r => r.Status == ImportRowStatus.Ready).Select(r => ArticleNumber.Normalize(r.ArticleNumber)).Distinct().Count();

    public int ItemsReady => Rows.Count(r => r.Status == ImportRowStatus.Ready);

    public int ArticlesExisting => Rows.Where(r => r.Status == ImportRowStatus.AlreadyExists).Select(r => ArticleNumber.Normalize(r.ArticleNumber)).Distinct().Count();

    public int RowsWithErrors => Rows.Count(r => r.Status == ImportRowStatus.Error);
}

public sealed record ImportResult(int ArticlesCreated, int ItemsCreated, int ArticlesSkipped, int RowsWithErrors);

/// <summary>The operations of <see cref="ProductImportService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IProductImportService
{
    IReadOnlyList<ProductSheetRow> ReadFile(Stream stream);
    Task WriteTemplateAsync(Stream stream, CancellationToken cancellationToken = default);
    Task<int> ExportAsync(Stream stream, ProductQuery filter, CancellationToken cancellationToken = default);
    Task<ImportPreview> PreviewAsync(IReadOnlyList<ProductSheetRow> rows, CancellationToken cancellationToken = default);
    Task<ImportResult> ImportAsync(IReadOnlyList<ProductSheetRow> rows, CancellationToken cancellationToken = default);
}

/// <summary>
/// Excel import and export of articles. An import is always previewed first: every row is checked (required
/// fields, prices, sizes, barcodes, categories) and duplicates are found, both inside the file and against the shop's
/// articles. Only complete articles without errors are imported, all in one transaction; existing articles are skipped.
/// </summary>
public sealed class ProductImportService(
    IAppDbContextFactory dbFactory,
    IProductSpreadsheet spreadsheet,
    ProductService productService,
    TimeProvider timeProvider,
    IUserContext userContext,
    ILogger<ProductImportService> logger) : IProductImportService
{
    public const int MaxRows = 5000;

    public IReadOnlyList<ProductSheetRow> ReadFile(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        userContext.Demand(Permissions.InventoryAddProduct);
        var rows = spreadsheet.Read(stream);
        return rows.Count > MaxRows ? throw new AppValidationException($"The file has {rows.Count:N0} rows. Import at most {MaxRows:N0} rows at a time.") : rows;
    }

    public async Task WriteTemplateAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        userContext.Demand(Permissions.InventoryAddProduct);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var categories = await db.Categories.AsNoTracking().Where(c => c.OrganizationId == organizationId && c.IsActive).OrderBy(c => c.SortOrder)
            .Select(c => c.Name).ToListAsync(cancellationToken);
        spreadsheet.WriteTemplate(stream, categories);
    }

    /// <summary>Writes the articles matching the filter (needs "Export business data"; costs only with "View purchase costs").</summary>
    public async Task<int> ExportAsync(Stream stream, ProductQuery filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var rows = await productService.GetExportRowsAsync(filter, cancellationToken);
        spreadsheet.WriteProducts(stream, rows, userContext.HasPermission(Permissions.DashboardPurchaseCosts));
        return rows.Count;
    }

    public async Task<ImportPreview> PreviewAsync(IReadOnlyList<ProductSheetRow> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        userContext.Demand(Permissions.InventoryAddProduct);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var (results, _) = await ValidateAsync(db, organizationId, rows, cancellationToken);
        return new ImportPreview(results);
    }

    /// <summary>Checks the rows again and imports every complete article without errors, in one transaction.</summary>
    public async Task<ImportResult> ImportAsync(IReadOnlyList<ProductSheetRow> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAddProduct, cancellationToken);
        var writer = await ProductService.WriterAsync(db, actor, now, cancellationToken);
        var (results, articles) = await ValidateAsync(db, writer.OrganizationId, rows, cancellationToken);
        if (articles.Count == 0)
        {
            throw new AppValidationException("There is nothing to import: every row has an error or the articles already exist.");
        }

        var items = 0;
        foreach (var article in articles)
        {
            var first = article.Rows[0];
            var product = await ProductService.NewProductAsync(db, writer, first.Input, cancellationToken);
            var variants = new List<ProductVariant>();
            var group = article.Rows.Any(r => r.Size is not null) ? await writer.SizeGroupAsync(first.SizeSystem, cancellationToken) : null;
            if (group is not null)
            {
                Guard.Domain(() => product.Classify(product.CategoryId, product.SubCategoryId, product.BrandId, group.Id, product.MaterialId, product.CollectionId,
                    product.SeasonId, product.TaxCategoryId, product.Audience));
            }

            foreach (var row in article.Rows)
            {
                var colour = await writer.ColourAsync(row.Colour, cancellationToken);
                var size = row.Size is null ? null : await writer.SizeAsync(group!, row.Size, cancellationToken);
                var variant = await writer.AddVariantAsync(product, variants, colour, size, row.Width, row.Input.RetailPrice, row.Input.PurchaseCost ?? 0, cancellationToken)
                    ?? throw new AppValidationException($"Row {row.RowNumber}: this size and colour is already in the file.");
                if (row.ReorderLevel is { } level && level != first.Input.ReorderLevel)
                {
                    Guard.Domain(() => variant.SetReorderLevel(level));
                }

                if (row.Barcode is not null)
                {
                    var (value, kind) = await writer.FreeBarcodeAsync(row.Barcode, variant.Id, cancellationToken);
                    db.ProductBarcodes.Add(new ProductBarcode(variant.Id, value, kind, isPrimary: true));
                }

                variants.Add(variant);
            }

            items += variants.Count;
        }

        var skipped = results.Where(r => r.Status == ImportRowStatus.AlreadyExists).Select(r => ArticleNumber.Normalize(r.ArticleNumber)).Distinct().Count();
        var errors = results.Count(r => r.Status == ImportRowStatus.Error);
        AuditTrail.Record(db, now, actor.Session, AuditActions.ProductsImported, nameof(Product), null,
            $"Imported {articles.Count} article(s) with {items} size/colour item(s) from a spreadsheet; {skipped} existing article(s) skipped, {errors} row(s) with errors not imported.");
        try
        {
            await ProductService.SaveAsync(db, cancellationToken);
        }
        catch (DbUpdateException ex) when (UniqueViolation.Involves(ex, "Sku"))
        {
            throw new AppValidationException("Someone added articles at the same time. Preview the file again and import it.", ex);
        }

        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} imported {Articles} articles ({Items} items)", actor.Session.Username, articles.Count, items);
        return new ImportResult(articles.Count, items, skipped, errors);
    }

    private sealed record ParsedRow(int RowNumber, string Normalized, ProductInput Input, string? CategoryName, string? Colour, string? Size, SizeSystem SizeSystem,
        string? Width, int? ReorderLevel, string? Barcode)
    {
        public string Item => string.Join(" / ", new[] { Colour, Size, Width }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : "Standard";

        public string VariantKey => $"{Check.NormalizeKey(Colour ?? "-")}|{Check.NormalizeKey(Size ?? "-")}|{Width ?? "-"}";
    }

    private sealed record ArticlePlan(List<ParsedRow> Rows);

    private static async Task<(List<ImportRowResult> Results, List<ArticlePlan> Ready)> ValidateAsync(IAppDbContext db, Guid organizationId,
        IReadOnlyList<ProductSheetRow> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            throw new AppValidationException("The file has no product rows. Fill in the template from row 2 onwards.");
        }

        if (rows.Count > MaxRows)
        {
            throw new AppValidationException($"Import at most {MaxRows:N0} rows at a time.");
        }

        var categories = (await db.Categories.AsNoTracking().Where(c => c.OrganizationId == organizationId).ToListAsync(cancellationToken))
            .ToDictionary(c => c.NormalizedName, StringComparer.Ordinal);
        var parsed = new List<(ProductSheetRow Row, ParsedRow? Parsed, List<string> Errors)>();
        foreach (var row in rows)
        {
            var errors = new List<string>();
            var parsedRow = Parse(row, categories, errors);
            parsed.Add((row, errors.Count == 0 ? parsedRow : null, errors));
        }

        var normalizedArticles = parsed.Select(p => ArticleNumber.Normalize(p.Row[Columns.ArticleNumber])).Where(a => a.Length > 0).Distinct().ToList();
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in normalizedArticles.Chunk(500))
        {
            existing.UnionWith(await db.Products.IgnoreQueryFilters().Where(p => p.OrganizationId == organizationId && chunk.Contains(p.NormalizedArticleNumber))
                .Select(p => p.NormalizedArticleNumber).ToListAsync(cancellationToken));
        }

        var barcodes = parsed.Where(p => p.Parsed?.Barcode is not null).Select(p => p.Parsed!.Barcode!).ToList();
        var takenBarcodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in barcodes.Distinct().Chunk(500))
        {
            takenBarcodes.UnionWith(await db.ProductBarcodes.Where(b => chunk.Contains(b.Value)).Select(b => b.Value).ToListAsync(cancellationToken));
            var upper = chunk.Select(c => c.ToUpperInvariant()).ToList();
            takenBarcodes.UnionWith((await db.ProductVariants.IgnoreQueryFilters().Where(v => upper.Contains(v.Sku)).Select(v => v.Sku).ToListAsync(cancellationToken))
                .SelectMany(s => chunk.Where(c => string.Equals(c, s, StringComparison.OrdinalIgnoreCase))));
        }

        var barcodeRows = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (_, row, errors) in parsed)
        {
            if (row?.Barcode is not { } code)
            {
                continue;
            }

            if (takenBarcodes.Contains(code))
            {
                errors.Add($"The barcode {code} is already used by an item in the shop.");
            }
            else if (barcodeRows.TryGetValue(code, out var other))
            {
                errors.Add($"The barcode {code} is also on row {other}.");
            }
            else
            {
                barcodeRows[code] = row.RowNumber;
            }
        }

        var results = new List<ImportRowResult>();
        var ready = new List<ArticlePlan>();
        foreach (var group in parsed.GroupBy(p => ArticleNumber.Normalize(p.Row[Columns.ArticleNumber])))
        {
            var items = group.ToList();
            if (group.Key.Length > 0 && existing.Contains(group.Key))
            {
                results.AddRange(items.Select(i => Result(i.Row, i.Parsed, ImportRowStatus.AlreadyExists, $"Article {i.Row[Columns.ArticleNumber]} already exists in the shop: skipped.")));
                continue;
            }

            var first = items.FirstOrDefault(i => i.Parsed is not null).Parsed;
            var keys = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (_, row, errors) in items)
            {
                if (row is null || first is null)
                {
                    continue;
                }

                if (!string.Equals(Check.NormalizeKey(row.Input.Name), Check.NormalizeKey(first.Input.Name), StringComparison.Ordinal))
                {
                    errors.Add($"The product name differs from row {first.RowNumber} of the same article.");
                }

                if (row.Input.CategoryId != first.Input.CategoryId)
                {
                    errors.Add($"The category differs from row {first.RowNumber} of the same article.");
                }

                if (row.SizeSystem != first.SizeSystem && row.Size is not null && first.Size is not null)
                {
                    errors.Add($"Use one size system per article (row {first.RowNumber} uses {SizeLabels.SystemName(first.SizeSystem)}).");
                }

                if (keys.TryGetValue(row.VariantKey, out var other))
                {
                    errors.Add($"The same size and colour is also on row {other}.");
                }
                else
                {
                    keys[row.VariantKey] = row.RowNumber;
                }
            }

            if (items.Count > VariantPlan.MaxVariants)
            {
                items[0].Errors.Add($"An article can have at most {VariantPlan.MaxVariants} sizes and colours in one import.");
            }

            var bad = items.Where(i => i.Errors.Count > 0).Select(i => i.Row.RowNumber).ToList();
            if (bad.Count > 0)
            {
                results.AddRange(items.Select(i => i.Errors.Count > 0
                    ? Result(i.Row, i.Parsed, ImportRowStatus.Error, string.Join(" ", i.Errors))
                    : Result(i.Row, i.Parsed, ImportRowStatus.Error, $"Not imported: fix row {string.Join(", ", bad.Take(5))} of this article first.")));
                continue;
            }

            results.AddRange(items.Select(i => Result(i.Row, i.Parsed, ImportRowStatus.Ready, "Ready")));
            ready.Add(new ArticlePlan([.. items.Select(i => i.Parsed!)]));
        }

        return ([.. results.OrderBy(r => r.RowNumber)], ready);
    }

    private static ImportRowResult Result(ProductSheetRow row, ParsedRow? parsed, ImportRowStatus status, string message) =>
        new(row.RowNumber, row[Columns.ArticleNumber] ?? string.Empty, row[Columns.Name] ?? string.Empty, parsed?.Item ?? Describe(row), status, message);

    private static string Describe(ProductSheetRow row) =>
        string.Join(" / ", new[] { row[Columns.Colour], row[Columns.Size], row[Columns.Width] }.Where(p => p is not null)) is { Length: > 0 } text ? text : "Standard";

    private static ParsedRow? Parse(ProductSheetRow row, IReadOnlyDictionary<string, Category> categories, List<string> errors)
    {
        var article = row[Columns.ArticleNumber];
        if (ArticleNumber.Check(article) is { } articleError)
        {
            errors.Add(articleError);
        }

        var name = row[Columns.Name];
        if (name is null)
        {
            errors.Add("Enter the product name.");
        }
        else if (name.Length > Product.NameMaxLength)
        {
            errors.Add($"The product name must be at most {Product.NameMaxLength} characters.");
        }

        var categoryName = row[Columns.Category];
        Category? category = null;
        if (categoryName is null)
        {
            errors.Add("Enter the category.");
        }
        else if (!categories.TryGetValue(Check.NormalizeKey(categoryName), out category))
        {
            errors.Add($"There is no category '{categoryName}'. Use one of the shop's categories or add it first.");
        }
        else if (!category.IsActive)
        {
            errors.Add($"The category '{category.Name}' is switched off.");
        }

        var cost = Money(row, Columns.PurchaseCost, required: true, errors);
        var retail = Money(row, Columns.RetailPrice, required: true, errors);
        var wholesale = Money(row, Columns.WholesalePrice, required: false, errors);
        var minimum = Money(row, Columns.MinimumSalePrice, required: false, errors);
        if (minimum > retail)
        {
            errors.Add("The minimum selling price is higher than the retail price.");
        }

        int? reorder = null;
        if (row[Columns.ReorderLevel] is { } reorderText)
        {
            if (int.TryParse(reorderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level) && level >= 0)
            {
                reorder = level;
            }
            else if (decimal.TryParse(reorderText, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 && d == decimal.Truncate(d) && d <= int.MaxValue)
            {
                reorder = (int)d;
            }
            else
            {
                errors.Add("The reorder level must be a whole number of pairs.");
            }
        }

        int? maximum = null;
        if (row[Columns.MaximumStock] is { } maximumText)
        {
            if (decimal.TryParse(maximumText, NumberStyles.Number, CultureInfo.InvariantCulture, out var m) && m >= 1 && m == decimal.Truncate(m) && m <= int.MaxValue)
            {
                maximum = (int)m;
                if (reorder is { } low && maximum <= low)
                {
                    errors.Add("The maximum stock must be higher than the reorder level.");
                }
            }
            else
            {
                errors.Add("The maximum stock must be a whole number of at least 1.");
            }
        }

        var unit = StockUnit.Pair;
        if (row[Columns.Unit] is { } unitText)
        {
            switch (unitText.Trim().ToUpperInvariant())
            {
                case "PAIR" or "PAIRS" or "PR":
                    break;
                case "PIECE" or "PIECES" or "PC" or "PCS" or "UNIT" or "UNITS":
                    unit = StockUnit.Piece;
                    break;
                default:
                    errors.Add($"Unit '{unitText}' is not Pair or Piece.");
                    break;
            }
        }

        var gender = CatalogText.ParseGender(row[Columns.Gender]);
        if (gender is null)
        {
            errors.Add($"Gender '{row[Columns.Gender]}' is not one of Ladies, Men, Unisex, Girls, Boys or Kids.");
        }

        var system = CatalogText.ParseSizeSystem(row[Columns.SizeSystem]);
        if (system is null)
        {
            errors.Add($"Size system '{row[Columns.SizeSystem]}' is not one of EU, UK, US, Kids, Custom or Free Size.");
        }

        string? size = null;
        if (system == SizeSystem.FreeSize)
        {
            size = SizeLabels.FreeSize;
        }
        else if (row[Columns.Size] is { } sizeText)
        {
            size = Try(() => SizeLabels.Normalize(sizeText), errors);
        }

        var width = row[Columns.Width] is { } widthText ? Try(() => ProductVariant.NormalizeWidth(widthText), errors) : null;
        var colour = row[Columns.Colour];
        if (colour is not null && Try(() => ColourCodes.Suggest(colour), errors) is null)
        {
            colour = null;
        }

        string? barcode = null;
        if (row[Columns.Barcode] is { } code)
        {
            barcode = Barcodes.Check(code, Barcodes.Detect(code)) is { } barcodeError ? Add(barcodeError) : code.Trim();
        }

        if (row[Columns.SupplierArticleReference] is { } reference)
        {
            if (row[Columns.Supplier] is null)
            {
                errors.Add("Enter the supplier for the supplier article reference.");
            }
            else if (ArticleNumber.Check(reference) is { } referenceError)
            {
                errors.Add($"Supplier article reference: {referenceError}");
            }
        }

        foreach (var (column, max) in new[] { (Columns.Brand, NamedMasterEntity.NameMaxLength), (Columns.Material, NamedMasterEntity.NameMaxLength),
            (Columns.Season, NamedMasterEntity.NameMaxLength), (Columns.Collection, NamedMasterEntity.NameMaxLength), (Columns.Colour, NamedMasterEntity.NameMaxLength),
            (Columns.Supplier, Domain.Purchasing.Supplier.NameMaxLength), (Columns.Notes, Product.DescriptionMaxLength) })
        {
            if (row[column] is { Length: var length } && length > max)
            {
                errors.Add($"{column.TrimEnd('*')} must be at most {max} characters.");
            }
        }

        if (errors.Count > 0 || category is null)
        {
            return null;
        }

        var input = new ProductInput(article!, name!, category.Id, cost, retail ?? 0, row[Columns.Brand], row[Columns.Supplier], row[Columns.SupplierArticleReference],
            row[Columns.Material], gender ?? ProductAudience.Unisex, row[Columns.Season], row[Columns.Collection], wholesale, minimum, reorder, row[Columns.Notes], maximum, unit);
        return new ParsedRow(row.RowNumber, ArticleNumber.Normalize(article), input, category.Name, colour, size, system ?? SizeSystem.EU, width, reorder, barcode);

        string? Add(string message)
        {
            errors.Add(message);
            return null;
        }
    }

    private static decimal? Money(ProductSheetRow row, string column, bool required, List<string> errors)
    {
        var label = column.TrimEnd('*');
        if (row[column] is not { } text)
        {
            if (required)
            {
                errors.Add($"Enter the {label.ToLowerInvariant()}.");
            }

            return null;
        }

        var cleaned = text.Replace("PKR", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("Rs.", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("Rs", string.Empty, StringComparison.OrdinalIgnoreCase).Replace(",", string.Empty, StringComparison.Ordinal).Trim();
        if (!decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            errors.Add($"{label} '{text}' is not an amount.");
            return null;
        }

        if (value < 0)
        {
            errors.Add($"{label} cannot be negative.");
            return null;
        }

        if (decimal.Round(value, Domain.Common.Money.AmountDecimals) != value)
        {
            errors.Add($"{label} must have at most 2 decimal places.");
            return null;
        }

        return value;
    }

    private static string? Try(Func<string?> parse, List<string> errors)
    {
        try
        {
            return parse();
        }
        catch (DomainException ex)
        {
            errors.Add(ex.Message);
            return null;
        }
    }
}

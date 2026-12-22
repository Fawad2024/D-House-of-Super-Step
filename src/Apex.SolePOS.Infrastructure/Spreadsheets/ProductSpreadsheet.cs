using System.Globalization;
using System.IO.Compression;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Catalog;
using ClosedXML.Excel;
using Columns = Apex.SolePOS.Application.Abstractions.ProductSheetColumns;

namespace Apex.SolePOS.Infrastructure.Spreadsheets;

/// <summary>Excel (.xlsx) product sheets with ClosedXML. The "Products" sheet has one row per size and colour.</summary>
public sealed class ProductSpreadsheet : IProductSpreadsheet
{
    public const string ProductsSheet = "Products";
    public const string HelpSheet = "How to fill in";
    public const string CategoriesSheet = "Categories";

    /// <summary>
    /// Reads at most <see cref="MaxFileBytes"/> into memory and checks the workbook's zip directory before ClosedXML
    /// unpacks it: too many parts or too much unpacked data are refused.
    /// </summary>
    internal static MemoryStream CheckedCopy(Stream stream)
    {
        var copy = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (copy.Length + read > MaxFileBytes)
            {
                copy.Dispose();
                throw new AppValidationException($"The file is larger than {MaxFileBytes / (1024 * 1024)} MB. Split it into smaller files of at most 5,000 rows.");
            }

            copy.Write(buffer, 0, read);
        }

        copy.Position = 0;
        try
        {
            using var zip = new ZipArchive(copy, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > MaxParts || zip.Entries.Sum(e => e.Length) > MaxUnpackedBytes)
            {
                throw new AppValidationException("This workbook is unusually large inside and was not opened. Save the products into a new, plain .xlsx file and try again.");
            }
        }
        catch (InvalidDataException ex)
        {
            copy.Dispose();
            throw new AppValidationException("This file could not be opened as an Excel workbook (.xlsx). Save it from Excel as .xlsx and try again.", ex);
        }
        catch (AppValidationException)
        {
            copy.Dispose();
            throw;
        }

        copy.Position = 0;
        return copy;
    }

    /// <summary>Largest workbook file accepted (5,000 rows need far less).</summary>
    public const long MaxFileBytes = 10 * 1024 * 1024;

    /// <summary>Largest total unpacked size of the workbook's parts: protects a 4 GB computer from a "zip bomb".</summary>
    public const long MaxUnpackedBytes = 200 * 1024 * 1024;

    public const int MaxParts = 1000;

    public IReadOnlyList<ProductSheetRow> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var copy = CheckedCopy(stream);
        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(copy);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new AppValidationException("This file could not be opened as an Excel workbook (.xlsx). Save it from Excel as .xlsx and try again.", ex);
        }

        using (workbook)
        {
            foreach (var sheet in workbook.Worksheets)
            {
                var header = FindHeader(sheet);
                if (header is null)
                {
                    continue;
                }

                var (headerRow, columns) = header.Value;
                var rows = new List<ProductSheetRow>();
                var last = sheet.LastRowUsed()?.RowNumber() ?? headerRow;
                for (var r = headerRow + 1; r <= last; r++)
                {
                    var cells = new Dictionary<string, string?>(StringComparer.Ordinal);
                    foreach (var (name, column) in columns)
                    {
                        cells[name] = Text(sheet.Cell(r, column));
                    }

                    if (cells.Values.Any(v => !string.IsNullOrWhiteSpace(v)))
                    {
                        rows.Add(new ProductSheetRow(r, cells));
                    }
                }

                return rows;
            }
        }

        throw new AppValidationException($"No sheet has the column '{Columns.ArticleNumber}' in its first rows. Use the product template.");
    }

    public void WriteTemplate(Stream stream, IReadOnlyList<string> categories)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(categories);
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(ProductsSheet);
        WriteHeader(sheet, Columns.Import);
        for (var c = 1; c <= Columns.Import.Count; c++)
        {
            sheet.Cell(1, c).CreateComment().AddText(Columns.Help[Columns.Import[c - 1]]);
        }

        // Text columns stay text, so 00125 keeps its zeros and long barcodes are not turned into 1.23E+12.
        foreach (var name in Columns.Text.Where(Columns.Import.Contains))
        {
            sheet.Column(Columns.Import.ToList().IndexOf(name) + 1).Style.NumberFormat.Format = "@";
        }

        if (categories.Count > 0)
        {
            var list = workbook.AddWorksheet(CategoriesSheet);
            list.Cell(1, 1).Value = "Categories";
            list.Cell(1, 1).Style.Font.Bold = true;
            for (var i = 0; i < categories.Count; i++)
            {
                list.Cell(i + 2, 1).Value = categories[i];
            }

            list.Column(1).AdjustToContents();
            var categoryColumn = Columns.Import.ToList().IndexOf(Columns.Category) + 1;
            var validation = sheet.Range(2, categoryColumn, 5001, categoryColumn).CreateDataValidation();
            validation.List(list.Range(2, 1, categories.Count + 1, 1), true);
            validation.IgnoreBlanks = true;
            validation.ErrorMessage = "Choose one of the shop's categories.";
        }

        var help = workbook.AddWorksheet(HelpSheet);
        help.Cell(1, 1).Value = "Column";
        help.Cell(1, 2).Value = "What to enter";
        help.Row(1).Style.Font.Bold = true;
        var row = 2;
        foreach (var name in Columns.Import)
        {
            help.Cell(row, 1).Value = name;
            help.Cell(row, 2).Value = Columns.Help[name];
            row++;
        }

        row++;
        help.Cell(row++, 1).Value = "Example (do not copy into the Products sheet unless it is a real article):";
        help.Cell(row, 1).Value = "1056 | Ladies Formal Heel | Ladies Heels | 2500 | 4500 | Black | 36";
        help.Cell(row + 1, 1).Value = "1056 | Ladies Formal Heel | Ladies Heels | 2500 | 4500 | Black | 37";
        help.Cell(row + 2, 1).Value = "1056 | Ladies Formal Heel | Ladies Heels | 2500 | 4500 | Beige | 36";
        help.Column(1).AdjustToContents();
        help.Column(2).Width = 100;
        sheet.Columns().AdjustToContents(1, 1);
        sheet.SheetView.FreezeRows(1);
        workbook.SaveAs(stream);
    }

    public void WriteProducts(Stream stream, IReadOnlyList<ProductExportRow> rows, bool includeCosts)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(rows);
        var columns = Columns.Import.Where(c => includeCosts || c != Columns.PurchaseCost).Concat([Columns.Sku, Columns.Stock, Columns.Status]).ToList();
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(ProductsSheet);
        WriteHeader(sheet, columns);
        foreach (var name in Columns.Text.Where(columns.Contains))
        {
            sheet.Column(columns.IndexOf(name) + 1).Style.NumberFormat.Format = "@";
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var values = new Dictionary<string, XLCellValue>(StringComparer.Ordinal)
            {
                [Columns.ArticleNumber] = r.ArticleNumber,
                [Columns.Name] = r.Name,
                [Columns.Category] = r.Category,
                [Columns.PurchaseCost] = Number(r.PurchaseCost),
                [Columns.RetailPrice] = r.RetailPrice,
                [Columns.Colour] = r.Colour ?? string.Empty,
                [Columns.Size] = r.Size ?? string.Empty,
                [Columns.SizeSystem] = r.SizeSystem,
                [Columns.Width] = r.Width ?? string.Empty,
                [Columns.Brand] = r.Brand ?? string.Empty,
                [Columns.Supplier] = r.Supplier ?? string.Empty,
                [Columns.SupplierArticleReference] = r.SupplierArticleReference ?? string.Empty,
                [Columns.Material] = r.Material ?? string.Empty,
                [Columns.Gender] = r.Gender,
                [Columns.Season] = r.Season ?? string.Empty,
                [Columns.Collection] = r.Collection ?? string.Empty,
                [Columns.WholesalePrice] = Number(r.WholesalePrice),
                [Columns.MinimumSalePrice] = Number(r.MinimumSalePrice),
                [Columns.ReorderLevel] = r.ReorderLevel is { } level ? level : Blank.Value,
                [Columns.MaximumStock] = r.MaximumStock is { } maximum ? maximum : Blank.Value,
                [Columns.Unit] = StockUnits.Describe(r.Unit),
                [Columns.Barcode] = r.Barcode ?? string.Empty,
                [Columns.Notes] = r.Notes ?? string.Empty,
                [Columns.Sku] = r.Sku,
                [Columns.Stock] = r.Stock,
                [Columns.Status] = r.IsActive ? "Active" : "Inactive",
            };
            for (var c = 0; c < columns.Count; c++)
            {
                var cell = sheet.Cell(i + 2, c + 1);
                cell.Value = values[columns[c]];
                if (columns[c] is Columns.PurchaseCost or Columns.RetailPrice or Columns.WholesalePrice or Columns.MinimumSalePrice)
                {
                    cell.Style.NumberFormat.Format = "#,##0.00";
                }
            }
        }

        sheet.Columns().AdjustToContents(1, Math.Min(rows.Count + 1, 200));
        sheet.SheetView.FreezeRows(1);
        workbook.SaveAs(stream);
    }

    private static XLCellValue Number(decimal? value) => value is { } v ? v : Blank.Value;

    private static void WriteHeader(IXLWorksheet sheet, IReadOnlyList<string> columns)
    {
        for (var c = 0; c < columns.Count; c++)
        {
            sheet.Cell(1, c + 1).Value = columns[c];
        }

        var header = sheet.Range(1, 1, 1, columns.Count);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#EDE6D6");
    }

    /// <summary>The header row (within the first 10 rows) and the column of each known heading (asterisks optional).</summary>
    private static (int Row, List<(string Name, int Column)> Columns)? FindHeader(IXLWorksheet sheet)
    {
        static string Key(string text) => text.Replace("*", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant();
        var known = Columns.Import.ToDictionary(Key, c => c, StringComparer.Ordinal);
        for (var r = 1; r <= 10; r++)
        {
            var found = new List<(string Name, int Column)>();
            var lastColumn = sheet.Row(r).LastCellUsed()?.Address.ColumnNumber ?? 0;
            for (var c = 1; c <= lastColumn; c++)
            {
                if (known.TryGetValue(Key(sheet.Cell(r, c).GetString()), out var name) && found.All(f => f.Name != name))
                {
                    found.Add((name, c));
                }
            }

            if (found.Any(f => f.Name == Columns.ArticleNumber))
            {
                return (r, found);
            }
        }

        return null;
    }

    private static string? Text(IXLCell cell)
    {
        var value = cell.Value;
        if (value.IsBlank)
        {
            return null;
        }

        if (value.IsNumber)
        {
            // Excel keeps numbers as doubles; 15 significant digits give back exactly what was typed (1999.99, 37.5).
            var number = value.GetNumber();
            return Math.Abs(number) < 1e15 ? ((decimal)number).ToString(CultureInfo.InvariantCulture) : number.ToString("R", CultureInfo.InvariantCulture);
        }

        return value.IsText ? value.GetText().Trim() : cell.GetFormattedString().Trim();
    }
}

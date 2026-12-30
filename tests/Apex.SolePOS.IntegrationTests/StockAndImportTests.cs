using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Infrastructure.Spreadsheets;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Columns = Apex.SolePOS.Application.Abstractions.ProductSheetColumns;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>Opening stock through posted adjustments, the size/colour stock matrix, and Excel import and export.</summary>
public sealed class StockAndImportTests
{
    private const string StaffPassword = ProductCatalogTests.StaffPassword;

    [Fact]
    public async Task Shops_set_up_without_a_stock_location_get_Main_Store_once_at_start()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var stock = host.Get<StockService>();

        // Shops set up before setup asked for a stock location have none (simulated by removing it).
        await using (var db = host.CreateDbContext())
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF; DELETE FROM Warehouses; PRAGMA foreign_keys = ON;");
        }

        Assert.Empty(await stock.GetWarehousesAsync());

        await host.Get<IDatabaseInitializer>().InitializeAsync();
        var created = Assert.Single(await stock.GetWarehousesAsync());
        Assert.Equal(Warehouse.DefaultName, created.Name);
        Assert.True(created.IsDefault);

        await host.Get<IDatabaseInitializer>().InitializeAsync();
        Assert.Equal(created.Id, Assert.Single(await stock.GetWarehousesAsync()).Id);
    }

    [Fact]
    public async Task Opening_stock_is_added_by_a_posted_adjustment_with_ledger_rows_never_by_overwriting()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var stock = host.Get<StockService>();
        var heel = await ProductCatalogTests.CreateHeelAsync(host);
        var variants = (await host.Get<ProductService>().GetDetailsAsync(heel)).Variants;
        var black36 = variants.Single(v => v.Sku == "1056-BLK-36");
        var black37 = variants.Single(v => v.Sku == "1056-BLK-37");
        var warehouse = Assert.Single(await stock.GetWarehousesAsync());

        var first = await stock.PostOpeningStockAsync(new OpeningStockRequest(heel, warehouse.Id,
            [new OpeningStockLine(black36.Id, 5), new OpeningStockLine(black37.Id, 1)]));
        Assert.Equal("ADJ-000001", first.DocumentNumber);
        Assert.Equal(6, first.Pairs);
        var second = await stock.PostOpeningStockAsync(new OpeningStockRequest(heel, warehouse.Id, [new OpeningStockLine(black36.Id, 2)]));
        Assert.Equal("ADJ-000002", second.DocumentNumber);

        // Added, not overwritten: 5 + 2.
        var matrix = await stock.GetMatrixAsync(heel);
        Assert.Equal(["36", "37", "38"], matrix.Sizes);
        Assert.Equal(["Beige", "Black"], matrix.Rows.Select(r => r.Colour));
        var black = matrix.Rows.Single(r => r.Colour == "Black");
        Assert.Equal([7, 1, 0], black.Cells.Select(c => c.Available));
        Assert.Equal([StockLevel.Available, StockLevel.Low, StockLevel.OutOfStock], black.Cells.Select(c => c.Level));
        Assert.Equal(8, matrix.Total);
        Assert.Equal([7, 1, 0], matrix.SizeTotals);
        Assert.Equal(8, (await host.Get<ProductService>().GetDetailsAsync(heel)).TotalStock);
        Assert.Equal(8, (await host.Get<ProductService>().SearchAsync(new ProductQuery("1056"))).Items[0].TotalStock);

        await using (var db = host.CreateDbContext())
        {
            var adjustments = await db.StockAdjustments.Include(a => a.Lines).OrderBy(a => a.Number).ToListAsync();
            Assert.All(adjustments, a => Assert.Equal(DocumentStatus.Posted, a.Status));
            Assert.All(adjustments, a => Assert.Equal(AdjustmentReason.OpeningStock, a.Reason));
            Assert.All(adjustments, a => Assert.NotNull(a.ApprovedByUserId));
            var ledger = await db.InventoryTransactions.Where(t => t.ProductVariantId == black36.Id).OrderBy(t => t.BalanceAfter).ToListAsync();
            Assert.Equal([5, 7], ledger.Select(t => t.BalanceAfter));
            Assert.All(ledger, t => Assert.Equal(InventoryTransactionType.Opening, t.Type));
            Assert.All(ledger, t => Assert.Equal(2500m, t.UnitCost));
            Assert.Equal(2500m, (await db.InventoryBalances.SingleAsync(b => b.ProductVariantId == black36.Id)).AverageUnitCost);

            // The posted document and its ledger rows cannot be edited in the database.
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"InventoryTransactions\" SET \"QuantityChange\" = 50"));
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"StockAdjustments\" SET \"Notes\" = 'x'"));
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"StockAdjustmentLines\""));
        }

        var movements = await stock.GetMovementsAsync(heel);
        Assert.Equal(3, movements.Count);
        Assert.All(movements, m => Assert.Equal("Opening stock", m.Movement));
        Assert.Contains(movements, m => m.DocumentNumber == "ADJ-000002" && m.Variant == "Black / 36" && m.QuantityChange == 2 && m.BalanceAfter == 7);

        await Assert.ThrowsAsync<AppValidationException>(() =>
            stock.PostOpeningStockAsync(new OpeningStockRequest(heel, warehouse.Id, [new OpeningStockLine(black36.Id, -1)])));
        await Assert.ThrowsAsync<AppValidationException>(() => stock.PostOpeningStockAsync(new OpeningStockRequest(heel, warehouse.Id, [])));
        var other = await ProductCatalogTests.CreateHeelAsync(host, "1057", 3000m, "Red");
        await Assert.ThrowsAsync<AppValidationException>(() =>
            stock.PostOpeningStockAsync(new OpeningStockRequest(other, warehouse.Id, [new OpeningStockLine(black36.Id, 1)])));
    }

    [Fact]
    public async Task Staff_who_cannot_approve_adjustments_need_a_manager_to_approve_opening_stock()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var heel = await ProductCatalogTests.CreateHeelAsync(host);
        var variant = (await host.Get<ProductService>().GetDetailsAsync(heel)).Variants[0];
        var roles = host.Get<RoleManagementService>();
        var clerkRole = await roles.CreateRoleAsync("Stock clerk", "Counts and enters stock");
        await roles.SetPermissionsAsync(clerkRole, [Permissions.InventoryViewStock, Permissions.InventoryAdjustStock]);
        await host.CreateAndSignInAsync("clerk", clerkRole, StaffPassword);
        var stock = host.Get<StockService>();
        var warehouse = (await stock.GetWarehousesAsync())[0].Id;
        var request = new OpeningStockRequest(heel, warehouse, [new OpeningStockLine(variant.Id, 3)]);

        var needed = await Assert.ThrowsAsync<AppValidationException>(() => stock.PostOpeningStockAsync(request));
        Assert.Contains("manager must approve", needed.Message);
        var approval = new ManagerApprovalRequest(Permissions.InventoryApproveAdjustment, "Opening stock", TestHost.AdminUsername, "wrong-password", "First count");
        await Assert.ThrowsAsync<AppValidationException>(() => stock.PostOpeningStockAsync(request, approval));

        var result = await stock.PostOpeningStockAsync(request, approval with { ManagerPassword = TestHost.AdminPassword });
        Assert.Equal("Shop Owner (admin)", result.ApprovedBy);
        await using var db = host.CreateDbContext();
        var adjustment = await db.StockAdjustments.SingleAsync();
        var record = await db.ManagerApprovals.SingleAsync(a => a.Id == adjustment.ManagerApprovalId);
        Assert.Equal(Permissions.InventoryApproveAdjustment, record.Permission);
        Assert.Contains("clerk", record.RequestedByName);
        Assert.Equal(3, (await db.InventoryBalances.SingleAsync()).QuantityOnHand);
    }

    [Fact]
    public async Task The_template_and_an_export_open_again_and_keep_leading_zeros()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var import = host.Get<ProductImportService>();
        using var template = new MemoryStream();
        await import.WriteTemplateAsync(template);
        template.Position = 0;
        using (var workbook = new XLWorkbook(template))
        {
            var sheet = workbook.Worksheet(ProductSpreadsheet.ProductsSheet);
            Assert.Equal(Columns.Import, sheet.Row(1).Cells(1, Columns.Import.Count).Select(c => c.GetString()));
            Assert.Equal("@", sheet.Column(1).Style.NumberFormat.Format);
            Assert.Contains("Ladies Heels", workbook.Worksheet(ProductSpreadsheet.CategoriesSheet).Column(1).CellsUsed().Select(c => c.GetString()));
        }

        template.Position = 0;
        Assert.Empty(new ProductSpreadsheet().Read(template));

        var category = await ProductCatalogTests.CategoryAsync(host, "Accessories");
        await host.Get<ProductService>().CreateAsync(new ProductInput("00125", "Polish", category, 100m, 250m, Brand: "Kiwi"));
        await ProductCatalogTests.CreateHeelAsync(host);
        using var export = new MemoryStream();
        Assert.Equal(7, await import.ExportAsync(export, new ProductQuery(Status: ProductStatusFilter.All)));
        export.Position = 0;
        var rows = new ProductSpreadsheet().Read(export);
        Assert.Equal(7, rows.Count);
        var polish = rows.Single(r => r[Columns.Brand] == "Kiwi");
        Assert.Equal("00125", polish[Columns.ArticleNumber]);
        Assert.Equal("100", polish[Columns.PurchaseCost]);
        Assert.Contains(rows, r => r[Columns.Colour] == "Beige" && r[Columns.Size] == "37" && r[Columns.RetailPrice] == "4500");

        // Exported rows are duplicates of existing articles when imported again.
        var preview = await import.PreviewAsync(rows);
        Assert.All(preview.Rows, r => Assert.Equal(ImportRowStatus.AlreadyExists, r.Status));
        Assert.Equal(2, preview.ArticlesExisting);
    }

    [Fact]
    public async Task An_import_is_previewed_validated_and_imports_only_complete_articles()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await ProductCatalogTests.CreateHeelAsync(host, "1056");
        using var file = Workbook(
            ["0777", "Ladies Pump", "Pumps", "1200", "2400", "Black", "36", "", "", "Bata", "", "", "", "Women", "", "", "", "2000", "2", "4006381333931", ""],
            ["0777", "Ladies Pump", "Pumps", "1200", "2500", "Black", "37.5", "", "", "Bata", "", "", "", "Women", "", "", "", "", "", "", ""],
            ["0778", "Kids Sandal", "Kids' Shoes", "800", "1500", "Red", "10K", "Kids", "", "", "", "", "", "Girls", "", "", "", "", "", "", ""],
            ["0778", "Kids Sandal", "Kids' Shoes", "800", "1500", "red", "10k", "Kids", "", "", "", "", "", "Girls", "", "", "", "", "", "", ""],
            ["0779", "Belt", "Bags", "300", "700", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", ""],
            ["0780", "Socks", "Accessories", "abc", "200", "", "", "Free Size", "", "", "", "", "", "", "", "", "", "", "", "4006381333932", ""],
            ["1056", "Ladies Formal Heel", "Ladies Heels", "2500", "4500", "Black", "39", "", "", "", "", "", "", "", "", "", "", "", "", "", ""],
            ["0781", "Formal shoe", "Formal Shoes", "2000", "1900", "Brown", "42", "", "", "", "", "", "", "Men", "", "", "", "1950", "", "", ""]);
        var import = host.Get<ProductImportService>();
        var rows = import.ReadFile(file);
        Assert.Equal(8, rows.Count);
        Assert.Equal(2, rows[0].RowNumber);
        Assert.Equal("0777", rows[0][Columns.ArticleNumber]);

        var preview = await import.PreviewAsync(rows);
        Assert.Equal(ImportRowStatus.Ready, preview.Rows[0].Status);
        Assert.Equal(ImportRowStatus.Ready, preview.Rows[1].Status);
        Assert.Equal("Black / 37.5", preview.Rows[1].Item);
        Assert.Contains("also on row 4", preview.Rows[3].Message);
        Assert.Contains("fix row 5", preview.Rows[2].Message);
        Assert.Contains("no category 'Bags'", preview.Rows[4].Message);
        Assert.Contains("not an amount", preview.Rows[5].Message);
        Assert.Contains("last digit", preview.Rows[5].Message);
        Assert.Equal(ImportRowStatus.AlreadyExists, preview.Rows[6].Status);
        Assert.Contains("higher than the retail price", preview.Rows[7].Message);
        Assert.Equal(1, preview.ArticlesReady);
        Assert.Equal(2, preview.ItemsReady);
        Assert.Equal(1, preview.ArticlesExisting);
        Assert.Equal(5, preview.RowsWithErrors);

        var result = await import.ImportAsync(rows);
        Assert.Equal(new ImportResult(1, 2, 1, 5), result);
        var products = host.Get<ProductService>();
        var pump = await products.GetDetailsAsync((await products.FindExactAsync("0777"))!.Value);
        Assert.Equal("0777", pump.ArticleNumber);
        Assert.Equal("Bata", pump.Brand);
        Assert.Equal(2000m, pump.MinimumSalePrice);
        Assert.Equal(2, pump.ReorderLevel);
        Assert.Equal(["0777-BLK-36", "0777-BLK-37H"], pump.Variants.Select(v => v.Sku).Order());
        Assert.Equal(2500m, pump.Variants.Single(v => v.Size == "37.5").RetailPrice);
        Assert.Equal("4006381333931", pump.Variants.Single(v => v.Size == "36").Barcodes[0].Value);
        Assert.Null(await products.FindExactAsync("0778"));

        // Importing the same file again finds the article already there.
        var again = await import.PreviewAsync(rows);
        Assert.Equal(ImportRowStatus.AlreadyExists, again.Rows[0].Status);

        // Staff who cannot add products cannot import.
        await host.CreateAndSignInAsync("cashier1", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => import.PreviewAsync(rows));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => import.ImportAsync(rows));
    }

    [Fact]
    public async Task Unit_and_maximum_stock_are_kept_imported_and_exported()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var category = await ProductCatalogTests.CategoryAsync(host, "Accessories");

        var socksId = await products.CreateAsync(new ProductInput("S-1", "Socks", category, 100m, 250m, ReorderLevel: 3, MaximumStockLevel: 20, Unit: StockUnit.Piece));
        var socks = await products.GetDetailsAsync(socksId);
        Assert.Equal(StockUnit.Piece, socks.Unit);
        Assert.Equal(20, socks.MaximumStockLevel);

        // The maximum must be above the reorder level; clearing it is allowed.
        await Assert.ThrowsAsync<AppValidationException>(() =>
            products.UpdateAsync(socksId, new ProductInput("S-1", "Socks", category, 100m, 250m, ReorderLevel: 3, MaximumStockLevel: 3, Unit: StockUnit.Piece)));
        await products.UpdateAsync(socksId, new ProductInput("S-1", "Socks", category, 100m, 250m, ReorderLevel: 3));
        socks = await products.GetDetailsAsync(socksId);
        Assert.Null(socks.MaximumStockLevel);
        Assert.Equal(StockUnit.Pair, socks.Unit);

        var import = host.Get<ProductImportService>();
        string[] Row(string article, string max, string unit) =>
            [article, "Belt", "Accessories", "300", "700", "", "", "", "", "", "", "", "", "", "", "", "", "", "2", "", "", max, unit];
        using var file = Workbook(Row("B-1", "10", "Pieces"), Row("B-2", "1", "Box"));
        var rows = import.ReadFile(file);
        var preview = await import.PreviewAsync(rows);
        Assert.Equal(ImportRowStatus.Ready, preview.Rows[0].Status);
        Assert.Equal(ImportRowStatus.Error, preview.Rows[1].Status);
        Assert.Contains("Maximum stock", preview.Rows[1].Message, StringComparison.OrdinalIgnoreCase);
        await import.ImportAsync(rows);
        var belt = await products.GetDetailsAsync((await products.FindExactAsync("B-1"))!.Value);
        Assert.Equal(StockUnit.Piece, belt.Unit);
        Assert.Equal(10, belt.MaximumStockLevel);

        using var export = new MemoryStream();
        await import.ExportAsync(export, new ProductQuery("B-1"));
        export.Position = 0;
        var exported = new ProductSpreadsheet().Read(export).Single();
        Assert.Equal("10", exported[Columns.MaximumStock]);
        Assert.Equal("Pieces", exported[Columns.Unit]);
    }

    [Fact]
    public async Task Files_that_are_not_product_sheets_are_refused_clearly()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var import = host.Get<ProductImportService>();
        using var notExcel = new MemoryStream([1, 2, 3, 4]);
        Assert.Contains("could not be opened", Assert.Throws<AppValidationException>(() => import.ReadFile(notExcel)).Message);

        using var workbook = new XLWorkbook();
        workbook.AddWorksheet("Sheet1").Cell(1, 1).Value = "Something else";
        using var other = new MemoryStream();
        workbook.SaveAs(other);
        other.Position = 0;
        Assert.Contains("Article number", Assert.Throws<AppValidationException>(() => import.ReadFile(other)).Message);
        await Assert.ThrowsAsync<AppValidationException>(() => import.PreviewAsync([]));
    }

    private static MemoryStream Workbook(params string[][] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(ProductSpreadsheet.ProductsSheet);
        for (var c = 0; c < Columns.Import.Count; c++)
        {
            sheet.Cell(1, c + 1).Value = Columns.Import[c];
            sheet.Column(c + 1).Style.NumberFormat.Format = "@";
        }

        for (var r = 0; r < rows.Length; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                if (rows[r][c].Length > 0)
                {
                    var cell = sheet.Cell(r + 2, c + 1);
                    if (decimal.TryParse(rows[r][c], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var number)
                        && c is 3 or 4 or 16 or 17 or 18)
                    {
                        cell.Value = number;
                    }
                    else
                    {
                        cell.Value = rows[r][c];
                    }
                }
            }
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }
}

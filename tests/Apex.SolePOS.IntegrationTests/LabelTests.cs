using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Labels;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Shoe box labels end to end: labels work without any barcode (the SKU is printed and the till finds it), stored
/// manufacturer barcodes are printed as they are and found again, items come by article, size, search or goods
/// receipt, the print history keeps what was printed and cannot be changed, and only people allowed to print labels
/// can.
/// </summary>
public sealed class LabelTests
{
    private static LabelPrintRequest Request(LabelSource source, string? reference, params (LabelItem Item, string? Code, int Copies)[] items) =>
        new(source, reference, LabelSettings.Default.Describe(), "Label printer", [.. items.Select(i => new LabelPrintItem(i.Item.VariantId, i.Code, i.Copies))]);

    private static (DateTime From, DateTime To) Today(TestHost host)
    {
        var now = host.Clock.GetUtcNow().UtcDateTime;
        return (now.AddDays(-1), now.AddDays(1));
    }

    [Fact]
    public async Task Labels_work_without_barcodes_and_every_printed_code_is_found_by_the_till()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var labels = host.Get<LabelService>();

        // No barcodes anywhere: every size and colour still gets a label, with its SKU as a Code 128 barcode.
        var article = await labels.ForArticleAsync(till.Shop.Heel);
        Assert.Equal(["1056-BEI-36", "1056-BEI-37", "1056-BEI-38", "1056-BLK-36", "1056-BLK-37", "1056-BLK-38"], article.Select(i => i.Sku));
        Assert.All(article, i => Assert.Equal((null, "1056", 4_500m), (i.Barcode, i.ArticleNumber, i.Price)));
        Assert.Equal(("36", "Black", 10), (article[3].Size, article[3].Colour, article[3].Available));
        var plain = LabelComposer.Compose(article[3], LabelSettings.Default with { SkuAsBarcode = false }, "D House of Super Steps");
        Assert.Equal((LabelCode.None, (string?)null, "36", "BLACK", "PKR 4,500"), (plain.Code, plain.CodeValue, plain.Size, plain.Colour, plain.Price)); // no code at all

        // A manufacturer's EAN-13 is stored as given (never made up) and printed in its own kind.
        await host.Get<ProductService>().AddBarcodeAsync(till.Variant("1056-BLK-38"), "4006381333931");
        var scanned = await labels.FindAsync("4006381333931");
        var black38 = Assert.Single(scanned.Items);
        Assert.True(scanned.ExactCode);
        Assert.Equal(("1056-BLK-38", BarcodeKind.Ean13), (black38.Sku, black38.BarcodeKind));
        Assert.Equal(BarcodeKind.Ean13, LabelComposer.Compose(black38, LabelSettings.Default, "Shop").Symbol!.Kind);

        // Typing: an exact SKU in any case is one item; an article number is all its sizes; nothing is nothing.
        Assert.Equal("1056-BLK-36", Assert.Single((await labels.FindAsync(" 1056-blk-36 ")).Items).Sku);
        var search = await labels.FindAsync("1056");
        Assert.False(search.ExactCode);
        Assert.Equal(6, search.Items.Count);
        Assert.Empty((await labels.FindAsync("  ")).Items);
        Assert.Empty((await labels.FindAsync("no such shoe")).Items);

        // Every code printed on a label (barcode or SKU) brings up that very item at the till.
        foreach (var item in await labels.ForArticleAsync(till.Shop.Heel))
        {
            var code = LabelComposer.CodeValue(item, LabelSettings.Default)!;
            var found = (await till.Sales.LookupAsync(code)).Article;
            Assert.NotNull(found);
            Assert.Equal((till.Shop.Heel, item.VariantId), (found.ProductId, found.ScannedVariantId));
        }
    }

    [Fact]
    public async Task Barcodes_stay_unique_so_a_label_never_points_at_two_items()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await InventoryManagementTests.ShopAsync(host);
        var products = host.Get<ProductService>();
        await products.AddBarcodeAsync(shop.Variants["1056-BLK-36"], "8964000123454");

        // The same barcode, another item's SKU, or a wrong check digit are refused in plain words.
        await Assert.ThrowsAsync<AppValidationException>(() => products.AddBarcodeAsync(shop.Variants["1056-BLK-37"], "8964000123454"));
        await Assert.ThrowsAsync<AppValidationException>(() => products.AddBarcodeAsync(shop.Variants["1056-BLK-37"], "1056-BEI-36"));
        await Assert.ThrowsAsync<AppValidationException>(() => products.AddBarcodeAsync(shop.Variants["1056-BLK-37"], "8964000123455"));

        // Created barcodes are the SKUs: unique too, and the database refuses a copy even if the program did not.
        Assert.Equal(5, await products.GenerateBarcodesAsync(shop.Heel));
        await using var db = host.CreateDbContext();
        var values = await db.ProductBarcodes.Select(b => b.Value).ToListAsync();
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
        await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            db.ProductBarcodes.Add(new ProductBarcode(shop.Variants["1056-BLK-38"], "8964000123454", BarcodeKind.Ean13, isPrimary: false));
            await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Labels_for_a_goods_receipt_are_one_for_each_piece_received()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await InventoryManagementTests.ShopAsync(host);
        var supplier = await host.Get<SupplierService>().CreateAsync(new SupplierInput("Stylo Traders"));
        var purchases = host.Get<PurchaseService>();
        var date = new DateOnly(2026, 12, 13);
        var (orderId, _) = await purchases.CreateOrderAsync(new PurchaseOrderRequest(supplier, date, null,
            [new OrderLineInput(shop.Variants["1056-BLK-37"], 12, 2_000m), new OrderLineInput(shop.Variants["1056-BEI-36"], 3, 2_000m)]), approve: true);
        var lines = (await purchases.GetOrderAsync(orderId)).Lines;
        var receipt = await purchases.ReceiveAsync(new GoodsReceiptRequest(orderId, shop.Warehouse, date,
            [new ReceiveLineInput(lines.Single(l => l.Item == "Black / 37").LineId, 12), new ReceiveLineInput(lines.Single(l => l.Item == "Beige / 36").LineId, 2)]));

        var labels = host.Get<LabelService>();
        var items = await labels.ForGoodsReceiptAsync(receipt.Id);
        Assert.Equal(receipt.Number, items.Number);
        Assert.Equal([("1056-BLK-37", 12), ("1056-BEI-36", 2)], items.Items.Select(i => (i.Sku, i.Copies))); // in the order received
        var choice = Assert.Single(await labels.GetRecentReceiptsAsync());
        Assert.Equal((receipt.Id, 14, "Stylo Traders"), (choice.Id, choice.Pieces, choice.Supplier));
        await Assert.ThrowsAsync<NotFoundException>(() => labels.ForGoodsReceiptAsync(Guid.CreateVersion7()));

        var job = await labels.RecordAsync(Request(LabelSource.GoodsReceipt, items.Number, [.. items.Items.Select(i => (i, (string?)i.Sku, i.Copies))]));
        Assert.Equal((14, 2, "Goods received"), (job.Labels, job.Items, job.SourceText));
    }

    [Fact]
    public async Task The_print_history_keeps_what_was_printed_and_cannot_be_changed()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await InventoryManagementTests.ShopAsync(host);
        var labels = host.Get<LabelService>();
        var article = await labels.ForArticleAsync(shop.Heel);
        var (black36, black37) = (article.Single(i => i.Sku == "1056-BLK-36"), article.Single(i => i.Sku == "1056-BLK-37"));

        var job = await labels.RecordAsync(Request(LabelSource.Article, "1056", (black36, black36.Sku, 3), (black37, null, 2)));
        Assert.Equal((5, 2, "Shop Owner", "Label printer"), (job.Labels, job.Items, job.User, job.Printer));
        var (from, to) = Today(host);
        Assert.Equal(job.Id, Assert.Single(await labels.GetHistoryAsync(from, to)).Id);
        var lines = await labels.GetJobLinesAsync(job.Id);
        Assert.Equal([(1, "36", "Black", 4_500m, (string?)"1056-BLK-36", 3), (2, "37", "Black", 4_500m, null, 2)],
            lines.Select(l => (l.LineNumber, l.Size, l.Colour, l.Price, l.Barcode, l.Copies)));

        // Printing again uses today's price and the same numbers of labels; the old job still shows what was printed.
        await host.Get<ProductService>().BulkChangeRetailPricesAsync([shop.Heel], new PriceChange(PriceChangeMode.SetTo, 3_500m), "Sale");
        var again = await labels.ForReprintAsync(job.Id);
        Assert.Equal([(3_500m, 3), (3_500m, 2)], again.Select(i => (i.Price, i.Copies)));
        Assert.All(await labels.GetJobLinesAsync(job.Id), l => Assert.Equal(4_500m, l.Price));
        var reprint = await labels.RecordAsync(Request(LabelSource.Reprint, job.Id.ToString()[..8], [.. again.Select(i => (i, (string?)null, i.Copies))]));
        Assert.Equal(3_500m, (await labels.GetJobLinesAsync(reprint.Id))[0].Price);

        // Wrong requests are refused in plain words.
        async Task RefusedAsync(LabelPrintRequest request, string text) =>
            Assert.Contains(text, (await Assert.ThrowsAsync<AppValidationException>(() => labels.RecordAsync(request))).Message, StringComparison.Ordinal);
        await RefusedAsync(Request(LabelSource.Manual, null), "at least one item");
        await RefusedAsync(Request(LabelSource.Manual, null, (black36, null, 0)), "from 1 to 999");
        await RefusedAsync(Request(LabelSource.Manual, null, (black36, null, 1000)), "from 1 to 999");
        await RefusedAsync(Request(LabelSource.Manual, null, (black36, "4006381333931", 1)), "not the barcode or SKU");
        await RefusedAsync(Request(LabelSource.Manual, null, (black36, black37.Sku, 1)), "not the barcode or SKU");
        await RefusedAsync(Request(LabelSource.Manual, null, [.. Enumerable.Range(0, 6).Select(_ => (black36, (string?)null, 999))]), "5,000 labels");

        await using var db = host.CreateDbContext();
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.LabelsPrinted));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"LabelPrintLines\" SET \"Copies\" = 1;"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"LabelPrintJobs\" SET \"Printer\" = 'x';"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"LabelPrintLines\";"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"LabelPrintJobs\";"));
    }

    [Fact]
    public async Task The_label_setup_is_saved_by_people_who_manage_settings_and_printing_needs_its_own_permission()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await InventoryManagementTests.ShopAsync(host);
        var labels = host.Get<LabelService>();
        var setup = await labels.GetSetupAsync();
        Assert.Equal((LabelSettings.Default, true), (setup.Settings, setup.CanChange));

        var sheets = LabelSettings.Default with { WidthMm = 70m, HeightMm = 50m, Stock = LabelStock.A4Sheet, Dpi = 600, Code = LabelCode.QrCode, SheetPrinter = "Office A4" };
        await labels.SaveSettingsAsync(sheets);
        Assert.Equal(sheets, (await labels.GetSetupAsync()).Settings);
        await Assert.ThrowsAsync<AppValidationException>(() => labels.SaveSettingsAsync(sheets with { WidthMm = 10m }));
        await labels.SaveSettingsAsync(sheets with { WidthMm = 62.5m, HeightMm = 29m }); // a custom size
        Assert.Equal((62.5m, 29m), ((await labels.GetSetupAsync()).Settings.WidthMm, (await labels.GetSetupAsync()).Settings.HeightMm));
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.LabelSettingsChanged));
        }

        // An inventory manager prints labels with the shop's setup but cannot change it.
        await host.CreateAndSignInAsync("stock1", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.InventoryManager), ProductCatalogTests.StaffPassword);
        Assert.False((await labels.GetSetupAsync()).CanChange);
        Assert.Equal(6, (await labels.ForArticleAsync(shop.Heel)).Count);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => labels.SaveSettingsAsync(LabelSettings.Default));

        // A cashier cannot print labels or see the history.
        await ProductCatalogTests.SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        await host.CreateAndSignInAsync("cashier1", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Cashier), ProductCatalogTests.StaffPassword);
        var (from, to) = Today(host);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => labels.FindAsync("1056"));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => labels.ForArticleAsync(shop.Heel));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => labels.GetHistoryAsync(from, to));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => labels.GetSetupAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => labels.RecordAsync(Request(LabelSource.Manual, null)));
    }
}

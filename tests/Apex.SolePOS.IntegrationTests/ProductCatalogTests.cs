using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>Article-number-based products: creation, variants, SKUs, search, prices, barcodes, photos and permissions.</summary>
public sealed class ProductCatalogTests
{
    internal const string StaffPassword = "Staff12345";

    /// <summary>A file that the photo check accepts as PNG.</summary>
    internal static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 1, 2, 3, 4];

    internal static async Task<Guid> CategoryAsync(TestHost host, string name = "Ladies Heels") =>
        (await host.Get<CatalogService>().GetCategoriesAsync()).Single(c => c.Name == name).Id;

    internal static async Task<Guid> RoleIdAsync(TestHost host, string name) =>
        (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == name).Id;

    internal static async Task<Guid> CreateHeelAsync(TestHost host, string article = "1056", decimal retail = 4500m, params string[] colours)
    {
        var category = await CategoryAsync(host);
        return await host.Get<ProductService>().CreateAsync(
            new ProductInput(article, "Ladies Formal Heel", category, 2500m, retail, Brand: "Stylo", Material: "Leather", Gender: ProductAudience.Women),
            new VariantPlan(SizeSystem.EU, colours.Length == 0 ? ["Black", "Beige"] : colours, ["36", "37", "38"]));
    }

    internal static async Task SignInAgainAsync(TestHost host, string username, string password)
    {
        host.Session.SignOut();
        await host.SignInAsync(username, password);
    }

    [Fact]
    public async Task New_shops_start_with_the_footwear_categories_once()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var catalog = host.Get<CatalogService>();
        var categories = await catalog.GetCategoriesAsync();
        Assert.Equal(DefaultCategories.Names, categories.Select(c => c.Name));

        // The owner switches one off and renames another; a restart does not add them back.
        await catalog.SetCategoryActiveAsync(categories.Single(c => c.Name == "Pumps").Id, false);
        await catalog.RenameCategoryAsync(categories.Single(c => c.Name == "Flats").Id, "Ladies Flats");
        await host.Get<Apex.SolePOS.Application.Abstractions.IDatabaseInitializer>().InitializeAsync();
        var after = await catalog.GetCategoriesAsync();
        Assert.Equal(16, after.Count);
        Assert.False(after.Single(c => c.Name == "Pumps").IsActive);
        Assert.DoesNotContain(after, c => c.Name == "Flats");

        var id = await catalog.CreateCategoryAsync("Khussa");
        Assert.Equal("Khussa", (await catalog.GetCategoriesAsync())[^1].Name);
        await catalog.MoveCategoryAsync(id, -1);
        Assert.Equal("Khussa", (await catalog.GetCategoriesAsync())[^2].Name);
        await Assert.ThrowsAsync<AppValidationException>(() => catalog.CreateCategoryAsync("khussa"));

        // A switched-off category cannot be used for new articles.
        var pumps = after.Single(c => c.Name == "Pumps").Id;
        var error = await Assert.ThrowsAsync<AppValidationException>(() =>
            host.Get<ProductService>().CreateAsync(new ProductInput("P-1", "Court pump", pumps, 1000m, 2000m)));
        Assert.Contains("switched off", error.Message);
    }

    [Fact]
    public async Task An_article_gets_every_colour_and_size_with_readable_unique_skus()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var id = await CreateHeelAsync(host);

        var details = await products.GetDetailsAsync(id);
        Assert.Equal("1056", details.ArticleNumber);
        Assert.Equal(6, details.Variants.Count);
        Assert.Equal(["1056-BEI-36", "1056-BEI-37", "1056-BEI-38", "1056-BLK-36", "1056-BLK-37", "1056-BLK-38"], details.Variants.Select(v => v.Sku).Order());
        Assert.All(details.Variants, v => Assert.Equal(4500m, v.RetailPrice));
        Assert.All(details.Variants, v => Assert.Equal(2500m, v.PurchaseCost));
        Assert.Equal("Stylo", details.Brand);
        Assert.Equal(SizeSystem.EU, details.SizeSystem);

        // "1056-BLK" in size 36 would naturally be 1056-BLK-36 too: the collision gets a suffix.
        var other = await products.CreateAsync(new ProductInput("1056-BLK", "Other heel", details.CategoryId, 2000m, 3000m), new VariantPlan(SizeSystem.EU, [], ["36"]));
        Assert.Equal("1056-BLK-36-2", Assert.Single((await products.GetDetailsAsync(other)).Variants).Sku);

        // Adding sizes later skips what exists; half sizes and widths are supported.
        var added = await products.AddVariantsAsync(id, new VariantPlan(SizeSystem.EU, ["Black"], SizeLabels.ParseList("37-39", halfSizes: true)));
        Assert.Equal(3, added.Created);
        Assert.Equal(["1056-BLK-37H", "1056-BLK-38H", "1056-BLK-39"], added.Skus.Order());
        var wide = await products.AddVariantsAsync(id, new VariantPlan(SizeSystem.EU, ["Black"], ["38"], ["W"]));
        Assert.Equal("1056-BLK-38-W", Assert.Single(wide.Skus));
        Assert.Equal(0, (await products.AddVariantsAsync(id, new VariantPlan(SizeSystem.EU, ["black"], ["38"]))).Created);
    }

    [Fact]
    public async Task Article_numbers_keep_leading_zeros_and_duplicates_are_refused()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var category = await CategoryAsync(host, "Accessories");
        var zeros = await products.CreateAsync(new ProductInput("00125", "Shoe polish", category, 100m, 250m));
        var plain = await products.CreateAsync(new ProductInput("125", "Shoe brush", category, 150m, 300m));
        Assert.NotEqual(zeros, plain);
        Assert.Equal("00125", (await products.GetDetailsAsync(zeros)).ArticleNumber);
        Assert.Equal("Standard", Assert.Single((await products.GetDetailsAsync(zeros)).Variants).Label);

        await products.CreateAsync(new ProductInput("LAD-001", "Sandal", category, 1m, 2m));
        var duplicate = await Assert.ThrowsAsync<AppValidationException>(() => products.CreateAsync(new ProductInput("lad –001", "Copy", category, 1m, 2m)));
        Assert.Contains("LAD-001", duplicate.Message);

        // Free size articles get one "Free Size" item.
        var free = await products.CreateAsync(new ProductInput("SOCK-1", "Socks", category, 50m, 100m), new VariantPlan(SizeSystem.FreeSize, ["White"], []));
        Assert.Equal("SOCK-1-WHT-FS", Assert.Single((await products.GetDetailsAsync(free)).Variants).Sku);
    }

    [Fact]
    public async Task Search_finds_the_exact_article_first_then_partial_matches_codes_and_names()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var category = await CategoryAsync(host, "Sneakers");
        var p1250 = await products.CreateAsync(new ProductInput("1250", "Runner", category, 1m, 2m));
        var p00125 = await products.CreateAsync(new ProductInput("00125", "Court shoe", category, 1m, 2m));
        var p125 = await products.CreateAsync(new ProductInput("125", "Jogger", category, 1m, 2m));
        var p9 = await products.CreateAsync(new ProductInput("B-9", "Classic 125 edition", category, 1m, 2m));

        var page = await products.SearchAsync(new ProductQuery("125"));
        Assert.Equal(p125, page.Items[0].Id);
        Assert.True(page.Items[0].IsExactArticleMatch);
        Assert.Equal([p125, p1250, p00125, p9], page.Items.Select(i => i.Id));

        Assert.Equal(p00125, (await products.SearchAsync(new ProductQuery("00125"))).Items[0].Id);
        Assert.Equal(p9, Assert.Single((await products.SearchAsync(new ProductQuery("classic"))).Items).Id);
        Assert.Equal(p9, (await products.SearchAsync(new ProductQuery("b-9"))).Items[0].Id);

        // Barcode and SKU lookups (scanner) and exact lookup.
        var variant = Assert.Single((await products.GetDetailsAsync(p1250)).Variants);
        await products.AddBarcodeAsync(variant.Id, "4006381333931");
        Assert.Equal(p1250, await products.FindExactAsync("4006381333931"));
        Assert.Equal(p1250, (await products.SearchAsync(new ProductQuery("4006381333931"))).Items[0].Id);
        Assert.Equal(p00125, await products.FindExactAsync(" 00125 "));
        Assert.Null(await products.FindExactAsync("0125"));
    }

    [Fact]
    public async Task The_list_is_paged_and_shows_sizes_colours_stock_and_status()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var category = await CategoryAsync(host, "Flats");
        for (var i = 1; i <= 12; i++)
        {
            await products.CreateAsync(new ProductInput($"F{i}", $"Flat {i}", category, 1m, 2m));
        }

        var heel = await CreateHeelAsync(host);
        var first = await products.SearchAsync(new ProductQuery(PageSize: 5));
        Assert.Equal(13, first.TotalCount);
        Assert.Equal(3, first.PageCount);
        Assert.Equal(["F1", "F2", "F3", "F4", "F5"], first.Items.Select(i => i.ArticleNumber));
        Assert.Equal(3, (await products.SearchAsync(new ProductQuery(PageSize: 5, Page: 3))).Items.Count);

        var item = (await products.SearchAsync(new ProductQuery("1056"))).Items[0];
        Assert.Equal("36, 37, 38", item.Sizes);
        Assert.Equal("Beige, Black", item.Colours);
        Assert.Equal("Ladies Heels", item.Category);
        Assert.Equal(2500m, item.PurchaseCost);

        await products.SetActiveAsync(heel, false);
        Assert.Equal(12, (await products.SearchAsync(new ProductQuery())).TotalCount);
        Assert.Equal(heel, Assert.Single((await products.SearchAsync(new ProductQuery(Status: ProductStatusFilter.Inactive))).Items).Id);
        Assert.Equal(13, (await products.SearchAsync(new ProductQuery(Status: ProductStatusFilter.All))).TotalCount);
    }

    [Fact]
    public async Task Cashiers_see_stock_and_prices_but_never_purchase_costs_and_cannot_change_articles()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var id = await CreateHeelAsync(host);
        await host.Get<ProductService>().UpdateAsync(id, new ProductInput("1056", "Ladies Formal Heel", await CategoryAsync(host), 2600m, 4500m));
        await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        var products = host.Get<ProductService>();

        Assert.False(products.CanSeeCost);
        var page = await products.SearchAsync(new ProductQuery("1056"));
        Assert.False(page.CanSeeCost);
        Assert.Null(page.Items[0].PurchaseCost);
        Assert.Equal(4500m, page.Items[0].RetailPrice);
        var details = await products.GetDetailsAsync(id);
        Assert.Null(details.PurchaseCost);
        Assert.All(details.Variants, v => Assert.Null(v.PurchaseCost));
        Assert.All(await products.GetPriceHistoryAsync(id), h => Assert.Equal(PriceType.SalePrice, h.PriceType));
        Assert.All(await host.Get<StockService>().GetMovementsAsync(id), m => Assert.Null(m.UnitCost));

        await Assert.ThrowsAsync<PermissionDeniedException>(() => products.CreateAsync(new ProductInput("X1", "X", details.CategoryId, 1m, 2m)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => products.UpdateAsync(id, new ProductInput("1056", "Renamed", details.CategoryId, null, 4500m)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => products.SetActiveAsync(id, false));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => products.BulkChangeRetailPricesAsync([id], new PriceChange(PriceChangeMode.SetTo, 1m), null));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => products.GetExportRowsAsync(new ProductQuery()));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<CatalogService>().CreateCategoryAsync("Bags"));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<StockService>().PostOpeningStockAsync(
            new OpeningStockRequest(id, Guid.NewGuid(), [new OpeningStockLine(details.Variants[0].Id, 1)])));
    }

    [Fact]
    public async Task Prices_change_with_history_and_costs_need_the_cost_permission()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var heel = await CreateHeelAsync(host);
        var other = await CreateHeelAsync(host, "1057", 3000m, "Red");
        var details = await products.GetDetailsAsync(heel);

        // One size gets its own price; a new article price moves only the sizes that had the old price.
        var special = details.Variants.First(v => v.Sku == "1056-BLK-38");
        await products.UpdateVariantAsync(special.Id, new VariantUpdate(4800m, null, 3, true));
        await products.UpdateAsync(heel, new ProductInput("1056", "Ladies Formal Heel", details.CategoryId, null, 4700m, MinimumSalePrice: 4000m));
        details = await products.GetDetailsAsync(heel);
        Assert.Equal(4800m, details.Variants.Single(v => v.Id == special.Id).RetailPrice);
        Assert.All(details.Variants.Where(v => v.Id != special.Id), v => Assert.Equal(4700m, v.RetailPrice));
        Assert.Equal(3, details.Variants.Single(v => v.Id == special.Id).ReorderLevel);

        // Bulk +10%: rounded to paisa; history row per item.
        var result = await products.BulkChangeRetailPricesAsync([heel, other], new PriceChange(PriceChangeMode.ChangeByPercent, 10m), "Eid prices");
        Assert.Equal(2, result.Products);
        Assert.Equal(9, result.VariantsChanged);
        Assert.Equal(5280m, (await products.GetDetailsAsync(heel)).Variants.Single(v => v.Id == special.Id).RetailPrice);
        Assert.Equal(3300m, (await products.GetDetailsAsync(other)).RetailPrice);
        var history = await products.GetPriceHistoryAsync(heel);
        Assert.Contains(history, h => h.Reason == "Eid prices" && h.OldPrice == 4800m && h.NewPrice == 5280m && h.Variant == "Black / 38");

        // Going below an article's minimum selling price changes nothing at all.
        var error = await Assert.ThrowsAsync<AppValidationException>(() =>
            products.BulkChangeRetailPricesAsync([other, heel], new PriceChange(PriceChangeMode.SetTo, 3500m), null));
        Assert.Contains("minimum", error.Message);
        Assert.Equal(3300m, (await products.GetDetailsAsync(other)).RetailPrice);

        await products.BulkChangeCostsAsync([heel], new PriceChange(PriceChangeMode.ChangeByAmount, 100m), "New supplier rate");
        Assert.All((await products.GetDetailsAsync(heel)).Variants, v => Assert.Equal(2600m, v.PurchaseCost));

        // An inventory manager may change retail prices but not costs (no "View purchase costs").
        await host.CreateAndSignInAsync("stock1", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.InventoryManager), StaffPassword);
        await products.BulkChangeRetailPricesAsync([other], new PriceChange(PriceChangeMode.ChangeByAmount, -300m), null);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => products.BulkChangeCostsAsync([other], new PriceChange(PriceChangeMode.SetTo, 1m), null));
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            products.UpdateAsync(other, new ProductInput("1057", "Ladies Formal Heel", details.CategoryId, 1m, 3000m)));
        Assert.Null((await products.GetDetailsAsync(other)).PurchaseCost);
    }

    [Fact]
    public async Task Barcodes_are_optional_checked_unique_and_generated_as_code_128()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var heel = await CreateHeelAsync(host);
        var variants = (await products.GetDetailsAsync(heel)).Variants;

        await products.AddBarcodeAsync(variants[0].Id, "4006381333931");
        var wrongDigit = await Assert.ThrowsAsync<AppValidationException>(() => products.AddBarcodeAsync(variants[1].Id, "4006381333932"));
        Assert.Contains("last digit", wrongDigit.Message);
        await Assert.ThrowsAsync<AppValidationException>(() => products.AddBarcodeAsync(variants[1].Id, "4006381333931"));
        await Assert.ThrowsAsync<AppValidationException>(() => products.AddBarcodeAsync(variants[1].Id, variants[2].Sku.ToLowerInvariant()));

        Assert.Equal(5, await products.GenerateBarcodesAsync(heel));
        Assert.Equal(0, await products.GenerateBarcodesAsync(heel));
        var withCodes = (await products.GetDetailsAsync(heel)).Variants;
        Assert.All(withCodes, v => Assert.True(Assert.Single(v.Barcodes).IsPrimary));
        var generated = withCodes.Single(v => v.Id == variants[1].Id).Barcodes[0];
        Assert.Equal(BarcodeKind.Code128, generated.Kind);
        Assert.Equal(variants[1].Sku, generated.Value);

        await products.RemoveBarcodeAsync(generated.Id);
        Assert.Empty((await products.GetDetailsAsync(heel)).Variants.Single(v => v.Id == variants[1].Id).Barcodes);
    }

    [Fact]
    public async Task Duplicating_copies_the_article_without_stock_barcodes_or_history()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var heel = await CreateHeelAsync(host);
        await products.GenerateBarcodesAsync(heel);
        await products.AddPhotoAsync(heel, new PhotoInput(Png, Png));
        var warehouse = (await host.Get<StockService>().GetWarehousesAsync())[0].Id;
        var source = await products.GetDetailsAsync(heel);
        await host.Get<StockService>().PostOpeningStockAsync(new OpeningStockRequest(heel, warehouse, [new OpeningStockLine(source.Variants[0].Id, 4)]));

        var copy = await products.DuplicateAsync(heel, "1056-B", "Ladies Formal Heel (gold)");
        var details = await products.GetDetailsAsync(copy);
        Assert.Equal("1056-B", details.ArticleNumber);
        Assert.Equal("Ladies Formal Heel (gold)", details.Name);
        Assert.Equal(6, details.Variants.Count);
        Assert.All(details.Variants, v => Assert.StartsWith("1056-B-", v.Sku, StringComparison.Ordinal));
        Assert.All(details.Variants, v => Assert.Empty(v.Barcodes));
        Assert.Equal(0, details.TotalStock);
        Assert.Single(details.Photos);
        Assert.Equal("Stylo", details.Brand);
        Assert.Equal(2500m, details.PurchaseCost);
        await Assert.ThrowsAsync<AppValidationException>(() => products.DuplicateAsync(heel, "1056"));
    }

    [Fact]
    public async Task Photos_have_thumbnails_for_lists_and_a_main_photo()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var heel = await CreateHeelAsync(host);
        var thumbnail = Png.Concat(new byte[] { 9 }).ToArray();
        await products.AddPhotoAsync(heel, new PhotoInput(Png, Png));
        await products.AddPhotoAsync(heel, new PhotoInput(Png, thumbnail));
        var photos = (await products.GetDetailsAsync(heel)).Photos;
        Assert.Equal(2, photos.Count);
        Assert.Equal(Png, (await products.SearchAsync(new ProductQuery("1056"))).Items[0].Thumbnail);

        await products.SetMainPhotoAsync(photos[1].Id);
        Assert.Equal(thumbnail, (await products.SearchAsync(new ProductQuery("1056"))).Items[0].Thumbnail);
        Assert.Equal(Png, await products.GetPhotoAsync(photos[1].Id));
        await products.RemovePhotoAsync(photos[0].Id);
        Assert.Single((await products.GetDetailsAsync(heel)).Photos);

        for (var i = 0; i < ProductImage.MaxPerProduct - 1; i++)
        {
            await products.AddPhotoAsync(heel, new PhotoInput(Png, Png));
        }

        await Assert.ThrowsAsync<AppValidationException>(() => products.AddPhotoAsync(heel, new PhotoInput(Png, Png)));
        await Assert.ThrowsAsync<AppValidationException>(() => products.AddPhotoAsync(heel, new PhotoInput([1, 2, 3], Png)));
    }

    [Fact]
    public async Task Supplier_and_supplier_article_reference_are_found_or_created()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var products = host.Get<ProductService>();
        var category = await CategoryAsync(host);
        var id = await products.CreateAsync(new ProductInput("2001", "Wedge", category, 900m, 1800m, Supplier: "Lahore Footwear", SupplierArticleReference: "LF-77"));
        var details = await products.GetDetailsAsync(id);
        Assert.Equal("Lahore Footwear", details.Supplier);
        Assert.Equal("LF-77", details.SupplierArticleReference);
        Assert.Equal(id, await products.FindExactAsync("lf-77"));

        await using (var db = host.CreateDbContext())
        {
            Assert.Equal("S0001", (await db.Suppliers.SingleAsync()).Code);
        }

        var taken = await Assert.ThrowsAsync<AppValidationException>(() =>
            products.CreateAsync(new ProductInput("2002", "Wedge 2", category, 900m, 1800m, Supplier: "lahore footwear", SupplierArticleReference: "lf-77")));
        Assert.Contains("2001", taken.Message);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            products.CreateAsync(new ProductInput("2003", "Wedge 3", category, 900m, 1800m, SupplierArticleReference: "LF-78")));
    }
}

using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>One article: stock by size, prices, barcodes and photos.</summary>
public sealed class ProductDetailsViewModelTests
{
    private static async Task<ProductDetailsViewModel> Open(Shop shop, string article)
    {
        var page = await shop.OpenAsync<ProductsViewModel>();
        await Press(page, page.OpenRowCommand, page.Rows.First(r => r.Item.ArticleNumber == article));
        Assert.Null(page.Details.ErrorMessage);
        return page.Details;
    }

    [Fact]
    public Task Opening_stock_is_added_once() => Shop.Run(async shop =>
    {
        var page = await Open(shop, "1003");
        await Press(page, page.StartOpeningStockCommand);
        await Press(page, page.CancelOpeningStockCommand);
        Assert.False(page.IsEnteringStock);
        await Press(page, page.StartOpeningStockCommand);
        Assert.Contains("at least one box", await Refused(page, page.PostOpeningStockCommand));
        var box = page.Matrix[0].Cells[0];
        box.Quantity = "six";
        Assert.Contains("whole number", await Refused(page, page.PostOpeningStockCommand));
        box.Quantity = "6";
        await Press(page, page.PostOpeningStockCommand);
        Assert.Equal(6, page.MatrixTotal);
        Assert.Equal(6, await shop.StockAsync("1003"));
    });

    [Fact]
    public Task Price_barcode_sizes_and_labels_of_an_article() => Shop.Run(async shop =>
    {
        var page = await Open(shop, "1001");
        List<string> opened = [];
        shop.Get<ShellNavigator>().NavigationRequested += (_, key) => opened.Add(key);
        await Press(page, page.PrintArticleLabelsCommand);
        await Refused(page, page.PrintVariantLabelCommand);
        page.ErrorMessage = null;
        page.SelectedVariant = page.Variants[0];
        var id = page.SelectedVariant.Variant.Id;
        await Press(page, page.PrintVariantLabelCommand);
        Assert.Equal([ModuleKeys.Barcodes, ModuleKeys.Barcodes], opened);

        page.VariantPrice = "abc";
        await Refused(page, page.SaveVariantCommand);
        page.VariantPrice = "3750";
        await Press(page, page.SaveVariantCommand);
        Assert.Equal(3_750m, (await shop.ArticleAsync("1001")).Variants.First(v => v.Id == id).RetailPrice);
        page.SelectedVariant = page.Variants.First(v => v.Variant.Id == id);
        await Refused(page, page.AddBarcodeCommand);
        page.NewBarcode = "MOCK-BOX-0001";
        await Press(page, page.AddBarcodeCommand);
        page.SelectedVariant = page.Variants.First(v => v.Variant.Id == id);
        var barcode = page.SelectedBarcodes.First(b => b.Value == "MOCK-BOX-0001");
        await Press(page, page.RemoveBarcodeCommand, barcode);
        Assert.DoesNotContain(page.SelectedBarcodes, b => b.Value == "MOCK-BOX-0001");
        await Press(page, page.GenerateBarcodesCommand);
        await Press(page, page.CloseVariantCommand);
        Assert.Null(page.SelectedVariant);

        await Refused(page, page.AddVariantsCommand);
        page.AddColours = "Black";
        page.AddSizes = "39";
        await Press(page, page.AddVariantsCommand);
        Assert.Equal(7, (await shop.ArticleAsync("1001")).Variants.Count);
    });

    [Fact]
    public Task Photos_copy_and_switching_off() => Shop.Run(async shop =>
    {
        var page = await Open(shop, "1002");
        foreach (var name in new[] { "one.png", "two.png" })
        {
            Outside.File = shop.Picture(name);
            await Press(page, page.AddPhotosCommand);
        }

        await Press(page, page.MakeMainPhotoCommand, page.Photos.First(p => !p.IsMain));
        await Press(page, page.RemovePhotoCommand, page.Photos.First(p => !p.IsMain));
        Assert.True(Assert.Single(page.Photos).IsMain);
        await Press(page, page.StartDuplicateCommand);
        await Press(page, page.CancelDuplicateCommand);
        Assert.False(page.IsDuplicating);
        await Press(page, page.StartDuplicateCommand);
        await Refused(page, page.DuplicateCommand);
        page.DuplicateArticle = "1005";
        await Press(page, page.DuplicateCommand);
        Assert.Equal(2, (await shop.ArticleAsync("1005")).Variants.Count);
        page = await Open(shop, "1002");
        await Press(page, page.ToggleActiveCommand);
        Assert.False((await shop.ArticleAsync("1002")).IsActive);
        await Press(page, page.EditCommand);
    });
}

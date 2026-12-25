using System.IO.Compression;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Products: the list, price changes and Excel.</summary>
public sealed class ProductsViewModelTests
{
    [Fact]
    public Task Articles_are_searched_and_opened() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ProductsViewModel>();
        Assert.Equal(3, page.TotalCount);
        page.SearchText = "Oxford";
        await Press(page, page.SearchNowCommand);
        Assert.Equal("1002", Assert.Single(page.Rows).Item.ArticleNumber);
        await Press(page, page.OpenRowCommand, page.Rows[0]);
        Assert.True(page.IsDetails);
        await Press(page, page.BackToListCommand);
        await Press(page, page.ClearSearchCommand);
        await Press(page, page.SearchNowCommand);
        Assert.Equal(3, page.Rows.Count);
        page.SearchText = "1003";
        await Press(page, page.SearchNowCommand); // an exact number opens the article
        Assert.Equal("1003", page.Details.Product!.ArticleNumber);
        await Press(page, page.BackToListCommand);
        page.SearchText = "7777";
        await Press(page, page.SearchNowCommand);
        await Press(page, page.AddArticleCommand);
        Assert.Equal("7777", page.Form.ArticleNumber);
    });

    [Fact]
    public Task Many_articles_are_shown_page_by_page() => Shop.Run(async shop =>
    {
        var products = shop.Get<IProductService>();
        var like = await shop.ArticleAsync("1003");
        for (var i = 0; i < 120; i++)
        {
            await products.DuplicateAsync(like.Id, $"20{i:000}", "Mock Copy");
        }

        var page = await shop.OpenAsync<ProductsViewModel>();
        Assert.True(page.PageCount > 1);
        Assert.False(page.PreviousPageCommand.CanExecute(null));
        await Press(page, page.NextPageCommand);
        Assert.Equal(2, page.Page);
        await Press(page, page.PreviousPageCommand);
        Assert.Equal(1, page.Page);
    });

    [Fact]
    public Task Prices_of_chosen_articles_are_changed_together() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ProductsViewModel>();
        await Press(page, page.CheckAllCommand);
        Assert.Equal(3, page.CheckedCount);
        await Press(page, page.ClearChecksCommand);
        Assert.Equal(0, page.CheckedCount);
        page.Rows.First(r => r.Item.ArticleNumber == "1002").IsChecked = true;
        page.BulkValue = "ten";
        await Refused(page, page.ApplyBulkCommand);
        page.BulkModeChoice = page.BulkModes.First(m => m.Value == PriceChangeMode.ChangeByPercent);
        page.BulkValue = "10%";
        page.BulkReason = "Season";
        await Press(page, page.ApplyBulkCommand);
        Assert.All((await shop.ArticleAsync("1002")).Variants, v => Assert.Equal(5_500m, v.RetailPrice));
        Assert.All((await shop.ArticleAsync("1001")).Variants, v => Assert.Equal(3_500m, v.RetailPrice));
    });

    [Fact]
    public Task Articles_go_to_excel_and_come_back() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ProductsViewModel>();
        Outside.File = Path.Combine(shop.Folder, "template.xlsx");
        await Press(page, page.DownloadTemplateCommand);
        Assert.True(new FileInfo(Outside.File).Length > 0);
        Outside.File = Path.Combine(shop.Folder, "products.xlsx");
        await Press(page, page.ExportCommand);
        Assert.StartsWith("9 rows", page.StatusMessage);
        Assert.Contains(Outside.Started, s => s.FileName == Outside.File);

        await Press(page, page.StartImportCommand);
        Assert.True(page.IsImport);
        Assert.All(page.ImportRows, r => Assert.Equal("Already exists", r.Status));
        await Press(page, page.CancelImportCommand);
        Assert.True(page.IsList);

        using (var file = ZipFile.Open(Outside.File, ZipArchiveMode.Update)) // the same list with new article numbers
        {
            foreach (var part in file.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal)).ToList())
            {
                string text;
                using (var reader = new StreamReader(part.Open()))
                {
                    text = reader.ReadToEnd();
                }

                using var writer = new StreamWriter(part.Open());
                writer.BaseStream.SetLength(0);
                writer.Write(text.Replace(">100", ">300", StringComparison.Ordinal));
            }
        }

        await Press(page, page.StartImportCommand);
        Assert.Equal(9, page.ImportRows.Count(r => r.Status == "Ready"));
        await Press(page, page.ConfirmImportCommand);
        Assert.StartsWith("3 articles", page.StatusMessage);
        Assert.Equal(6, page.TotalCount);
    });
}

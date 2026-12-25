using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Application.Inventory;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Counting the shelves.</summary>
public sealed class StockCountsViewModelTests
{
    private static async Task<StockCountsViewModel> Start(Shop shop, string article)
    {
        var page = await shop.OpenAsync<StockCountsViewModel>();
        page.Scope = page.Scopes.First(s => s.Value == CountScopeKind.Article);
        await Refused(page, page.StartCommand);
        page.ScopeArticle = article;
        await Press(page, page.StartCommand);
        Assert.True(page.IsSheetOpen);
        return page;
    }

    [Fact]
    public Task A_count_corrects_the_stock_after_approval() => Shop.Run(async shop =>
    {
        var page = await Start(shop, "1002");
        page.ScanText = (await shop.ArticleAsync("1002")).Variants[0].Sku;
        await Press(page, page.ScanCommand);
        Assert.Equal("1", page.SelectedLine!.Counted);
        await Press(page, page.SaveCommand);
        await Press(page, page.CloseSheetCommand);
        Assert.False(page.IsSheetOpen);
        await Press(page, page.OpenCommand, page.Counts[0]);
        await Press(page, page.MarkRestZeroCommand);
        Assert.All(page.Lines, l => Assert.True(l.IsCounted));
        await Press(page, page.SubmitCommand);
        Assert.True(page.SheetIsSubmitted);
        await Press(page, page.ReopenCommand);
        Assert.True(page.SheetIsEditable);
        await Press(page, page.ApproveCommand);
        Assert.Equal(1, await shop.StockAsync("1002"));
    });

    [Fact]
    public Task A_cancelled_count_changes_nothing() => Shop.Run(async shop =>
    {
        var before = await shop.StockAsync("1001");
        var page = await Start(shop, "1001");
        page.Lines[0].Counted = "0";
        await Press(page, page.CancelCountCommand);
        Assert.False(page.IsSheetOpen);
        Assert.Equal(before, await shop.StockAsync("1001"));
    });
}

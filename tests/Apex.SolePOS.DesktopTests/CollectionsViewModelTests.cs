using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Collections of articles.</summary>
public sealed class CollectionsViewModelTests
{
    [Fact]
    public Task A_collection_is_filled_and_switched_off() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<CollectionsViewModel>();
        await Refused(page, page.AddCommand);
        page.NewName = "Mock Winter";
        await Press(page, page.AddCommand);
        page.NameText = "Mock Eid";
        await Press(page, page.RenameCommand);
        await Refused(page, page.AddArticlesCommand);
        page.ArticleNumbers = "1001, 1002";
        await Press(page, page.AddArticlesCommand);
        Assert.Equal("2 articles were added.", page.StatusMessage);
        await Press(page, page.RemoveArticleCommand, page.Articles[0]);
        Assert.Single(page.Articles);
        await Press(page, page.SwitchCommand);
        Assert.False(page.Selected!.Item.IsActive);
        Assert.Equal("Mock Eid", page.Selected.Item.Name);
    });
}

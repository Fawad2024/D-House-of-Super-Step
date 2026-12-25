using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Stock on hand, alerts and locations.</summary>
public sealed class StockViewModelTests
{
    [Fact]
    public Task Stock_is_found_and_shown_by_size() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<StockViewModel>();
        page.Search = "1001";
        await Press(page, page.FindCommand);
        page.Selected = page.Items[0];
        await Ui.Settle();
        Assert.True(page.HasArticle);
        Assert.Equal(57, page.GridTotal); // 60 pieces less three sold
        await Press(page, page.ToggleMovementsCommand);
        Assert.NotEmpty(page.Movements);
        page.SlowDays = "x";
        await Refused(page, page.LoadAlertsCommand);
        page.SlowDays = "30";
        await Press(page, page.LoadAlertsCommand);
    });

    [Fact]
    public Task Long_lists_are_shown_page_by_page() => Shop.Run(async shop =>
    {
        var like = await shop.ArticleAsync("1001");
        for (var i = 0; i < 60; i++)
        {
            await shop.Get<IProductService>().DuplicateAsync(like.Id, $"20{i:000}", "Mock Copy");
        }

        var page = await shop.OpenAsync<StockViewModel>();
        page.Filter = page.Filters.First(f => f.Value == StockFilter.All);
        await Press(page, page.FindCommand);
        Assert.True(page.HasNext);
        await Press(page, page.NextPageCommand);
        Assert.Equal(2, page.Page);
        Assert.True(page.HasPrevious);
        await Press(page, page.PreviousPageCommand);
        Assert.Equal(1, page.Page);
    });

    [Fact]
    public Task Locations_are_added_renamed_made_main_and_switched_off() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<StockViewModel>();
        await Press(page, page.LoadLocationsCommand);
        await Refused(page, page.AddLocationCommand);
        page.NewLocationName = "Store Room";
        await Press(page, page.AddLocationCommand);
        page.SelectedLocation = page.Locations.First(l => l.Name == "Store Room");
        page.RenameTo = "Basement";
        await Press(page, page.RenameLocationCommand);
        page.SelectedLocation = page.Locations.First(l => l.Name == "Basement");
        await Press(page, page.MakeDefaultCommand);
        page.SelectedLocation = page.Locations.First(l => l.Name == "Main Store");
        await Press(page, page.MakeDefaultCommand);
        page.SelectedLocation = page.Locations.First(l => l.Name == "Basement");
        await Press(page, page.ToggleActiveCommand);
        Assert.False(page.Locations.First(l => l.Name == "Basement").IsActive);
    });
}

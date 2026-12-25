using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Categories and brands.</summary>
public sealed class CategoriesViewModelTests
{
    [Fact]
    public Task Categories_are_added_renamed_moved_and_switched_off() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CategoriesViewModel>();
        await Refused(page, page.AddCategoryCommand); // no name typed
        page.NewCategory = "Mock Sandals";
        await Press(page, page.AddCategoryCommand);
        Assert.Equal("Mock Sandals", page.SelectedCategory!.Item.Name);
        page.CategoryName = "Mock Slippers";
        await Press(page, page.RenameCategoryCommand);
        Assert.Equal("Mock Slippers", page.SelectedCategory!.Item.Name);
        var place = page.Categories.IndexOf(page.SelectedCategory);
        await Press(page, page.MoveCategoryUpCommand);
        Assert.Equal(place - 1, page.Categories.IndexOf(page.SelectedCategory!));
        await Press(page, page.MoveCategoryDownCommand);
        Assert.Equal(place, page.Categories.IndexOf(page.SelectedCategory!));
        await Press(page, page.ToggleKindCommand);
        Assert.True(page.SelectedCategory!.Item.IsAccessory);
        await Press(page, page.ToggleCategoryCommand);
        Assert.False(page.SelectedCategory!.Item.IsActive);
    });

    [Fact]
    public Task Brands_are_added_renamed_and_switched_off() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CategoriesViewModel>();
        page.NewBrand = "Second Brand";
        await Press(page, page.AddBrandCommand);
        page.BrandName = "Third Brand";
        await Press(page, page.RenameBrandCommand);
        Assert.Equal("Third Brand", page.SelectedBrand!.Item.Name);
        Outside.Answer = false;
        await Press(page, page.ToggleBrandCommand);
        Assert.True(page.SelectedBrand!.Item.IsActive);
        Outside.Answer = true;
        await Press(page, page.ToggleBrandCommand);
        Assert.False(page.SelectedBrand!.Item.IsActive);
    });
}

using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Adding and changing an article.</summary>
public sealed class ProductFormViewModelTests
{
    [Fact]
    public Task An_article_is_added_with_sizes_colours_and_a_photo_then_changed() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ProductsViewModel>();
        await Press(page, page.AddArticleCommand);
        var form = page.Form;
        await Refused(form, form.SaveCommand);
        form.ArticleNumber = "1001";
        form.Name = "Mock Sandal";
        form.Category = form.Categories[0];
        form.PurchaseCost = "1200";
        form.RetailPrice = "2,400";
        form.Colours = "Black, Tan";
        form.Sizes = "36-38";
        Outside.File = shop.Picture();
        await Press(form, form.AddPhotosCommand);
        await Press(form, form.RemovePhotoCommand, Assert.Single(form.Photos));
        Assert.Empty(form.Photos);
        await Press(form, form.AddPhotosCommand);
        Outside.File = Path.Combine(shop.Folder, "broken.png");
        File.WriteAllText(Outside.File, "not a picture");
        await Refused(form, form.AddPhotosCommand);
        Assert.Contains("1001", await Refused(form, form.SaveCommand)); // the number is in use
        form.ArticleNumber = "1004";
        await Press(form, form.SaveCommand);
        var saved = await shop.ArticleAsync("1004");
        Assert.Equal((6, 2_400m), (saved.Variants.Count, saved.Variants[0].RetailPrice));
        Assert.True(page.IsDetails);
        Assert.Single(page.Details.Photos);

        await Press(page.Details, page.Details.EditCommand);
        Assert.True(page.IsForm);
        form.Name = "Not kept";
        Outside.Answer = false;
        await Press(form, form.CancelCommand);
        Assert.True(page.IsForm);
        Outside.Answer = true;
        await Press(form, form.CancelCommand);
        Assert.False(page.IsForm);
        Assert.Equal("Mock Sandal", (await shop.ArticleAsync("1004")).Name);
        await Press(page.Details, page.Details.EditCommand);
        form.Name = "Mock Sandal New";
        await Press(form, form.SaveCommand);
        Assert.Equal("Mock Sandal New", (await shop.ArticleAsync("1004")).Name);
    });
}

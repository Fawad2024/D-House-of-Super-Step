using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Offers and coupons.</summary>
public sealed class OffersViewModelTests
{
    [Fact]
    public Task An_offer_is_made_changed_copied_and_switched() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<OffersViewModel>();
        await Press(page, page.NewCommand);
        await Press(page, page.CancelCommand);
        Assert.False(page.IsEditing);
        await Press(page, page.NewCommand);
        await Refused(page, page.SaveCommand);
        (page.Name, page.ValueText) = ("Mock Sale", "10");
        await Press(page, page.SaveCommand);
        Assert.Equal("Mock Sale", page.Details!.Name);
        await Press(page, page.EditCommand);
        page.ValueText = "12";
        await Press(page, page.SaveCommand);
        Assert.Equal(12m, page.Details!.Terms.Value);
        await Press(page, page.CopyCommand);
        page.Name = "Mock Sale Two";
        page.Kind = OffersViewModel.Kinds.First(k => k.Value == PromotionType.Article);
        page.TargetKind = OffersViewModel.TargetKinds.First(k => k.Value == PromotionTargetKind.Article);
        page.FindText = "1001";
        await Task.Delay(500); // the search starts when typing stops
        await Ui.Settle();
        await Press(page, page.AddTargetCommand, page.Found[0]);
        await Press(page, page.RemoveTargetCommand, page.Targets[0]);
        Assert.Empty(page.Targets);
        await Task.Delay(500); // the search starts when typing stops
        await Ui.Settle();
        await Press(page, page.AddTargetCommand, page.Found[0]);
        await Press(page, page.SaveCommand);
        Assert.Equal(2, page.Items.Count);
        await Press(page, page.SwitchCommand);
        Assert.False(page.Details!.IsActive);
    });

    [Fact]
    public Task Coupon_codes_are_added_made_and_switched_off() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<OffersViewModel>();
        await Press(page, page.NewCommand);
        (page.Name, page.ValueText) = ("Mock Coupons", "5");
        page.Kind = OffersViewModel.Kinds.First(k => k.Value == PromotionType.Coupon);
        await Press(page, page.SaveCommand);
        await Refused(page, page.AddCouponCommand);
        page.CouponCode = "mock5";
        await Press(page, page.AddCouponCommand);
        await Refused(page, page.MakeCouponsCommand);
        (page.CouponCount, page.CouponUses) = ("3", "1");
        await Press(page, page.MakeCouponsCommand);
        Assert.Equal(4, page.Coupons.Count);
        await Press(page, page.SwitchCouponCommand, page.Coupons.First(c => c.Item.Code == "MOCK5"));
        Assert.False(page.Coupons.First(c => c.Item.Code == "MOCK5").Item.IsActive);
    });
}

using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Gift cards.</summary>
public sealed class GiftCardsViewModelTests
{
    [Fact]
    public Task A_card_is_sold_topped_up_and_ended() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<GiftCardsViewModel>();
        page.Entry = GiftCardEntry.Sell;
        await Refused(page, page.SaveCommand);
        page.AmountText = "2000";
        page.Option = page.Options.First(o => o.IsCash);
        await Press(page, page.SaveCommand);
        await Press(page, page.ShowCommand);
        page.Selected = Assert.Single(page.Items);
        await Ui.Settle();
        Assert.Equal(2_000m, page.Selected.Item.Balance);

        (page.Entry, page.AmountText) = (GiftCardEntry.TopUp, "500");
        page.Option = page.Options.First(o => o.IsCash);
        await Press(page, page.SaveCommand);
        page.Selected = Assert.Single(page.Items);
        await Ui.Settle();
        Assert.Equal(2_500m, page.Selected.Item.Balance);
        Assert.Equal(2, page.History.Count);

        page.Entry = GiftCardEntry.End;
        await Refused(page, page.SaveCommand); // no reason
        page.Reason = "Holder wants the money";
        page.PayBackOption = page.PayBackOptions.First(o => o.CashSource is null);
        page.Reference = "MOCK-6";
        await Press(page, page.SaveCommand);
        page.Search = "";
        await Press(page, page.ShowCommand);
        Assert.True(page.Items.Count == 0 || page.Items[0].Item.Balance == 0m);
    });
}

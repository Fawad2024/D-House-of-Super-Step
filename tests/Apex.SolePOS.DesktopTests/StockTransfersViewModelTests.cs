using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Stock transfers between two locations.</summary>
public sealed class StockTransfersViewModelTests
{
    private static async Task<StockTransfersViewModel> Create(Shop shop, int pieces)
    {
        var page = await shop.OpenAsync<StockTransfersViewModel>();
        page.From = page.FromLocations.First(l => l.IsDefault);
        await Ui.Settle();
        page.To = page.ToLocations.First(l => l.Name == "Store Room");
        await PickAsync(page.Entry, "1001", pieces);
        await Press(page, page.CreateCommand);
        page.Selected = page.Transfers[0];
        await Ui.Settle();
        return page;
    }

    private static async Task Select(StockTransfersViewModel page)
    {
        page.Filter = page.Filters.First(f => f.Value == TransferListFilter.All);
        await Press(page, page.ReloadListCommand);
        page.Selected = page.Transfers[0];
        await Ui.Settle();
    }

    [Fact]
    public Task Stock_leaves_one_location_and_arrives_at_the_other() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<StockTransfersViewModel>();
        await Refused(page, page.CreateCommand); // only one location yet
        await shop.Get<IWarehouseService>().CreateAsync("Store Room");
        page = await shop.OpenAsync<StockTransfersViewModel>();
        await PickAsync(page.Entry, "1001", 1);
        await Press(page, page.ClearListCommand);
        Assert.False(page.Entry.HasLines);

        Outside.Answer = false; // "Approve the transfer now?" - later
        page = await Create(shop, 3);
        Outside.Answer = true;
        await Press(page, page.ApproveCommand);
        await Select(page);
        await Press(page, page.DispatchCommand);
        await Select(page);
        page.SelectedLines[0].Arrived = "9";
        await Refused(page, page.ReceiveCommand);
        page.SelectedLines[0].Arrived = "2";
        await Press(page, page.ReceiveCommand);
        await Select(page);
        Assert.True(page.CanCompleteSelected);
        await Press(page, page.CompleteCommand);
        var room = (await shop.Get<IWarehouseService>().GetAllAsync()).First(w => w.Name == "Store Room");
        Assert.Equal(2, room.Pieces);
    });

    [Fact]
    public Task A_transfer_is_cancelled_before_it_leaves() => Shop.Run(async shop =>
    {
        await shop.Get<IWarehouseService>().CreateAsync("Store Room");
        var before = await shop.StockAsync("1001");
        var page = await Create(shop, 2); // approved at once
        await Select(page);
        await Press(page, page.CancelTransferCommand);
        Assert.Equal(before, await shop.StockAsync("1001"));
    });
}

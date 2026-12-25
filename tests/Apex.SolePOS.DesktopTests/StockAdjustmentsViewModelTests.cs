using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Domain.Identity;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Stock adjustments and the list on which articles are entered.</summary>
public sealed class StockAdjustmentsViewModelTests
{
    [Fact]
    public Task Pieces_are_listed_and_posted() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<StockAdjustmentsViewModel>();
        Assert.Contains("at least one size", await Refused(page, page.SubmitCommand));
        page.ErrorMessage = null;
        await PickAsync(page.Entry, "1001", 2);
        await Press(page, page.Entry.RemoveLineCommand, page.Entry.Lines[0]);
        Assert.False(page.Entry.HasLines);
        await PickAsync(page.Entry, "1001", 2);
        await Press(page, page.ClearListCommand);
        Assert.False(page.Entry.HasLines);

        var before = await shop.StockAsync("1001");
        page.Reason = page.Reasons.First(r => r.Value == Domain.Inventory.AdjustmentReason.Lost);
        await PickAsync(page.Entry, "1001", 2);
        page.Notes = "Not found on the shelf";
        await Press(page, page.SubmitCommand);
        Assert.Contains("posted", page.StatusMessage);
        Assert.Equal(before - 2, await shop.StockAsync("1001"));
        await Press(page, page.ReloadListCommand);
        Assert.NotEmpty(page.Adjustments);
    });

    [Fact]
    public Task A_request_is_approved_or_rejected() => Shop.Run(async shop =>
    {
        var before = await shop.StockAsync("1002");
        await shop.LetCashierAsync(Permissions.InventoryAdjustStock);
        await shop.SignInAsync(Cashier);
        var asks = await shop.OpenAsync<StockAdjustmentsViewModel>();
        for (var i = 0; i < 2; i++)
        {
            asks.Reason = asks.Reasons.First(r => r.Value == Domain.Inventory.AdjustmentReason.Lost);
            asks.Notes = "Missing";
            await PickAsync(asks.Entry, "1002", 1);
            await Press(asks, asks.SubmitCommand);
            Assert.Contains("Sent for approval", asks.StatusMessage);
        }

        Assert.Equal(before, await shop.StockAsync("1002"));
        await shop.SignInAsync(Manager);
        var page = await shop.OpenAsync<StockAdjustmentsViewModel>();
        page.Filter = page.Filters.First(f => f.Value == AdjustmentListFilter.AwaitingApproval);
        await Press(page, page.ReloadListCommand);
        Assert.Equal(2, page.Adjustments.Count);
        page.Selected = page.Adjustments[0];
        await Press(page, page.ApproveCommand);
        Assert.Equal(before - 1, await shop.StockAsync("1002"));
        page.Selected = Assert.Single(page.Adjustments);
        Assert.Contains("why", await Refused(page, page.RejectCommand));
        page.RejectionReason = "Found again";
        await Press(page, page.RejectCommand);
        Assert.Equal(before - 1, await shop.StockAsync("1002"));
    });
}

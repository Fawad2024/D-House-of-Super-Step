using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The staff list.</summary>
public sealed class StaffViewModelTests
{
    [Fact]
    public Task An_employee_is_registered_changed_leaves_and_returns() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<StaffViewModel>();
        await Press(page, page.NewCommand);
        await Refused(page, page.SaveCommand);
        page.FullName = "Mock Helper";
        Outside.Answer = false;
        await Press(page, page.CancelCommand);
        Assert.True(page.IsEditing);
        Outside.Answer = true;
        await Press(page, page.CancelCommand);
        Assert.False(page.IsEditing);
        await Press(page, page.NewCommand);
        (page.FullName, page.Designation, page.JoinedOn, page.SalaryText) = ("Mock Helper", "Helper", shop.Today.AddDays(-20), "a lot");
        await Refused(page, page.SaveCommand);
        page.SalaryText = "25000";
        await Press(page, page.SaveCommand);
        Assert.Equal("Mock Helper", page.Selected!.Item.FullName);
        await Press(page, page.EditCommand);
        page.Designation = "Storekeeper";
        await Press(page, page.SaveCommand);
        Assert.Equal("Storekeeper", page.Selected!.Item.Designation);

        await Press(page, page.AskLeaveCommand);
        await Press(page, page.CancelLeaveCommand);
        Assert.False(page.IsLeaving);
        await Press(page, page.AskLeaveCommand);
        await Press(page, page.LeaveCommand);
        page.ShowsLeft = true;
        await Ui.Settle();
        page.Selected = page.Items.First(i => i.Item.FullName == "Mock Helper");
        await Ui.Settle();
        Assert.True(page.HasLeftNow);
        await Press(page, page.ReturnCommand);
        Assert.False(page.HasLeftNow);
    });
}

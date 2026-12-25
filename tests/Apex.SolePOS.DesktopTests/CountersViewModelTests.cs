using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Counters and computers.</summary>
public sealed class CountersViewModelTests
{
    [Fact]
    public Task Counters_are_added_renamed_switched_and_given_a_computer() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<CountersViewModel>();
        page.NewCounterName = "Counter Two";
        await Press(page, page.AddCounterCommand);
        page.SelectedCounter = page.Counters.First(c => c.Name == "Counter Two");
        page.RenameText = "Ladies Counter";
        await Press(page, page.RenameCounterCommand);
        page.SelectedCounter = page.Counters.First(c => c.Name == "Ladies Counter");
        await Press(page, page.SwitchCounterCommand);
        Assert.False(page.Counters.First(c => c.Name == "Ladies Counter").Item.IsActive);
        page.SelectedCounter = page.Counters.First(c => c.Name == "Ladies Counter");
        await Press(page, page.SwitchCounterCommand);
        Assert.True(page.Counters.First(c => c.Name == "Ladies Counter").Item.IsActive);

        await shop.CloseShiftAsync();
        await page.LoadAsync();
        page.SelectedCounter = page.Counters.First(c => c.Name == "Ladies Counter");
        await Press(page, page.RegisterThisComputerCommand);
        Assert.Contains("Ladies Counter", page.StatusMessage);
        page.SelectedComputer = page.Computers[0];
        page.CounterForComputer = page.CounterChoices.First(c => c.Name != "Ladies Counter" && c.Item.Id != Guid.Empty);
        await Press(page, page.AssignComputerCommand);
        page.SelectedComputer = page.Computers[0];
        await page.SwitchComputerCommand.ExecuteAsync(null);
        await shop.SignInAsync(Owner); // switching off a computer signs out everyone on it, but never locks the owner out
        page = await shop.OpenAsync<CountersViewModel>();
        Assert.False(page.Computers[0].Item.IsActive);
        page.SelectedComputer = page.Computers[0];
        await Press(page, page.SwitchComputerCommand);
        Assert.True(page.Computers[0].Item.IsActive);
    });
}

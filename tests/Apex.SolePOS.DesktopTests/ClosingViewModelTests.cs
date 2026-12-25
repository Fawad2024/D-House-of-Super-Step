using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Checking the books, closing months and years.</summary>
public sealed class ClosingViewModelTests
{
    [Fact]
    public Task Months_are_closed_and_opened_again_and_a_year_is_closed() => Shop.Run(async shop =>
    {
        shop.Clock.Now = shop.Clock.Now.AddYears(1);
        await shop.SignInAsync(Owner);
        await shop.CloseShiftAsync();
        var page = await shop.OpenTabAsync<ClosingViewModel>();
        await Press(page, page.CheckCommand);
        Assert.NotEmpty(page.Checks);
        Assert.Null(page.ProblemText);
        page.Year = page.Years.OrderBy(y => y.Name).First();
        await Ui.Settle();
        page.Month = page.Months[0];
        Assert.True(page.CanCloseMonth);
        Outside.Answer = false;
        await Press(page, page.CloseMonthCommand);
        page.Month = page.Months[0];
        Assert.False(page.CanReopenMonth);
        Outside.Answer = true;
        await Press(page, page.CloseMonthCommand);
        page.Month = page.Months[0];
        Assert.True(page.CanReopenMonth);
        Assert.Contains("why", await Refused(page, page.ReopenMonthCommand));
        page.ReopenReason = "A bill was forgotten";
        await Press(page, page.ReopenMonthCommand);
        page.Month = page.Months[0];
        Assert.False(page.CanReopenMonth);
        page.Month = page.Months[^1];
        await Press(page, page.CloseMonthCommand);
        page.Year = page.Years.OrderBy(y => y.Name).First();
        await Ui.Settle();
        Assert.True(page.CanCloseYear);
        await Press(page, page.CloseYearCommand);
        page.Year = page.Years.OrderBy(y => y.Name).First();
        await Ui.Settle();
        Assert.False(page.CanCloseYear);
    });
}

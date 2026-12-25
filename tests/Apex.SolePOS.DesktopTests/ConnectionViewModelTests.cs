using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Working alone or with the shop server.</summary>
public sealed class ConnectionViewModelTests
{
    [Fact]
    public Task An_unreachable_server_is_never_saved() => Shop.Run(async shop =>
    {
        var page = shop.Get<ConnectionViewModel>();
        List<string> asked = [];
        page.RetryRequested += (_, _) => asked.Add("retry");
        page.BackRequested += (_, _) => asked.Add("back");
        page.Saved += (_, _) => asked.Add("saved");
        page.UseServer = true;
        page.ServerAddress = "";
        await Refused(page, page.TestConnectionCommand);
        page.ServerAddress = "http://127.0.0.1:9"; // nothing listens there
        await Refused(page, page.TestConnectionCommand);
        await Refused(page, page.SaveCommand);
        await Press(page, page.RetryCommand);
        await Press(page, page.BackCommand);
        Assert.Equal(["retry", "back"], asked);
        page.UseServer = false;
        page.ErrorMessage = null;
        await Press(page, page.SaveCommand);
        Assert.Equal("saved", asked[^1]);
    });
}

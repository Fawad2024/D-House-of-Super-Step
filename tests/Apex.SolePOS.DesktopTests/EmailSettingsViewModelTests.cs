using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The mail account for receipts.</summary>
public sealed class EmailSettingsViewModelTests
{
    [Fact]
    public Task The_mail_account_is_saved_and_removed() => Shop.Run(async shop =>
    {
        var page = shop.Get<EmailSettingsViewModel>();
        await page.LoadAsync();
        Assert.False(page.IsConfigured);
        Assert.Contains("mail server", await Refused(page, page.SaveCommand));
        (page.Server, page.Port, page.User, page.From, page.Password) = ("mail.example.com", "587", "shop", "shop@example.com", Shop.Password);
        await Press(page, page.SaveCommand);
        Assert.True(page.IsConfigured);
        Assert.Empty(page.Password); // never shown again
        Outside.Answer = false;
        await Press(page, page.RemoveCommand);
        Assert.True(page.IsConfigured);
        Outside.Answer = true;
        await Press(page, page.RemoveCommand);
        Assert.False(page.IsConfigured);
    });
}

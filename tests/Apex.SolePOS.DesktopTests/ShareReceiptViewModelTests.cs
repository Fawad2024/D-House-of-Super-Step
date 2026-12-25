using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Giving the customer the receipt by PDF, WhatsApp or e-mail (nothing really leaves the computer).</summary>
public sealed class ShareReceiptViewModelTests
{
    [Fact]
    public Task A_receipt_is_saved_and_shared_only_when_the_customer_asked() => Shop.Run(async shop =>
    {
        await shop.UseMockMailAsync();
        var sale = await shop.SellAsync("1001");
        var share = shop.Get<ShareReceiptViewModel>();
        await share.OpenAsync(sale.SaleId);
        Outside.File = Path.Combine(shop.Folder, "receipt.pdf");
        await Press(share, share.SavePdfCommand);
        Assert.StartsWith("%PDF", File.ReadAllText(Outside.File));
        await Press(share, share.ShowFileCommand);
        Assert.Contains("receipt.pdf", Outside.Started[^1].Arguments + string.Join(' ', Outside.Started[^1].ArgumentList));

        Assert.False(share.OpenWhatsAppCommand.CanExecute(null));
        Assert.False(share.SendEmailCommand.CanExecute(null));
        share.CustomerAsked = true;
        share.Number = "03000000001";
        await Press(share, share.OpenWhatsAppCommand);
        Assert.StartsWith("https://wa.me/", Outside.Started[^1].FileName);
        share.Email = "customer@example.com";
        await Press(share, share.SendEmailCommand);
        Assert.Single(shop.Mail.Sent);
        await Press(share, share.CloseCommand);
        Assert.False(share.IsOpen);
    });
}

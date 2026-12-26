using System.Windows.Media.Imaging;
using System.Windows.Media;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Application.Localization;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Settings.</summary>
public sealed class SettingsViewModelTests
{
    [Theory]
    [InlineData(20, 255)] // dark logo: white behind it
    [InlineData(250, 0)] // white logo: black behind it
    public Task A_transparent_logo_of_any_shop_can_be_seen(byte ink, byte expected) => Shop.Run(shop =>
    {
        byte[] pixels = [0, 0, 0, 0, ink, ink, ink, 255];
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8)));
        using var file = new MemoryStream();
        encoder.Save(file);

        var shown = (BitmapSource)LogoResources.TryLoad(file.ToArray())!;
        new FormatConvertedBitmap(shown, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, 8, 0);
        Assert.Equal([expected, expected, expected, 255, ink, ink, ink, 255], pixels);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Business_details_and_the_logo_are_changed() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<SettingsViewModel>();
        page.Phone = "0810000001";
        await Press(page, page.DiscardChangesCommand);
        Assert.NotEqual("0810000001", page.Phone);
        page.BusinessName = "";
        await PressRaw(page.SaveProfileCommand);
        Assert.True(page.HasErrors);
        (page.BusinessName, page.Phone) = ("Mock Shoe Shop Two", "0810000001");
        await Press(page, page.SaveProfileCommand);
        Assert.False(page.HasUnsavedDetails);
        Assert.Equal("Mock Shoe Shop Two", (await shop.OpenAsync<SettingsViewModel>()).BusinessName);

        await Press(page, page.ChooseLogoCommand); // cancelled
        Outside.File = Path.Combine(shop.Folder, "logo.png");
        File.WriteAllText(Outside.File, "not a picture");
        Assert.Contains("not a PNG or JPEG", await Refused(page, page.ChooseLogoCommand));
        Outside.File = shop.Picture("logo2.png");
        await Press(page, page.ChooseLogoCommand);
        Assert.True(page.HasCustomLogo);
        await Press(page, page.UseOfficialLogoCommand);
        Assert.False(page.HasCustomLogo);
        await Press(page, page.OpenDataFolderCommand);
        Assert.Single(Outside.Started);
    });

    [Fact]
    public Task The_rules_of_the_shop_are_saved() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<SettingsViewModel>();
        page.AutoLockMinutesText = "soon";
        await Refused(page, page.SaveSecurityCommand);
        (page.AutoLockMinutesText, page.SessionHoursText) = ("15", "10");
        await Press(page, page.SaveSecurityCommand);
        page.MaxDiscountText = "much";
        await Refused(page, page.SaveTillCommand);
        page.MaxDiscountText = "12";
        await Press(page, page.SaveTillCommand);
        page.FontSizeText = "big";
        await Refused(page, page.SaveReceiptsCommand);
        page.FontSizeText = "10";
        await Press(page, page.SaveReceiptsCommand);
        page.ReturnDaysText = "a week";
        await Refused(page, page.SaveReturnsCommand);
        (page.ReturnDaysText, page.ExchangeDaysText) = ("7", "14");
        await Press(page, page.SaveReturnsCommand);
        page.DifferenceLimitText = "a little";
        await Refused(page, page.SaveCashCommand);
        page.DifferenceLimitText = "100";
        await Press(page, page.SaveCashCommand);
        page.VoucherLimitText = "a lot";
        await Refused(page, page.SaveExpensesCommand);
        page.VoucherLimitText = "2000";
        await Press(page, page.SaveExpensesCommand);
        await Press(page, page.SetPinSignInCommand, true);
        Assert.False(page.HasUnsavedSecurity || page.HasUnsavedTill || page.HasUnsavedReceipts || page.HasUnsavedReturns || page.HasUnsavedCash || page.HasUnsavedExpenses);

        var settings = shop.Get<ISystemSettingsService>();
        Assert.Equal(12m, (await settings.GetSalesAsync()).MaxDiscountPercent);
        Assert.Equal((7, 14), ((await settings.GetReturnPolicyAsync()).ReturnDays, (await settings.GetReturnPolicyAsync()).ExchangeDays));
        page.Language = page.Languages.First(l => l.Value == AppLanguage.Urdu);
        await Press(page, page.SaveLanguageCommand);
        page.Language = page.Languages.First(l => l.Value == AppLanguage.English);
        await Press(page, page.SaveLanguageCommand);
    });

    [Fact]
    public Task Devices_are_saved_and_a_missing_one_is_explained() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<SettingsViewModel>();
        page.UseReceiptPrinter = page.UseLabelPrinter = page.CashDrawer = page.CustomerDisplayOn = true;
        page.SelectedReceiptPrinter = page.Printers[0]; // none
        await Refused(page, page.SaveHardwareCommand);
        page.Printers.Add(new Choice<string?>("Mock printer that is not there", "Mock printer"));
        page.SelectedReceiptPrinter = page.SelectedLabelPrinter = page.Printers[^1];
        page.UseReceiptPrinter = page.UseLabelPrinter = page.CashDrawer = true;
        foreach (var button in new CommunityToolkit.Mvvm.Input.IRelayCommand[] { page.PrintReceiptTestCommand, page.PrintEscPosTestCommand, page.PrintLabelTestCommand, page.OpenDrawerTestCommand })
        {
            Assert.Contains("Mock printer that is not there", await Refused(page, button));
        }

        await Press(page, page.TestCustomerDisplayCommand);
        Assert.NotNull(page.DisplayTestResult);
        page.CustomerDisplayOn = false;
        await Press(page, page.SaveHardwareCommand);
        Assert.Equal("Mock printer that is not there", (await shop.Get<ISystemSettingsService>().GetHardwareAsync()).ReceiptPrinter);
    });

    private static async Task PressRaw(CommunityToolkit.Mvvm.Input.IAsyncRelayCommand button)
    {
        await button.ExecuteAsync(null);
        await Ui.Settle();
    }
}

using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>My account: password, PIN and recovery key.</summary>
public sealed class ChangePasswordViewModelTests
{
    [Fact]
    public Task Password_pin_and_recovery_key_are_changed() => Shop.Run(async shop =>
    {
        await shop.Get<Application.Services.ISystemSettingsService>().SetPinSignInEnabledAsync(true);
        var page = await shop.OpenAsync<ChangePasswordViewModel>();
        (page.PinCurrentPassword, page.NewPin, page.ConfirmPin) = (Shop.Password, "482615", "482615");
        Assert.Contains("must always sign in with their password", await Refused(page, page.SetPinCommand)); // never for the owner
        await shop.SignInAsync(Cashier);
        page = await shop.OpenAsync<ChangePasswordViewModel>();
        (page.PinCurrentPassword, page.NewPin, page.ConfirmPin) = (Shop.Password, "482615", "482616");
        await Refused(page, page.SetPinCommand);
        (page.PinCurrentPassword, page.NewPin, page.ConfirmPin) = (Shop.Password, "482615", "482615");
        await Press(page, page.SetPinCommand);
        Assert.True(page.HasPin);
        await Press(page, page.RemovePinCommand);
        Assert.False(page.HasPin);

        await shop.SignInAsync(Owner);
        page = await shop.OpenAsync<ChangePasswordViewModel>();
        page.KeyCurrentPassword = "wrong-password";
        await Refused(page, page.CreateRecoveryKeyCommand);
        page.KeyCurrentPassword = Shop.Password;
        await Press(page, page.CreateRecoveryKeyCommand);
        Assert.NotNull(page.NewRecoveryKey);

        const string changed = "Changed-Mock-8642";
        (page.CurrentPassword, page.NewPassword, page.ConfirmPassword) = ("wrong-password", changed, changed);
        await Refused(page, page.ChangeCommand);
        (page.CurrentPassword, page.NewPassword, page.ConfirmPassword) = (Shop.Password, changed, changed);
        await Press(page, page.ChangeCommand);
        await shop.SignInAsync(Owner, changed);
    });
}

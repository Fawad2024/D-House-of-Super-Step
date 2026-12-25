using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The sign-in window.</summary>
public sealed class LoginViewModelTests
{
    private static async Task<LoginViewModel> Open(Shop shop)
    {
        shop.Get<CurrentSession>().SignOut();
        var login = shop.Get<LoginViewModel>();
        await login.LoadAsync();
        return login;
    }

    [Fact]
    public Task Signing_in_with_the_password() => Shop.Run(async shop =>
    {
        var login = await Open(shop);
        var signedIn = false;
        login.LoggedIn += (_, _) => signedIn = true;
        (login.Username, login.Password) = (Cashier, "wrong-password");
        Assert.Contains("incorrect", await Refused(login, login.SignInCommand));
        Assert.Empty(login.Password);
        await Press(login, login.ToggleShowPasswordCommand);
        Assert.True(login.ShowPassword);
        login.Password = Shop.Password;
        await Press(login, login.SignInCommand);
        Assert.True(signedIn);
        Assert.Equal(Cashier, shop.Get<CurrentSession>().CurrentUser!.Username);
        var asked = false;
        login.ConnectionRequested += (_, _) => asked = true;
        await Press(login, login.OpenConnectionCommand);
        Assert.True(asked);
    });

    [Fact]
    public Task Signing_in_with_a_pin() => Shop.Run(async shop =>
    {
        await shop.Get<Application.Services.ISystemSettingsService>().SetPinSignInEnabledAsync(true);
        await shop.SignInAsync(Cashier);
        await shop.Get<Application.Services.IAuthenticationService>().SetPinAsync(Shop.Password, "482615", "482615");
        var login = await Open(shop);
        await Press(login, login.UsePinCommand);
        await Press(login, login.UsePasswordCommand);
        await Press(login, login.UsePinCommand);
        (login.Username, login.Pin) = (Cashier, "482615");
        await Press(login, login.SignInCommand);
        Assert.Equal(Cashier, shop.Get<CurrentSession>().CurrentUser!.Username);
    });

    [Fact]
    public Task A_manager_unlocks_a_locked_account() => Shop.Run(async shop =>
    {
        var login = await Open(shop);
        for (var i = 0; i < 20 && !login.ShowManagerUnlockLink; i++)
        {
            (login.Username, login.Password) = (Cashier, "wrong-password");
            await Refused(login, login.SignInCommand);
        }

        Assert.True(login.ShowManagerUnlockLink);
        await Press(login, login.AskManagerToUnlockCommand);
        Assert.Contains("Enter the locked username", await Refused(login, login.UnlockWithManagerCommand));
        (login.ManagerUsername, login.ManagerPassword) = (Manager, Shop.Password);
        await Press(login, login.UnlockWithManagerCommand);
        login.Password = Shop.Password;
        await Press(login, login.SignInCommand);
        Assert.NotNull(shop.Get<CurrentSession>().CurrentUser);
    });

    [Fact]
    public Task The_owner_gets_back_in_with_the_recovery_key() => Shop.Run(async shop =>
    {
        var key = await shop.Get<Application.Services.IAuthenticationService>().CreateRecoveryKeyAsync(Shop.Password);
        var login = await Open(shop);
        login.Username = Owner;
        await Press(login, login.ForgotPasswordCommand);
        await Press(login, login.BackToSignInCommand);
        await Press(login, login.ForgotPasswordCommand);
        login.RecoveryKeyInput = key;
        (login.NewPassword, login.ConfirmNewPassword) = ("New-Owner-9753", "New-Owner-9753");
        await Press(login, login.RecoverCommand);
        Assert.NotNull(login.NewRecoveryKey);
        Assert.False(login.FinishRecoveryCommand.CanExecute(null)); // first write the new key down
        login.NewKeyConfirmed = true;
        await Press(login, login.FinishRecoveryCommand);
        login.Password = "New-Owner-9753";
        await Press(login, login.SignInCommand);
        Assert.Equal(Owner, shop.Get<CurrentSession>().CurrentUser!.Username);
    });
}

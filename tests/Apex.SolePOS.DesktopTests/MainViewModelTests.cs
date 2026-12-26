using System.Security.Cryptography;
using Apex.SolePOS.Application.Updates;
using Microsoft.Extensions.DependencyInjection;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.Messaging;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The main window: menu, screen lock, theme, simple and advanced view, sign-out.</summary>
public sealed class MainViewModelTests
{
    private static async Task<MainViewModel> Open(Shop shop)
    {
        var main = shop.Get<MainViewModel>();
        await main.InitializeAsync();
        await Ui.Settle();
        Assert.Null(main.ErrorMessage);
        return main;
    }

    [Fact]
    public Task Every_module_opens_from_the_menu_and_by_its_number() => Shop.Run(async shop =>
    {
        var main = await Open(shop);
        await Press(main, main.ToggleModeCommand);
        await Press(main, main.ToggleModeCommand);
        if (main.Mode != NavigationMode.Advanced)
        {
            await Press(main, main.ToggleModeCommand);
        }

        foreach (var item in main.NavItems.Where(i => i.IsAvailable).ToList())
        {
            await Press(main, main.OpenModuleCommand, item.Key);
            Assert.Same(item, main.SelectedNavItem);
            Assert.True(main.CurrentPage!.ErrorMessage is null, $"{item.Title}: {main.CurrentPage.ErrorMessage}");
        }

        var second = main.NavItems.First(i => i.Number == 2);
        await Press(main, main.OpenByNumberCommand, "2");
        Assert.Same(second, main.SelectedNavItem);
        await Press(main, main.RefreshPageCommand);
        await Press(main, main.FindArticleCommand);
        Assert.IsType<ProductsViewModel>(main.CurrentPage);
        await Press(main, main.OpenHelpCommand);
        var help = Assert.IsType<HelpViewModel>(main.CurrentPage);
        await Press(main, main.OpenLicenseCommand);
        Assert.Equal(HelpViewModel.LicenseTab, help.SelectedTab);
        await Press(main, main.OpenUpdatesCommand);
        Assert.Equal(HelpViewModel.UpdatesTab, help.SelectedTab);
        await Press(main, main.OpenChangePasswordCommand);
        Assert.IsType<ChangePasswordViewModel>(main.CurrentPage);
    });

    [Fact]
    public Task The_screen_locks_and_opens_only_with_the_password() => Shop.Run(async shop =>
    {
        var main = await Open(shop);
        await Press(main, main.LockScreenCommand);
        Assert.True(main.IsLocked);
        await Press(main, main.UnlockCommand);
        Assert.Equal("Enter your password.", main.UnlockError);
        main.UnlockSecret = "wrong-password";
        await Press(main, main.UnlockCommand);
        Assert.True(main.IsLocked);
        await Press(main, main.ToggleUnlockMethodCommand);
        Assert.False(main.UnlockWithPin); // this user has no PIN
        main.UnlockSecret = Shop.Password;
        await Press(main, main.UnlockCommand);
        Assert.False(main.IsLocked);

        await Press(main, main.LockScreenCommand);
        Outside.Answer = false;
        await Press(main, main.SignOutFromLockCommand);
        Assert.True(main.IsLocked);
        Outside.Answer = true;
        await Press(main, main.SignOutFromLockCommand);
        Assert.Null(shop.Get<Application.Security.CurrentSession>().CurrentUser);
    });

    [Fact]
    public Task Theme_update_notice_and_sign_out_work() => Shop.Run(async shop =>
    {
        var main = await Open(shop);
        var dark = main.IsDarkTheme;
        await Press(main, main.ToggleThemeCommand);
        Assert.NotEqual(dark, main.IsDarkTheme);
        await Press(main, main.ToggleThemeCommand);
        Assert.Equal(dark, main.IsDarkTheme);
        main.UpdateBanner = "A new version is ready";
        await Press(main, main.DismissUpdateBannerCommand);
        Assert.Null(main.UpdateBanner);
        var signedOut = false;
        main.LoggedOut += (_, _) => signedOut = true;
        await Press(main, main.LogoutCommand);
        Assert.True(signedOut);
    });

    [Fact]
    public Task A_cashier_cannot_open_the_owners_pages() => Shop.Run(async shop =>
    {
        var main = await Open(shop);
        Assert.DoesNotContain(main.NavItems, i => i.Key is ModuleKeys.Settings or ModuleKeys.Users or ModuleKeys.Accounts or ModuleKeys.Purchases);
        foreach (var key in new[] { ModuleKeys.Settings, ModuleKeys.Users, ModuleKeys.Accounts, ModuleKeys.Purchases, ModuleKeys.Backup })
        {
            Assert.Contains("role does not include", await Refused(main, main.OpenModuleCommand, key));
        }
    }, Cashier);

    [Fact]
    public async Task Update_now_installs_the_version_that_was_downloaded_by_itself()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var folder = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "update-" + Guid.NewGuid().ToString("N"));
        await Shop.Run(async shop =>
        {
            var main = shop.Get<MainViewModel>();
            await main.InitializeAsync();
            Assert.Null(main.UpdateBanner);
            Assert.False(main.UpdateNowCommand.CanExecute(null));

            shop.Updates.Setup = RandomNumberGenerator.GetBytes(5_000);
            shop.Updates.Manifest = await UpdatesViewModelTests.SignAsync(shop, key);
            await shop.Get<UpdateCheckScheduler>().RunAsync();
            await Ui.Settle();
            Assert.Contains("2.0.0 of the program is ready", main.UpdateBanner);
            Assert.True(main.IsUpdateReady);
            Assert.Empty(shop.Updates.Launched); // never by itself

            Outside.Answer = false; // "Later"
            await Press(main, main.UpdateNowCommand);
            var page = Assert.IsType<HelpViewModel>(main.CurrentPage).Updates!;
            Assert.Equal(["Mock improvement"], page.ReleaseNotes);
            Assert.Empty(shop.Updates.Launched);

            Outside.Answer = true;
            await Press(main, main.UpdateNowCommand);
            Assert.Single(shop.Updates.Launched);
            Assert.True(Outside.Closed);
        }, configure: services =>
        {
            services.AddSingleton(new UpdateVerifier(new Dictionary<string, string> { ["mock-key"] = key.ExportSubjectPublicKeyInfoPem() }));
            services.AddSingleton(new UpdateEnvironment("mock", "1.0.0", "https://updates.example.com/update.json", folder, AutomaticByDefault: true));
        });
    }
}

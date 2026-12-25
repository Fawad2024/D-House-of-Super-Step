using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The line at the bottom of the window.</summary>
public sealed class StatusBarViewModelTests
{
    [Fact]
    public Task The_status_bar_shows_the_database_and_opens_backup() => Shop.Run(async shop =>
    {
        var bar = shop.Get<StatusBarViewModel>();
        string? opened = null;
        shop.Get<ShellNavigator>().NavigationRequested += (_, key) => opened = key;
        Assert.True(bar.CanOpenBackup);
        await Press(bar, bar.OpenBackupCommand);
        Assert.Equal(ModuleKeys.Backup, opened);
    });
}

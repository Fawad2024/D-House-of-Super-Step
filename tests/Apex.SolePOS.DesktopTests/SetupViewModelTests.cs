using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The first-run setup.</summary>
public sealed class SetupViewModelTests
{
    [Fact]
    public Task A_new_shop_is_set_up_step_by_step() => Shop.RunEmpty(async shop =>
    {
        var setup = shop.Get<SetupViewModel>();
        await Press(setup, setup.NextCommand);
        await Press(setup, setup.NextCommand);
        Assert.True(setup.IsBusinessStep);
        Assert.Equal(("", "", "INV-"), (setup.BusinessName, setup.Address, setup.InvoicePrefix)); // no shop is filled in
        await Refused(setup, setup.NextCommand);
        setup.BusinessName = "Second Mock Shop";
        setup.Address = "Mock Street 2, Quetta";

        Outside.File = Path.Combine(shop.Folder, "text.png");
        File.WriteAllText(Outside.File, "not a picture");
        Assert.Contains("not a PNG or JPEG", await Refused(setup, setup.ChooseLogoCommand));
        Outside.File = shop.Picture();
        await Press(setup, setup.ChooseLogoCommand);
        Assert.True(setup.HasCustomLogo);
        await Press(setup, setup.UseOfficialLogoCommand);
        Assert.False(setup.HasCustomLogo);
        await Press(setup, setup.NextCommand);

        Assert.True(setup.IsAdministratorStep);
        setup.OwnerName = "Second Owner";
        setup.AdminUsername = "owner2";
        (setup.Password, setup.ConfirmPassword) = (Shop.Password, "something else");
        await Refused(setup, setup.NextCommand);
        setup.ConfirmPassword = Shop.Password;
        await Press(setup, setup.NextCommand);
        Assert.True(setup.IsOpeningStep);
        setup.OpeningCash = "25000";
        await Press(setup, setup.NextCommand);

        Assert.True(setup.IsHardwareStep);
        Assert.False(setup.PrintReceiptTestCommand.CanExecute(null)); // no printer chosen
        var missing = new Choice<string?>("Mock printer that does not exist", "Mock printer");
        setup.SelectedReceiptPrinter = setup.SelectedLabelPrinter = missing;
        setup.CashDrawer = true;
        Assert.Contains("not installed", await Refused(setup, setup.PrintReceiptTestCommand));
        Assert.Contains("not installed", await Refused(setup, setup.PrintLabelTestCommand));
        Assert.Contains("Mock printer", await Refused(setup, setup.OpenDrawerTestCommand));
        Assert.Empty(Outside.Printed);
        await Press(setup, setup.BackCommand);
        Assert.True(setup.IsOpeningStep);
        await Press(setup, setup.NextCommand);
        await Press(setup, setup.NextCommand);

        Assert.True(setup.IsBackupStep);
        Outside.File = Path.Combine(shop.Folder, "Backups 2");
        Directory.CreateDirectory(Outside.File);
        await Press(setup, setup.BrowseBackupFolderCommand);
        Assert.Equal(Outside.File, setup.BackupFolder);
        await Press(setup, setup.NextCommand);
        await Press(setup, setup.GoToStepCommand, "2");
        Assert.True(setup.IsBusinessStep);
        while (!setup.IsFinishStep)
        {
            await Press(setup, setup.NextCommand);
        }

        var completed = false;
        setup.Completed += (_, _) => completed = true;
        await Press(setup, setup.NextCommand);
        Assert.True(setup.IsSaved);
        Assert.NotNull(setup.RecoveryKey);
        Assert.False(setup.NextCommand.CanExecute(null)); // first write the recovery key down
        setup.RecoveryKeyConfirmed = true;
        await Press(setup, setup.NextCommand);
        Assert.True(completed);
        await shop.SignInAsync("owner2");
        Assert.Equal("Second Mock Shop", (await shop.Get<IBusinessProfileService>().GetAsync())!.BusinessName);
    });

    [Fact]
    public Task Setup_can_connect_to_a_shop_server_instead() => Shop.RunEmpty(async shop =>
    {
        var setup = shop.Get<SetupViewModel>();
        var asked = false;
        setup.ConnectionRequested += (_, _) => asked = true;
        await Press(setup, setup.OpenConnectionCommand);
        Assert.True(asked);
    });
}

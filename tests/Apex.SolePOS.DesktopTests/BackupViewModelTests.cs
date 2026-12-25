using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Backup and restore, with files in the test's own folder.</summary>
public sealed class BackupViewModelTests
{
    [Fact]
    public Task A_backup_is_made_checked_and_restored() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<BackupViewModel>();
        await Press(page, page.UseDefaultFolderCommand);
        Assert.StartsWith(shop.Folder, page.BackupFolder);
        await Press(page, page.BrowseBackupFolderCommand); // cancelled
        Outside.File = Path.Combine(shop.Folder, "MockUsb");
        await Press(page, page.BrowseBackupFolderCommand);
        Assert.Equal(Outside.File, page.BackupFolder);
        await Press(page, page.BackupNowCommand);
        Assert.True(File.Exists(page.LastCreatedPath));
        await Press(page, page.OpenBackupFolderCommand);
        await Press(page, page.ContactSupportCommand);
        Assert.Equal(2, Outside.Started.Count);

        await shop.SellAsync("1002", 2); // after the backup: gone again when it is restored
        Assert.Equal(7, await shop.StockAsync("1002"));
        await Press(page, page.UseForRestoreCommand, page.History.First(h => h.Succeeded));
        Assert.Equal(page.LastCreatedPath, page.RestoreFile);
        Outside.File = Path.Combine(shop.Folder, "wrong.db");
        File.WriteAllText(Outside.File, "not a backup");
        await Press(page, page.ChooseRestoreFileCommand);
        await Refused(page, page.CheckBackupCommand);
        Outside.File = page.LastCreatedPath;
        await Press(page, page.ChooseRestoreFileCommand);
        await Press(page, page.CheckBackupCommand);
        Assert.NotEmpty(page.PreviewChecks);
        (page.RestoreOwnPassword, page.RestoreConfirmation) = ("wrong password", page.ConfirmationWord);
        await Refused(page, page.RestoreCommand);
        Assert.False(Outside.Closed);
        page.RestoreOwnPassword = Shop.Password;
        await Press(page, page.RestoreCommand);
        Assert.True(Outside.Closed); // the program starts again
        await shop.SignInAsync(Owner);
        Assert.Equal(9, await shop.StockAsync("1002"));
    });

    [Fact]
    public Task Automatic_backups_copies_and_the_windows_task() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<BackupViewModel>();
        await Refused(page, page.SetUpWindowsTaskCommand);
        Outside.File = Path.Combine(shop.Folder, "Copy1");
        await Press(page, page.AddCopyCommand);
        Outside.File = Path.Combine(shop.Folder, "Copy2");
        await Press(page, page.BrowseCopyFolderCommand, page.Copies[0]);
        Assert.Equal(Outside.File, page.Copies[0].Folder);
        await Press(page, page.AddCopyCommand);
        await Press(page, page.RemoveCopyCommand, page.Copies[1]);
        page.SelectedSchedule = BackupViewModel.Schedules.First(s => s.Value == BackupSchedule.Daily);
        page.EncryptBackups = true;
        (page.NewBackupPassword, page.RepeatBackupPassword) = ("Mock-Backup-1", "Mock-Backup-2");
        Assert.Contains("not the same", await Refused(page, page.SaveScheduleCommand));
        (page.NewBackupPassword, page.RepeatBackupPassword) = ("Mock-Backup-1", "Mock-Backup-1");
        await Press(page, page.SaveScheduleCommand);
        Assert.True(page.HasSavedPassword);
        Directory.CreateDirectory(page.Copies[0].Folder);
        await Press(page, page.BackupNowCommand);
        Assert.NotEmpty(Directory.GetFiles(page.Copies[0].Folder));

        page.RestoreFile = page.LastCreatedPath;
        page.RestoreBackupPassword = "wrong";
        await Refused(page, page.CheckBackupCommand);
        page.RestoreBackupPassword = "Mock-Backup-1";
        await Press(page, page.CheckBackupCommand);

        Outside.ExitCode = 1; // Windows refuses
        await Refused(page, page.SetUpWindowsTaskCommand);
        Assert.False(page.WindowsTaskOn);
        Outside.ExitCode = 0;
        await Press(page, page.SetUpWindowsTaskCommand);
        Assert.True(page.WindowsTaskOn);
        await Press(page, page.RemoveWindowsTaskCommand);
        Assert.False(page.WindowsTaskOn);
    });
}

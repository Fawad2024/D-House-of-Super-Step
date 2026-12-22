using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Hardware;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>Device settings, the business logo and automatic backups.</summary>
public sealed class SystemSettingsTests
{
    private static readonly string[] ExpectedAfterRetention =
    [
        "ApexSolePOS-backup-20260103-090000.db", "ApexSolePOS-backup-20261213-210000.apexbak", "ApexSolePOS-backup-20261213-210000.apexbak.sha256",
        "ApexSolePOS-backup-latest.db", "my-copy.db", "notes.txt",
    ];

    private static readonly byte[] JpegLogo = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 1, 2, 3];

    private static async Task SignInAsManagerAsync(TestHost host)
    {
        var managerRole = (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == SystemRoles.Manager);
        await host.CreateAndSignInAsync("manager1", managerRole.Id);
    }

    [Fact]
    public async Task Device_settings_are_saved_audited_and_need_settings_permission()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var settings = host.Get<SystemSettingsService>();
        Assert.Equal(HardwareSettings.None, await settings.GetHardwareAsync());

        var devices = new HardwareSettings("EPSON TM-T20", null, BarcodeScanner: true, CashDrawer: true);
        await settings.SaveHardwareAsync(devices);
        Assert.Equal(devices, await settings.GetHardwareAsync());
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveHardwareAsync(new HardwareSettings(null, null, false, true)));

        await SignInAsManagerAsync(host);
        Assert.Equal(devices, await settings.GetHardwareAsync()); // anyone signed in can read them
        await Assert.ThrowsAsync<PermissionDeniedException>(() => settings.SaveHardwareAsync(HardwareSettings.None));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => settings.SaveBackupSettingsAsync(BackupSettings.Default(host.BackupFolder)));

        host.Session.SignOut();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => settings.GetHardwareAsync());

        await using var db = host.CreateDbContext();
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.SettingsChanged && a.Details!.Contains("EPSON")).ToListAsync());
    }

    [Fact]
    public async Task Optional_devices_are_off_until_switched_on_and_reach_the_till_and_cash_desk()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await SalesTests.TillAsync(host);
        var settings = host.Get<SystemSettingsService>();

        // A new installation uses no device at all: the till works with the PC alone.
        var none = await settings.GetHardwareAsync();
        Assert.Equal(HardwareSettings.None, none);
        Assert.False(none.CustomerDisplay);
        Assert.Null(none.ReceiptPrinter);
        Assert.Equal(HardwareSettings.None, till.Info.Hardware);
        Assert.Equal(ReceiptPrinting.Ask, till.Info.Settings.ReceiptPrinting);

        var devices = new HardwareSettings("EPSON TM-T20", "Zebra GK420t", BarcodeScanner: true, CashDrawer: true)
        {
            DrawerCommand = CashDrawerCommand.Pin5,
            CustomerDisplay = true,
            CustomerDisplayScreen = @"\\.\DISPLAY2",
        };
        await settings.SaveHardwareAsync(devices);
        Assert.Equal(devices, await settings.GetHardwareAsync());

        var info = await till.Sales.GetTillAsync();
        Assert.Equal(devices, info.Hardware);
        Assert.Equal("EPSON TM-T20", info.ReceiptPrinter);
        var desk = await host.Get<ShiftService>().GetDeskAsync();
        Assert.True(desk.CashDrawer);
        Assert.Equal(CashDrawerCommand.Pin5, desk.DrawerCommand);

        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveHardwareAsync(devices with { CustomerDisplayScreen = new string('D', HardwareSettings.ScreenNameMaxLength + 1) }));
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveHardwareAsync(devices with { DrawerCommand = (CashDrawerCommand)9 }));

        await using var db = host.CreateDbContext();
        var audit = await db.AuditLogs.Where(a => a.Action == AuditActions.SettingsChanged && a.Details!.Contains("customer display yes")).SingleAsync();
        Assert.Contains("Pin5", audit.Details, StringComparison.Ordinal);

        // A value damaged outside the program falls back to the safe default instead of stopping the till.
        var command = await db.AppSettings.SingleAsync(s => s.Key == AppSettingKeys.DrawerCommand);
        db.AppSettings.Remove(command);
        db.AppSettings.Add(new AppSetting(AppSettingKeys.DrawerCommand, "Pin99", DateTime.UtcNow));
        await db.SaveChangesAsync();
        Assert.Equal(CashDrawerCommand.Pin2, (await till.Sales.GetTillAsync()).Hardware.DrawerCommand);

        // Switching everything off again.
        await settings.SaveHardwareAsync(HardwareSettings.None);
        Assert.Equal(HardwareSettings.None, (await till.Sales.GetTillAsync()).Hardware);
    }

    [Fact]
    public async Task The_owner_can_set_and_remove_a_custom_logo()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var profiles = host.Get<BusinessProfileService>();
        Assert.Null(await profiles.GetLogoAsync());
        Assert.False((await profiles.GetAsync())!.HasCustomLogo);

        await profiles.SetLogoAsync(JpegLogo);
        Assert.Equal(JpegLogo, await profiles.GetLogoAsync());
        Assert.True((await profiles.GetPublicAsync())!.HasCustomLogo);
        await Assert.ThrowsAsync<AppValidationException>(() => profiles.SetLogoAsync("not an image"u8.ToArray()));
        Assert.Equal(JpegLogo, await profiles.GetLogoAsync());

        await profiles.SetLogoAsync(null);
        Assert.Null(await profiles.GetLogoAsync());

        await SignInAsManagerAsync(host);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => profiles.SetLogoAsync(JpegLogo));

        await using var db = host.CreateDbContext();
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.BusinessLogoChanged));
    }

    [Fact]
    public async Task Automatic_backup_runs_once_at_the_scheduled_time_as_a_system_task()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync(); // daily at 21:00 Pakistan time; the test clock starts at 10:00
        var backups = host.Get<BackupService>();

        Assert.Null(await backups.RunScheduledBackupIfDueAsync());

        host.Clock.Advance(TimeSpan.FromHours(11)); // 21:00 in Pakistan
        var result = await backups.RunScheduledBackupIfDueAsync();
        Assert.NotNull(result);
        Assert.True(File.Exists(result.Path));
        Assert.Equal("ApexSolePOS-backup-20261213-210000.apexbak", Path.GetFileName(result.Path));

        Assert.Null(await backups.RunScheduledBackupIfDueAsync()); // not twice

        host.Clock.Advance(TimeSpan.FromDays(3)); // the computer was off for days: one backup at the next start
        Assert.NotNull(await backups.RunScheduledBackupIfDueAsync());
        Assert.Null(await backups.RunScheduledBackupIfDueAsync());

        await using var db = host.CreateDbContext();
        var audits = await db.AuditLogs.Where(a => a.Action == AuditActions.AutomaticBackupCreated).ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a =>
        {
            Assert.Null(a.UserId);
            Assert.Equal(BackupService.SystemUsername, a.Username);
        });
    }

    [Fact]
    public async Task Automatic_backup_keeps_only_the_newest_backups_and_touches_nothing_else()
    {
        await using var host = await TestHost.CreateAsync();
        var request = host.SetupRequest();
        await host.CompleteSetupAsync(request with { Backup = request.Backup with { RetentionCount = 2 } });

        string[] old = ["ApexSolePOS-backup-20260101-090000.db", "ApexSolePOS-backup-20260102-090000.db", "ApexSolePOS-backup-20260103-090000.db"];
        string[] others = ["notes.txt", "ApexSolePOS-backup-latest.db", "my-copy.db"];
        foreach (var name in old.Concat(others))
        {
            await File.WriteAllTextAsync(Path.Combine(host.BackupFolder, name), "x");
        }

        host.Clock.Advance(TimeSpan.FromHours(11));
        var result = await host.Get<BackupService>().RunScheduledBackupIfDueAsync();

        Assert.Equal(2, result!.RemovedOldBackups);
        var remaining = Directory.GetFiles(host.BackupFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(ExpectedAfterRetention, remaining);
    }

    [Fact]
    public async Task Automatic_backup_does_nothing_when_turned_off()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.Get<SystemSettingsService>().SaveBackupSettingsAsync(new BackupSettings(host.BackupFolder, BackupSchedule.Off, new TimeOnly(21, 0), 30));
        host.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Null(await host.Get<BackupService>().RunScheduledBackupIfDueAsync());
    }

    [Fact]
    public async Task A_failed_automatic_backup_is_audited_and_retried_later()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        // A file where the backup folder should be: the folder cannot be created.
        var blocked = Path.Combine(host.Directory, "blocked");
        await File.WriteAllTextAsync(blocked, "x");
        await host.Get<SystemSettingsService>().SaveBackupSettingsAsync(new BackupSettings(blocked, BackupSchedule.Daily, new TimeOnly(21, 0), 30));
        host.Session.SignOut();

        host.Clock.Advance(TimeSpan.FromHours(11));
        var backups = host.Get<BackupService>();
        await Assert.ThrowsAsync<IOException>(() => backups.RunScheduledBackupIfDueAsync());

        File.Delete(blocked);
        Assert.NotNull(await backups.RunScheduledBackupIfDueAsync()); // the next attempt succeeds

        await using var db = host.CreateDbContext();
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.AutomaticBackupFailed).ToListAsync());
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.AutomaticBackupCreated).ToListAsync());
    }

    [Fact]
    public async Task Changing_the_schedule_does_not_trigger_a_backup_for_a_time_already_passed()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        // 10:00 in Pakistan; a schedule for 08:00 starts tomorrow.
        await host.Get<SystemSettingsService>().SaveBackupSettingsAsync(new BackupSettings(host.BackupFolder, BackupSchedule.Daily, new TimeOnly(8, 0), 30));
        Assert.Null(await host.Get<BackupService>().RunScheduledBackupIfDueAsync());
        host.Clock.Advance(TimeSpan.FromHours(22)); // 08:00 tomorrow
        Assert.NotNull(await host.Get<BackupService>().RunScheduledBackupIfDueAsync());
    }
}

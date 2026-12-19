using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.UnitTests.Application;

public sealed class BackupPlanningTests
{
    private static readonly TimeOnly NinePm = new(21, 0);

    [Fact]
    public void Most_recent_scheduled_time_is_today_after_the_time_and_yesterday_before_it()
    {
        Assert.Equal(new DateTime(2026, 12, 13, 21, 0, 0), BackupPlanner.MostRecentScheduledTime(new DateTime(2026, 12, 13, 22, 15, 0), NinePm));
        Assert.Equal(new DateTime(2026, 12, 13, 21, 0, 0), BackupPlanner.MostRecentScheduledTime(new DateTime(2026, 12, 13, 21, 0, 0), NinePm));
        Assert.Equal(new DateTime(2026, 12, 12, 21, 0, 0), BackupPlanner.MostRecentScheduledTime(new DateTime(2026, 12, 13, 10, 0, 0), NinePm));
        Assert.Equal(new DateTime(2026, 12, 14, 21, 0, 0), BackupPlanner.NextScheduledTime(new DateTime(2026, 12, 13, 22, 0, 0), NinePm));
        Assert.Equal(new DateTime(2026, 12, 13, 21, 0, 0), BackupPlanner.NextScheduledTime(new DateTime(2026, 12, 13, 10, 0, 0), NinePm));
    }

    [Fact]
    public void A_backup_is_due_once_per_scheduled_time()
    {
        var lastRun = new DateTime(2026, 12, 13, 10, 0, 0); // schedule set in the morning
        Assert.False(BackupPlanner.IsDue(new DateTime(2026, 12, 13, 20, 59, 0), NinePm, lastRun));
        Assert.True(BackupPlanner.IsDue(new DateTime(2026, 12, 13, 21, 0, 0), NinePm, lastRun));

        var ranAt = new DateTime(2026, 12, 13, 21, 0, 30);
        Assert.False(BackupPlanner.IsDue(new DateTime(2026, 12, 13, 23, 0, 0), NinePm, ranAt));
        Assert.False(BackupPlanner.IsDue(new DateTime(2026, 12, 14, 9, 0, 0), NinePm, ranAt));
        Assert.True(BackupPlanner.IsDue(new DateTime(2026, 12, 14, 21, 1, 0), NinePm, ranAt));
    }

    [Fact]
    public void A_backup_missed_while_the_computer_was_off_runs_at_the_next_start()
    {
        var lastRun = new DateTime(2026, 12, 10, 21, 0, 0);
        Assert.True(BackupPlanner.IsDue(new DateTime(2026, 12, 13, 9, 0, 0), NinePm, lastRun));
    }

    [Fact]
    public void Backup_settings_are_checked()
    {
        Assert.Null(BackupSettings.Default(@"E:\Backups").Check());
        Assert.NotNull(new BackupSettings("Backups", BackupSchedule.Daily, NinePm, 30).Check()); // not a full path
        Assert.NotNull(new BackupSettings(" ", BackupSchedule.Daily, NinePm, 30).Check());
        Assert.NotNull(new BackupSettings(@"E:\Backups", BackupSchedule.Daily, NinePm, -1).Check());
        Assert.NotNull(new BackupSettings(@"E:\Backups", BackupSchedule.Daily, NinePm, BackupSettings.MaxRetentionCount + 1).Check());
        Assert.NotNull(new BackupSettings(@"E:\Backups", (BackupSchedule)9, NinePm, 30).Check());
        Assert.True(new BackupSettings(@"E:\Backups", BackupSchedule.Off, NinePm, 0).KeepsAll);
    }

    [Fact]
    public void A_cash_drawer_needs_a_receipt_printer()
    {
        Assert.Null(HardwareSettings.None.Check());
        Assert.Null(new HardwareSettings("EPSON TM-T20", null, true, true).Check());
        Assert.NotNull(new HardwareSettings(null, "Zebra", false, true).Check());
        Assert.NotNull(new HardwareSettings(new string('P', HardwareSettings.PrinterNameMaxLength + 1), null, false, false).Check());
    }

    [Theory]
    [InlineData("ApexSolePOS-backup-20261213-210000.db", true)]
    [InlineData("ApexSolePOS-backup-20261213-210000-2.db", true)]
    [InlineData("ApexSolePOS-backup-20261313-210000.db", false)]
    [InlineData("ApexSolePOS-backup-latest.db", false)]
    [InlineData("ApexSolePOS-backup-20261213-210000.db.bak", false)]
    [InlineData("ApexSolePOS-backup-20261213-210000-x.db", false)]
    [InlineData("other-20261213-210000.db", false)]
    [InlineData("ApexSolePOS-backup-.db", false)]
    public void Only_files_named_by_the_application_count_as_backups(string fileName, bool expected) =>
        Assert.Equal(expected, BackupService.IsBackupFileName(fileName));
}

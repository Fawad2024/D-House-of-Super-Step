using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Microsoft.Data.Sqlite;

namespace Apex.SolePOS.IntegrationTests;

public sealed class BackupAndDashboardTests
{
    [Fact]
    public async Task Backup_produces_a_complete_readable_copy_and_is_recorded()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var backups = host.Get<BackupService>();
        var folder = Path.Combine(host.Directory, "backups");

        var path = await backups.CreateBackupAsync(folder);

        Assert.True(File.Exists(path));
        Assert.StartsWith(Path.Combine(folder, BackupService.FilePrefix + "20261213-100000"), path, StringComparison.Ordinal); // 05:00 UTC = 10:00 PKT
        Assert.False(File.Exists(path + "-wal"));

        Assert.EndsWith(BackupService.FileExtension, path, StringComparison.Ordinal);
        Assert.True(File.Exists(path + Apex.SolePOS.Application.Backups.BackupArchive.ChecksumExtension));
        var work = Path.Combine(host.Directory, "opened");
        var opened = await Apex.SolePOS.Application.Backups.BackupArchive.OpenAsync(path, null, work, TestContext.Current.CancellationToken);
        Assert.NotNull(opened.Manifest);
        Assert.Equal("D House of Super Steps", opened.Manifest.Contents.BusinessName);
        await using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = opened.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            await copy.OpenAsync();
            await using var command = copy.CreateCommand();
            command.CommandText = "SELECT \"Username\" FROM \"Users\";";
            Assert.Equal("admin", (string?)await command.ExecuteScalarAsync());
        }

        var info = await backups.GetLastBackupAsync();
        Assert.Equal(host.Clock.Now.UtcDateTime, info.LastBackupUtc);
        Assert.Equal(path, info.LastBackupPath);
        Assert.Single(await host.Get<AuditLogService>().GetRecentAsync(AuditActions.BackupCreated));
    }

    [Fact]
    public async Task Two_backups_in_the_same_second_do_not_overwrite_each_other()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var folder = Path.Combine(host.Directory, "backups");
        var first = await host.Get<BackupService>().CreateBackupAsync(folder);
        var second = await host.Get<BackupService>().CreateBackupAsync(folder);
        Assert.NotEqual(first, second);
        Assert.Equal(2, Directory.GetFiles(folder, "*" + BackupService.FileExtension).Length);
    }

    [Fact]
    public async Task Dashboard_reports_real_system_status()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var status = await host.Get<DashboardService>().GetSystemStatusAsync();

        Assert.Equal("D House of Super Steps", status.BusinessName);
        Assert.Equal(1, status.ActiveUsers);
        Assert.Equal(1, status.TotalUsers);
        Assert.Null(status.LastBackupUtc);
        Assert.Equal(Path.GetFullPath(host.DatabaseFile), status.DatabaseLocation);
        Assert.True(status.DatabaseSizeBytes > 0);
    }
}

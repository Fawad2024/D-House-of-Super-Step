using Apex.SolePOS.Application.Backups;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.SystemData;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Backup packages, copies and schedules, and real restores: the restored data equals the backup exactly (sales, stock,
/// every account balance), the books and stock reconcile afterwards, and a restore is refused when anything is wrong.
/// </summary>
public sealed class BackupRecoveryTests
{
    private const string Cash = SystemPaymentMethods.Cash;
    private const string BackupPassword = "Shop-Backup-2026";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<SaleResult> SellAsync(Till till, string sku, int quantity) =>
        till.Sales.CompleteAsync(Bill(Line(till, sku, quantity)) with { Payments = [Pay(till, Cash, quantity * Retail)] });

    /// <summary>What must come back exactly: the balance of every account, the sales and the stock on hand.</summary>
    private sealed record Books(IReadOnlyDictionary<string, decimal> Accounts, int Sales, int Black36, int Black37, int Movements);

    private static async Task<Books> BooksAsync(Till till)
    {
        await using var db = till.Host.CreateDbContext();
        var lines = await db.JournalEntryLines.Select(l => new { l.AccountId, l.Debit, l.Credit }).ToListAsync(Ct);
        var codes = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Code, Ct);
        var accounts = lines.GroupBy(l => codes[l.AccountId]).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit)); // the trial balance balances
        return new Books(accounts, await db.Sales.CountAsync(Ct), await OnHandAsync(till, "1056-BLK-36"), await OnHandAsync(till, "1056-BLK-37"),
            await db.InventoryTransactions.CountAsync(Ct));
    }

    private static void AssertSame(Books expected, Books actual)
    {
        Assert.Equal((expected.Sales, expected.Black36, expected.Black37, expected.Movements), (actual.Sales, actual.Black36, actual.Black37, actual.Movements));
        Assert.Equal(expected.Accounts.OrderBy(a => a.Key, StringComparer.Ordinal), actual.Accounts.OrderBy(a => a.Key, StringComparer.Ordinal));
    }

    private static RestoreRequest Request(string path, string? backupPassword = null) =>
        new(path, backupPassword, TestHost.AdminPassword, RestoreService.ConfirmationWord);

    [Fact]
    public async Task A_copy_left_behind_by_a_backup_that_was_cut_off_is_deleted_by_the_next_one()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        string Folder(string name, double daysOld)
        {
            var folder = Path.Combine(BackupWorkFolder.Root, name);
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "apexsolepos.db");
            File.WriteAllText(file, "a copy of the shop");
            var when = TimeProvider.System.GetUtcNow().UtcDateTime.AddDays(-daysOld);
            File.SetLastWriteTimeUtc(file, when);
            Directory.SetLastWriteTimeUtc(folder, when);
            return folder;
        }

        var abandoned = Folder($"backup-{Guid.NewGuid():N}", 2);
        var running = Folder($"restore-{Guid.NewGuid():N}", 0.1);
        var foreign = Folder($"backup-of-somebody-else-{Guid.NewGuid():N}", 2);
        try
        {
            await host.Get<BackupService>().CreateBackupAsync(host.BackupFolder, Ct);
            Assert.False(Directory.Exists(abandoned));
            Assert.True(Directory.Exists(running));
            Assert.True(Directory.Exists(foreign));
        }
        finally
        {
            Directory.Delete(running, recursive: true);
            Directory.Delete(foreign, recursive: true);
        }
    }

    [Fact]
    public async Task A_backup_is_a_checked_package_with_the_whole_business()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SellAsync(till, "1056-BLK-36", 2);

        var run = await host.Get<BackupService>().BackupNowAsync(host.BackupFolder, Ct);

        Assert.Equal(BackupFileFormat.Package, BackupArchive.Detect(run.Path));
        Assert.Equal(await BackupArchive.HashAsync(run.Path, Ct), run.Sha256);
        Assert.Equal(BackupArchive.ChecksumLine(run.Sha256, Path.GetFileName(run.Path)), (await File.ReadAllTextAsync(run.Path + BackupArchive.ChecksumExtension, Ct)).Trim());
        Assert.False(run.Encrypted);

        var opened = await BackupArchive.OpenAsync(run.Path, null, Path.Combine(host.Directory, "open"), Ct);
        var manifest = opened.Manifest!;
        Assert.Equal("Sqlite", manifest.Provider);
        Assert.Equal(1, manifest.Contents.Sales);
        Assert.Equal(manifest.Contents.JournalDebitMinor, manifest.Contents.JournalCreditMinor);
        Assert.True(manifest.Contents.JournalDebitMinor > 0);
        Assert.Equal(host.Get<IDatabaseRestore>().KnownMigrations, manifest.Migrations);
        Assert.Contains(manifest.Files, f => f.Name == BackupArchive.SqliteEntry);
        Assert.Contains(manifest.Files, f => f.Name == BackupArchive.ReadMeEntry);

        await using var db = host.CreateDbContext();
        var history = await db.BackupHistories.SingleAsync(Ct);
        Assert.Equal((BackupKind.Manual, true, run.Sha256, BackupService.MainDestination), (history.Kind, history.Succeeded, history.Sha256, history.Destination));
    }

    [Fact]
    public async Task Restore_brings_back_the_exact_books_and_stock_and_saves_the_replaced_data()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SellAsync(till, "1056-BLK-36", 3);
        await SellAsync(till, "1056-BLK-37", 1);
        var atBackup = await BooksAsync(till);
        var backup = await host.Get<BackupService>().CreateBackupAsync(host.BackupFolder, Ct);

        await SellAsync(till, "1056-BLK-36", 2); // after the backup: lost by the restore, kept in the safety copy
        var beforeRestore = await BooksAsync(till);
        Assert.Equal(atBackup.Sales + 1, beforeRestore.Sales);

        var restore = host.Get<RestoreService>();
        var preview = await restore.InspectAsync(backup, null, Ct);
        Assert.True(preview.CanRestore, preview.Blocker);
        Assert.All(preview.Checks, c => Assert.True(c.Passed, c.Text));
        Assert.False(preview.NeedsUpgrade);
        Assert.Equal(2, preview.Contents.Sales);

        var result = await restore.RestoreAsync(Request(backup), Ct);

        AssertSame(atBackup, await BooksAsync(till));
        await AssertStockAgreesAsync(host);
        Assert.Equal(2, result.Contents.Sales);

        // The replaced data was saved first and can itself be restored.
        Assert.StartsWith(Path.Combine(host.Directory, BackupService.PreRestoreFolderName), result.SafetyBackupPath, StringComparison.Ordinal);
        var safety = await restore.InspectAsync(result.SafetyBackupPath, null, Ct);
        Assert.Equal(3, safety.Contents.Sales);

        await using (var db = host.CreateDbContext())
        {
            Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.DatabaseRestored).ToListAsync(Ct));
            Assert.Single(await db.BackupHistories.Where(b => b.Kind == BackupKind.BeforeRestore).ToListAsync(Ct));
        }

        await restore.RestoreAsync(Request(result.SafetyBackupPath), Ct); // undo the restore
        AssertSame(beforeRestore, await BooksAsync(till));
        await AssertStockAgreesAsync(host);
        Assert.False(File.Exists(Path.Combine(host.Directory, RestoreService.MarkerFileName)));
    }

    [Fact]
    public async Task Password_protected_backups_need_the_backup_password()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var settings = host.Get<SystemSettingsService>();
        var saved = (await settings.GetBackupSettingsAsync(Ct))!;

        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveBackupSettingsAsync(saved with { Encrypt = true }, null, Ct)); // no password yet
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveBackupSettingsAsync(saved with { Encrypt = true }, "short", Ct));
        await settings.SaveBackupSettingsAsync(saved with { Encrypt = true }, BackupPassword, Ct);

        await SellAsync(till, "1056-BLK-36", 1);
        var atBackup = await BooksAsync(till);
        var run = await host.Get<BackupService>().BackupNowAsync(host.BackupFolder, Ct);
        Assert.True(run.Encrypted);
        Assert.Equal(BackupFileFormat.EncryptedPackage, BackupArchive.Detect(run.Path));
        Assert.DoesNotContain("Organizations"u8.ToArray(), [.. (await File.ReadAllBytesAsync(run.Path, Ct)).Chunk(13)], new BytesComparer());

        var restore = host.Get<RestoreService>();
        var wrong = await Assert.ThrowsAsync<AppValidationException>(() => restore.InspectAsync(run.Path, "Wrong-Password-1", Ct));
        Assert.Contains("password", wrong.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True((await restore.InspectAsync(run.Path, null, Ct)).CanRestore); // the password saved on this computer

        await SellAsync(till, "1056-BLK-36", 1);
        await restore.RestoreAsync(Request(run.Path, BackupPassword), Ct);
        AssertSame(atBackup, await BooksAsync(till));
    }

    private sealed class BytesComparer : IEqualityComparer<byte[]>
    {
        public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(byte[] obj) => obj.Length;
    }

    [Fact]
    public async Task A_damaged_backup_is_refused_and_nothing_changes()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var backup = await host.Get<BackupService>().CreateBackupAsync(host.BackupFolder, Ct);
        await SellAsync(till, "1056-BLK-36", 1);
        var before = await BooksAsync(till);

        var bytes = await File.ReadAllBytesAsync(backup, Ct);
        bytes[bytes.Length / 2] ^= 0xFF;
        var damaged = Path.Combine(host.Directory, "damaged.apexbak");
        await File.WriteAllBytesAsync(damaged, bytes, Ct);
        var truncated = Path.Combine(host.Directory, "truncated.apexbak");
        await File.WriteAllBytesAsync(truncated, bytes[..(bytes.Length / 3)], Ct);

        var restore = host.Get<RestoreService>();
        await Assert.ThrowsAsync<AppValidationException>(() => restore.InspectAsync(damaged, null, Ct));
        await Assert.ThrowsAsync<AppValidationException>(() => restore.RestoreAsync(Request(damaged), Ct));
        await Assert.ThrowsAsync<AppValidationException>(() => restore.RestoreAsync(Request(truncated), Ct));
        AssertSame(before, await BooksAsync(till));
        Assert.False(Directory.Exists(Path.Combine(host.Directory, BackupService.PreRestoreFolderName))); // refused before any change
    }

    [Fact]
    public async Task A_backup_from_a_newer_version_is_refused()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var backup = await host.Get<BackupService>().CreateBackupAsync(host.BackupFolder, Ct);
        var opened = await BackupArchive.OpenAsync(backup, null, Path.Combine(host.Directory, "open"), Ct);
        var newer = Path.Combine(host.Directory, "ApexSolePOS-backup-20991231-210000.db"); // a plain copy, as earlier versions made
        File.Copy(opened.DatabaseFile, newer);
        await using (var connection = new SqliteConnection($"Data Source={newer};Pooling=False"))
        {
            await connection.OpenAsync(Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO \"__EFMigrationsHistory\" VALUES ('20991231000000_FromTheFuture', '99.0.0');";
            await command.ExecuteNonQueryAsync(Ct);
        }

        var restore = host.Get<RestoreService>();
        var preview = await restore.InspectAsync(newer, null, Ct);
        Assert.False(preview.CanRestore);
        Assert.Contains("newer version", preview.Blocker, StringComparison.Ordinal);
        Assert.Equal(BackupFileFormat.SqliteCopy, preview.Format);
        await Assert.ThrowsAsync<AppValidationException>(() => restore.RestoreAsync(Request(newer), Ct));
        _ = till;
    }

    [Fact]
    public async Task Restoring_needs_the_restore_permission_the_own_password_and_the_typed_confirmation()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var backup = await host.Get<BackupService>().CreateBackupAsync(host.BackupFolder, Ct);
        await SellAsync(till, "1056-BLK-36", 1);
        var before = await BooksAsync(till);
        var restore = host.Get<RestoreService>();

        await Assert.ThrowsAsync<AppValidationException>(() => restore.RestoreAsync(Request(backup) with { Confirmation = "yes" }, Ct));
        await Assert.ThrowsAsync<AppValidationException>(() => restore.RestoreAsync(Request(backup) with { CurrentPassword = "Not-My-Password" }, Ct));
        AssertSame(before, await BooksAsync(till));

        await host.CreateAndSignInAsync("manager", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Manager));
        Assert.NotNull(await host.Get<BackupService>().CreateBackupAsync(host.BackupFolder, Ct)); // a manager may back up …
        await Assert.ThrowsAsync<PermissionDeniedException>(() => restore.InspectAsync(backup, null, Ct)); // … but not restore
        await Assert.ThrowsAsync<PermissionDeniedException>(() => restore.RestoreAsync(Request(backup) with { CurrentPassword = "Staff12345" }, Ct));
        await SignInAsOwnerAsync(host);
        AssertSame(before, await BooksAsync(till));
    }

    [Fact]
    public async Task Backups_are_copied_to_every_extra_place_and_a_missing_one_is_reported()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var usb = Path.Combine(host.Directory, "usb", "ShopBackups");
        var blocked = Path.Combine(host.Directory, "not-a-folder");
        await File.WriteAllTextAsync(blocked, "x", Ct); // a file where the folder should be: like a disconnected drive
        var settings = host.Get<SystemSettingsService>();
        var saved = (await settings.GetBackupSettingsAsync(Ct))!;
        await settings.SaveBackupSettingsAsync(saved with
        {
            Copies = [new BackupTarget(usb, BackupTargetKind.UsbDrive), new BackupTarget(Path.Combine(blocked, "x"), BackupTargetKind.NetworkFolder)],
        }, null, Ct);

        var run = await host.Get<BackupService>().BackupNowAsync(host.BackupFolder, Ct);

        Assert.Equal(2, run.Copies.Count);
        var copy = run.Copies[0];
        Assert.True(copy.Succeeded, copy.Error);
        Assert.Equal(run.Sha256, await BackupArchive.HashAsync(copy.Path, Ct));
        Assert.True(File.Exists(copy.Path + BackupArchive.ChecksumExtension));
        Assert.False(run.Copies[1].Succeeded);
        Assert.Empty(Directory.GetFiles(usb, "*.partial"));

        await using (var db = host.CreateDbContext())
        {
            var rows = await db.BackupHistories.OrderBy(b => b.Destination).ToListAsync(Ct);
            Assert.Equal(3, rows.Count);
            Assert.Single(rows, r => !r.Succeeded && r.Destination!.StartsWith("Network folder", StringComparison.Ordinal));
        }

        var status = await host.Get<BackupService>().GetStatusAsync(Ct);
        Assert.True(status.LastAttemptFailed);
        Assert.Contains("Network folder", status.LastFailure, StringComparison.Ordinal);
        var alerts = await host.Get<DashboardService>().GetAlertsAsync(cancellationToken: Ct);
        Assert.Contains(alerts, a => a.Kind == DashboardAlertKind.BackupFailed);

        var history = await host.Get<BackupService>().GetHistoryAsync(cancellationToken: Ct);
        Assert.Equal(BackupService.MainDestination, history[0].Destination);
    }

    [Fact]
    public async Task Weekly_and_monthly_backups_run_on_their_day_and_on_close_when_switched_on()
    {
        await using var host = await TestHost.CreateAsync(); // the clock starts on Sunday 13 December 2026, 10:00 in Pakistan
        await host.SetUpAndSignInAsAdminAsync();
        var settings = host.Get<SystemSettingsService>();
        var backups = host.Get<BackupService>();
        var weekly = (await settings.GetBackupSettingsAsync(Ct))! with { Schedule = BackupSchedule.Weekly, Weekday = DayOfWeek.Monday };
        await settings.SaveBackupSettingsAsync(weekly, null, Ct);

        host.Clock.Advance(TimeSpan.FromHours(11)); // Sunday 21:00: not the day
        Assert.Null(await backups.RunScheduledBackupIfDueAsync(cancellationToken: Ct));
        host.Clock.Advance(TimeSpan.FromDays(1)); // Monday 21:00
        Assert.NotNull(await backups.RunScheduledBackupIfDueAsync(cancellationToken: Ct));
        host.Clock.Advance(TimeSpan.FromDays(3));
        Assert.Null(await backups.RunScheduledBackupIfDueAsync(cancellationToken: Ct));

        await settings.SaveBackupSettingsAsync(weekly with { Schedule = BackupSchedule.Monthly, MonthDay = 1 }, null, Ct); // Thursday 17 December
        host.Clock.Advance(TimeSpan.FromDays(10)); // Sunday 27 December
        Assert.Null(await backups.RunScheduledBackupIfDueAsync(cancellationToken: Ct));
        host.Clock.Advance(TimeSpan.FromDays(5)); // Friday 1 January 2027, 21:00
        var monthly = await backups.RunScheduledBackupIfDueAsync(fromWindowsTask: true, Ct);
        Assert.NotNull(monthly);
        Assert.Contains("20270101-210000", monthly.Path, StringComparison.Ordinal);

        Assert.Null(await backups.RunClosingBackupAsync(Ct)); // off
        await settings.SaveBackupSettingsAsync(weekly with { OnClose = true }, null, Ct);
        Assert.NotNull(await backups.RunClosingBackupAsync(Ct));

        await using var db = host.CreateDbContext();
        var kinds = await db.BackupHistories.OrderBy(b => b.StartedAtUtc).Select(b => b.Kind).ToListAsync(Ct);
        Assert.Equal([BackupKind.Automatic, BackupKind.ScheduledTask, BackupKind.OnClose], kinds);
    }

    [Fact]
    public async Task While_a_restore_runs_nothing_else_can_use_the_data()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var maintenance = host.Get<MaintenanceMode>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = Task.Run(async () =>
        {
            await entered.Task; // another part of the program, started before the restore
            return (Allowed: maintenance.AllowsAccess, Error: Record.Exception(() => host.CreateDbContext()));
        }, Ct);

        using (maintenance.TryEnter())
        {
            Assert.True(maintenance.AllowsAccess); // the restore itself
            Assert.Null(maintenance.TryEnter()); // never two restores
            await using (host.CreateDbContext())
            {
            }

            entered.SetResult();
            var (allowed, error) = await other;
            Assert.False(allowed);
            Assert.IsType<AppValidationException>(error);
        }

        Assert.False(maintenance.IsActive);
    }

    [Fact]
    public async Task An_interrupted_restore_is_reported_at_the_next_start()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var restore = host.Get<RestoreService>();
        Assert.Null(await restore.ReviewInterruptedRestoreAsync(Ct));

        var marker = Path.Combine(host.Directory, RestoreService.MarkerFileName);
        await File.WriteAllTextAsync(marker, """{"From":"E:\\b.apexbak","Safety":"C:\\safe.apexbak","StartedAtUtc":"2026-12-13T05:00:00Z"}""", Ct);
        var message = await restore.ReviewInterruptedRestoreAsync(Ct);
        Assert.Contains("interrupted", message, StringComparison.Ordinal);
        Assert.Contains("in order", message, StringComparison.Ordinal);
        Assert.Contains(@"C:\safe.apexbak", message, StringComparison.Ordinal);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void PostgreSQL_backups_use_pg_dump_without_the_password_on_the_command_line()
    {
        var settings = new Npgsql.NpgsqlConnectionStringBuilder("Host=server;Port=5433;Database=apex;Username=apex_app;Password=Secret-Value-1");
        var args = Apex.SolePOS.Persistence.PostgreSql.PostgreSqlDatabaseBackup.Arguments(settings, @"C:\Temp\apexsolepos.pgdump");
        Assert.Equal(
            ["--format=custom", "--no-owner", "--no-privileges", "--compress=6", "--host=server", "--port=5433", "--username=apex_app",
             @"--file=C:\Temp\apexsolepos.pgdump", "apex"], args);
        Assert.DoesNotContain(args, a => a.Contains("Secret", StringComparison.Ordinal));
    }
}

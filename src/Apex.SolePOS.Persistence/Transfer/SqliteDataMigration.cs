using System.Security.Cryptography;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Persistence.Transfer;

/// <param name="Report">What was copied and what was checked (also written to <paramref name="ReportFile"/>).</param>
public sealed record DataMigrationResult(TransferReport Report, string ReportFile, bool OriginalUnchanged)
{
    public bool Succeeded => Report.Succeeded && OriginalUnchanged;
}

/// <summary>
/// The controlled move of a standalone shop's SQLite database to the shop server's empty database (PostgreSQL):
/// <list type="number">
/// <item>The original file is never written: it is read once through SQLite's backup API into a working copy (opened
/// read-only), and its SHA-256 is compared before and after.</item>
/// <item>A database still in use (an unfinished write-ahead log) is refused: close the program on that PC first.</item>
/// <item>The target must be empty; it gets this version's tables first, then every row, unchanged.</item>
/// <item>The copy is checked against the original (<see cref="TransferValidation"/>) and the move is recorded in the
/// target's audit log only when every check passed.</item>
/// </list>
/// </summary>
public static class SqliteDataMigration
{
    public static async Task<DataMigrationResult> RunAsync(string sourceFile, Func<AppDbContext> createTarget, string workFolder, TimeProvider timeProvider,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFile);
        ArgumentNullException.ThrowIfNull(createTarget);
        ArgumentException.ThrowIfNullOrWhiteSpace(workFolder);
        ArgumentNullException.ThrowIfNull(timeProvider);
        var original = Path.GetFullPath(sourceFile);
        if (!File.Exists(original))
        {
            throw new AppValidationException($"The database file '{original}' was not found.");
        }

        if (new FileInfo(original + "-wal") is { Exists: true, Length: > 0 })
        {
            throw new AppValidationException("The database is still in use (or was not closed properly). Close the program on that computer, open it once and close it again, then try again.");
        }

        var started = timeProvider.GetUtcNow().UtcDateTime;
        var stamp = started.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        Directory.CreateDirectory(workFolder);
        var working = Path.Combine(workFolder, $"source-copy-{stamp}.db");
        var hashBefore = await HashAsync(original, cancellationToken);

        progress?.Report("Reading the original database (it is not changed)…");
        await using (var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = original, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        await using (var to = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = working, Pooling = false }.ToString()))
        {
            await from.OpenAsync(cancellationToken);
            await to.OpenAsync(cancellationToken);
            from.BackupDatabase(to);
        }

        try
        {
            var sourceOptions = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(new SqliteConnectionInfo(working).ConnectionString)
                .AddInterceptors(SqlitePragmaInterceptor.Instance)
                .Options;
            await using var source = new AppDbContext(sourceOptions, timeProvider, null);
            // An older shop database gets this version's tables first (in the working copy only).
            progress?.Report("Bringing the copy up to this version…");
            await source.Database.MigrateAsync(cancellationToken);

            progress?.Report("Preparing the server's database…");
            await using (var target = createTarget())
            {
                await target.Database.MigrateAsync(cancellationToken);
            }

            await DatabaseTransfer.CopyAsync(source, createTarget, progress, cancellationToken);
            progress?.Report("Checking the copy against the original…");
            TransferReport report;
            await using (var check = createTarget())
            {
                report = await TransferValidation.CompareAsync(source, check, cancellationToken);
            }

            var hashAfter = await HashAsync(original, cancellationToken);
            var unchanged = CryptographicOperations.FixedTimeEquals(hashBefore, hashAfter);
            report = report with
            {
                Checks = [.. report.Checks, new TransferCheck("Original database", unchanged, unchanged ? "not changed (same SHA-256 before and after)" : "CHANGED during the move")],
            };

            if (report.Succeeded)
            {
                await using var target = createTarget();
                target.AuditLogs.Add(new AuditLogEntry(timeProvider.GetUtcNow().UtcDateTime, null, null, AuditActions.DataMigrated, "Database", null,
                    $"Shop data moved from {Path.GetFileName(original)} ({report.Tables.Sum(t => t.Source):N0} rows in {report.Tables.Count} tables); every check passed.",
                    Workstation.Name));
                await target.SaveChangesAsync(cancellationToken);
            }

            var reportFile = Path.Combine(workFolder, $"migration-report-{stamp}.txt");
            await File.WriteAllTextAsync(reportFile,
                $"Apex SolePOS: moving shop data to the server{Environment.NewLine}Original: {original}{Environment.NewLine}Started (UTC): {started:yyyy-MM-dd HH:mm:ss}" +
                $"{Environment.NewLine}{Environment.NewLine}{report.ToText()}{Environment.NewLine}", cancellationToken);
            return new DataMigrationResult(report, reportFile, unchanged);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(working);
        }
    }

    private static async Task<byte[]> HashAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return await SHA256.HashDataAsync(stream, cancellationToken);
    }
}

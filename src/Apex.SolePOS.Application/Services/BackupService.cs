using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Backups;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.SystemData;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Services;

public sealed record BackupInfo(DateTime? LastBackupUtc, string? LastBackupPath);

/// <summary>The outcome of an automatic backup: the new file and how many old backups the retention rule removed.</summary>
public sealed record AutomaticBackupResult(string Path, int RemovedOldBackups)
{
    /// <summary>The extra copies (USB, network …) and whether each one worked.</summary>
    public IReadOnlyList<BackupCopyResult> Copies { get; init; } = [];
}

/// <summary>One place a backup went: where, the file, and the error when that copy failed.</summary>
public sealed record BackupCopyResult(string Destination, string Path, long SizeBytes, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>A backup just made: the main file and every extra copy.</summary>
public sealed record BackupRunResult(string Path, long SizeBytes, string Sha256, bool Encrypted, IReadOnlyList<BackupCopyResult> Copies)
{
    public IEnumerable<BackupCopyResult> FailedCopies => Copies.Where(c => !c.Succeeded);

    /// <summary>How many old backups the retention rule removed from the backup folder.</summary>
    public int RemovedOldBackups { get; init; }
}

/// <summary>A row of the backup history.</summary>
public sealed record BackupHistoryItem(Guid Id, DateTime StartedAtUtc, BackupKind Kind, string KindText, string Destination, string FilePath,
    long SizeBytes, bool Succeeded, bool Encrypted, string? Sha256, string? ErrorMessage, string? UserName);

/// <summary>Everything the backup page and the dashboard say about backups.</summary>
public sealed record BackupStatus(
    DateTime? LastSuccessUtc,
    string? LastSuccessPath,
    DateTime? LastFailureUtc,
    string? LastFailure,
    BackupSettings? Settings,
    DateTime? NextAutomaticUtc,
    bool HasPassword,
    bool WindowsTask)
{
    /// <summary>True when the most recent attempt (or one of its copies) failed after the last good backup.</summary>
    public bool LastAttemptFailed => LastFailureUtc is { } failed && (LastSuccessUtc is not { } good || failed >= good);
}

/// <summary>Files outside the database that go into every backup (for example the program's appsettings.json).</summary>
public sealed record BackupSupportFiles(IReadOnlyList<string> Paths);

/// <summary>The operations of <see cref="BackupService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IBackupService
{
    string DatabaseLocation { get; }
    Task<string> CreateBackupAsync(string destinationFolder, CancellationToken cancellationToken = default);
    Task<BackupRunResult> BackupNowAsync(string destinationFolder, CancellationToken cancellationToken = default);
    Task<AutomaticBackupResult?> RunScheduledBackupIfDueAsync(bool fromWindowsTask = false, CancellationToken cancellationToken = default);
    Task<AutomaticBackupResult?> RunClosingBackupAsync(CancellationToken cancellationToken = default);
    Task<BackupInfo> GetLastBackupAsync(CancellationToken cancellationToken = default);
    Task<BackupStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BackupHistoryItem>> GetHistoryAsync(int take = 100, CancellationToken cancellationToken = default);
}

/// <summary>
/// Makes backups: a consistent online copy of the database (never a copy of the live file) packed with a description
/// and checksums into a compressed .apexbak file, optionally encrypted, written to the backup folder and copied to the
/// extra places chosen by the owner (USB drive, external SSD, network or cloud folder). Keeps the history and removes
/// old backups by the retention rule. The program's data (products and their photos, the logo, settings, receipt,
/// label and report setup) all live in the database, so the backup holds the whole business.
/// </summary>
public sealed class BackupService(
    IAppDbContextFactory dbFactory,
    IDatabaseBackup databaseBackup,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ISecretProtector secrets,
    MaintenanceMode maintenance,
    BackupSupportFiles supportFiles,
    ILogger<BackupService> logger,
    IDatabaseRestore? databaseCheck = null) : IBackupService
{
    public const string FilePrefix = "ApexSolePOS-backup-";
    public const string FileExtension = BackupArchive.Extension;

    /// <summary>The extension of plain database copies made by earlier versions (still restorable and cleaned up).</summary>
    public const string LegacyExtension = ".db";
    public const string SystemUsername = "System";
    public const string MainDestination = "Backup folder";

    /// <summary>The folder (next to the database) that keeps the copy made just before a restore.</summary>
    public const string PreRestoreFolderName = "Before restore";

    /// <summary>The folder (next to the database) that keeps the copies made just before program updates.</summary>
    public const string PreUpdateFolderName = "Before update";

    private static readonly string[] StatusKeys =
    [
        AppSettingKeys.LastBackupUtc, AppSettingKeys.LastBackupPath, AppSettingKeys.LastAutomaticBackupUtc, AppSettingKeys.BackupPassword,
        AppSettingKeys.BackupWindowsTask, .. SystemSettingsService.BackupKeys,
    ];

    /// <summary>Where the live database is (for display, and for the folder of the copy made before a restore).</summary>
    public string DatabaseLocation => databaseBackup.DatabaseLocation;

    /// <summary>Makes a backup into <paramref name="destinationFolder"/> (and the extra copies) and returns the file path.</summary>
    public async Task<string> CreateBackupAsync(string destinationFolder, CancellationToken cancellationToken = default) =>
        (await BackupNowAsync(destinationFolder, cancellationToken)).Path;

    /// <summary>"Backup now": a backup into <paramref name="destinationFolder"/> plus the extra copies set up on the backup page.</summary>
    public async Task<BackupRunResult> BackupNowAsync(string destinationFolder, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.BackupCreate);
        if (string.IsNullOrWhiteSpace(destinationFolder) || !Path.IsPathFullyQualified(destinationFolder))
        {
            throw new AppValidationException("Choose a folder for the backup.");
        }

        var settings = await ReadSettingsAsync(cancellationToken);
        var now = Now;
        try
        {
            var run = await RunAsync(BackupKind.Manual, destinationFolder, settings, cancellationToken);
            await RecordAsync(BackupKind.Manual, now, run, actor.UserId, db =>
                AuditTrail.Record(db, now, actor, AuditActions.BackupCreated, details: Details(run)), cancellationToken);
            logger.LogInformation("Database backup created at {Path} by {User}", run.Path, actor.Username);
            return run;
        }
        catch (Exception ex) when (IsBackupFailure(ex))
        {
            await RecordFailureAsync(BackupKind.Manual, now, destinationFolder, actor.UserId, ex, db =>
                AuditTrail.Record(db, now, actor, AuditActions.BackupFailed, details: $"Folder '{destinationFolder}': {ex.Message}"), cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Runs the automatic backup when the schedule set by an administrator (daily, weekly or monthly) says one is due,
    /// then removes the oldest backups beyond the retention count. A system task: it needs no signed-in user and is
    /// recorded in the audit log as "System". Returns null when no backup was due.
    /// </summary>
    /// <param name="fromWindowsTask">True when the Windows scheduled task runs it while the application is closed.</param>
    public async Task<AutomaticBackupResult?> RunScheduledBackupIfDueAsync(bool fromWindowsTask = false, CancellationToken cancellationToken = default)
    {
        if (!maintenance.AllowsAccess)
        {
            return null; // a restore is running
        }

        var now = Now;
        BackupSettings? settings;
        DateTime lastRunUtc;
        await using (var db = dbFactory.CreateDbContext())
        {
            var values = await AppSettingsStore.ReadAsync(db, [.. SystemSettingsService.BackupKeys, AppSettingKeys.LastAutomaticBackupUtc], cancellationToken);
            settings = SystemSettingsService.ReadBackup(values);
            lastRunUtc = AppSettingsStore.ParseUtc(values, AppSettingKeys.LastAutomaticBackupUtc) ?? now;
        }

        if (settings is null || !BackupPlanner.IsDue(displayTimeZone.ToLocal(now), settings, displayTimeZone.ToLocal(lastRunUtc)))
        {
            return null;
        }

        var kind = fromWindowsTask ? BackupKind.ScheduledTask : BackupKind.Automatic;
        return await RunSystemBackupAsync(kind, settings, now, markAutomatic: true, cancellationToken);
    }

    /// <summary>The backup made when the application closes, if the owner switched it on; null otherwise.</summary>
    public async Task<AutomaticBackupResult?> RunClosingBackupAsync(CancellationToken cancellationToken = default)
    {
        var settings = await ReadSettingsAsync(cancellationToken);
        return settings is { OnClose: true } && maintenance.AllowsAccess
            ? await RunSystemBackupAsync(BackupKind.OnClose, settings, Now, markAutomatic: false, cancellationToken)
            : null;
    }

    /// <summary>
    /// The safety copy made just before a restore, into <see cref="PreRestoreFolderName"/> next to the database (never
    /// encrypted or copied elsewhere, so it can always be put back on this computer). Returns its path.
    /// </summary>
    internal async Task<BackupRunResult> CreatePreRestoreBackupAsync(CancellationToken cancellationToken)
    {
        var folder = Path.Combine(Path.GetDirectoryName(databaseBackup.DatabaseLocation) ?? ".", PreRestoreFolderName);
        return await RunAsync(BackupKind.BeforeRestore, folder, settings: null, cancellationToken);
    }

    /// <summary>
    /// The copy made just before a program update, into <see cref="PreUpdateFolderName"/> next to the database (like the
    /// copy before a restore: never encrypted or copied elsewhere). An update is not started when this fails.
    /// </summary>
    internal async Task<BackupRunResult> CreatePreUpdateBackupAsync(Guid? userId, CancellationToken cancellationToken)
    {
        var started = Now;
        var folder = Path.Combine(Path.GetDirectoryName(databaseBackup.DatabaseLocation) ?? ".", PreUpdateFolderName);
        try
        {
            var run = await RunAsync(BackupKind.BeforeUpgrade, folder, settings: null, cancellationToken);
            await RecordAsync(BackupKind.BeforeUpgrade, started, run, userId, audit: null, cancellationToken);
            return run;
        }
        catch (Exception ex) when (IsBackupFailure(ex))
        {
            logger.LogError(ex, "The backup before a program update failed");
            throw new AppValidationException("The update was not started: the backup before it could not be made. Check the free space on the disk, then try again.", ex);
        }
    }

    /// <summary>The saved backup password (DPAPI, this Windows installation), to open the shop's own encrypted backups.</summary>
    internal async Task<string?> ReadPasswordAsync(CancellationToken cancellationToken)
    {
        await using var db = dbFactory.CreateDbContext();
        var stored = AppSettingsStore.ParseText(await AppSettingsStore.ReadAsync(db, [AppSettingKeys.BackupPassword], cancellationToken),
            AppSettingKeys.BackupPassword);
        return stored is null ? null : secrets.Unprotect(stored);
    }

    internal async Task RecordAsync(BackupKind kind, DateTime startedUtc, BackupRunResult run, Guid? userId, Action<IAppDbContext>? audit,
        CancellationToken cancellationToken)
    {
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LastBackupUtc, AppSettingsStore.Format(startedUtc), startedUtc, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LastBackupPath, run.Path, startedUtc, cancellationToken);
        var completed = Now;
        db.BackupHistories.Add(new BackupHistory(kind, startedUtc, completed, succeeded: true, run.Path, run.SizeBytes, run.Sha256, userId, null,
            MainDestination, run.Encrypted));
        foreach (var copy in run.Copies)
        {
            db.BackupHistories.Add(new BackupHistory(kind, startedUtc, completed, copy.Succeeded, copy.Path, copy.SizeBytes, copy.Succeeded ? run.Sha256 : null,
                userId, copy.Error, copy.Destination, run.Encrypted));
        }

        audit?.Invoke(db);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<BackupInfo> GetLastBackupAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var settings = await AppSettingsStore.ReadAsync(db, [AppSettingKeys.LastBackupUtc, AppSettingKeys.LastBackupPath], cancellationToken);
        return new BackupInfo(AppSettingsStore.ParseUtc(settings, AppSettingKeys.LastBackupUtc), settings.GetValueOrDefault(AppSettingKeys.LastBackupPath));
    }

    /// <summary>Last good backup, last failure, the schedule and the next automatic backup (for the page and the dashboard).</summary>
    public async Task<BackupStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var values = await AppSettingsStore.ReadAsync(db, StatusKeys, cancellationToken);
        var settings = SystemSettingsService.ReadBackup(values);
        var failure = await db.BackupHistories.AsNoTracking().Where(b => !b.Succeeded)
            .OrderByDescending(b => b.StartedAtUtc).ThenByDescending(b => b.CompletedAtUtc)
            .Select(b => new { b.StartedAtUtc, b.Destination, b.FilePath, b.ErrorMessage }).FirstOrDefaultAsync(cancellationToken);
        DateTime? next = settings is { Schedule: not BackupSchedule.Off }
            ? displayTimeZone.ToUtc(BackupPlanner.NextScheduledTime(displayTimeZone.ToLocal(Now), settings))
            : null;
        var lastAutomatic = AppSettingsStore.ParseUtc(values, AppSettingKeys.LastAutomaticBackupUtc);
        if (settings is { Schedule: not BackupSchedule.Off } && lastAutomatic is { } last &&
            BackupPlanner.IsDue(displayTimeZone.ToLocal(Now), settings, displayTimeZone.ToLocal(last)))
        {
            next = Now; // due now (missed while the computer was off): it runs within a minute
        }

        return new BackupStatus(
            AppSettingsStore.ParseUtc(values, AppSettingKeys.LastBackupUtc),
            AppSettingsStore.ParseText(values, AppSettingKeys.LastBackupPath),
            failure?.StartedAtUtc,
            failure is null ? null : $"{failure.Destination ?? failure.FilePath} — {failure.ErrorMessage}",
            settings,
            next,
            AppSettingsStore.ParseText(values, AppSettingKeys.BackupPassword) is not null,
            AppSettingsStore.ParseBool(values, AppSettingKeys.BackupWindowsTask));
    }

    /// <summary>The latest backups, copies and failures (newest first).</summary>
    public async Task<IReadOnlyList<BackupHistoryItem>> GetHistoryAsync(int take = 100, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.BackupCreate);
        await using var db = dbFactory.CreateDbContext();
        var rows = await db.BackupHistories.AsNoTracking()
            .OrderByDescending(b => b.StartedAtUtc).ThenBy(b => b.Destination == MainDestination ? 0 : 1)
            .Take(Math.Clamp(take, 1, 500))
            .Select(b => new
            {
                b.Id, b.StartedAtUtc, b.Kind, b.Destination, b.FilePath, b.SizeBytes, b.Succeeded, b.Encrypted, b.Sha256, b.ErrorMessage,
                User = db.Users.Where(u => u.Id == b.UserId).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new BackupHistoryItem(r.Id, r.StartedAtUtc, r.Kind, KindText(r.Kind), r.Destination ?? MainDestination, r.FilePath,
            r.SizeBytes, r.Succeeded, r.Encrypted, r.Sha256, r.ErrorMessage, r.User ?? (r.Kind is BackupKind.Manual ? null : SystemUsername)))];
    }

    public static string KindText(BackupKind kind) => kind switch
    {
        BackupKind.Manual => "Backup now",
        BackupKind.Automatic => "Automatic",
        BackupKind.BeforeRestore => "Before a restore",
        BackupKind.BeforeUpgrade => "Before an update",
        BackupKind.OnClose => "When closing",
        BackupKind.ScheduledTask => "While closed (Windows task)",
        _ => kind.ToString(),
    };

    /// <summary>
    /// Deletes the oldest backup files in <paramref name="folder"/> so that <paramref name="keep"/> remain. Only files
    /// named by this application (ApexSolePOS-backup-YYYYMMDD-HHmmss.apexbak or .db, and their .sha256 files) are
    /// considered; nothing else is touched.
    /// </summary>
    public static int RemoveOldBackups(string folder, int keep)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keep, 1);
        var old = Directory.EnumerateFiles(folder, $"{FilePrefix}*", SearchOption.TopDirectoryOnly)
            .Where(f => IsBackupFileName(Path.GetFileName(f)))
            .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Skip(keep)
            .ToList();
        foreach (var file in old)
        {
            File.Delete(file);
            File.Delete(file + BackupArchive.ChecksumExtension);
        }

        return old.Count;
    }

    /// <summary>True for names this application writes: the prefix, a yyyyMMdd-HHmmss stamp, an optional -n suffix, .apexbak or .db.</summary>
    public static bool IsBackupFileName(string fileName)
    {
        var extension = fileName.EndsWith(FileExtension, StringComparison.Ordinal) ? FileExtension
            : fileName.EndsWith(LegacyExtension, StringComparison.Ordinal) ? LegacyExtension
            : null;
        if (extension is null || !fileName.StartsWith(FilePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var stamp = fileName[FilePrefix.Length..^extension.Length];
        if (stamp.Length < 15)
        {
            return false;
        }

        var dash = stamp.IndexOf('-', 9);
        var core = dash < 0 ? stamp : stamp[..dash];
        return DateTime.TryParseExact(core, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
               (dash < 0 || stamp[(dash + 1)..].All(char.IsAsciiDigit));
    }

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private async Task<AutomaticBackupResult> RunSystemBackupAsync(BackupKind kind, BackupSettings settings, DateTime now, bool markAutomatic,
        CancellationToken cancellationToken)
    {
        var when = kind switch
        {
            BackupKind.OnClose => " (when the program was closed)",
            BackupKind.ScheduledTask => " (Windows scheduled task, program closed)",
            _ => string.Empty,
        };
        try
        {
            var run = await RunAsync(kind, settings.Folder, settings, cancellationToken);
            var removed = run.RemovedOldBackups;
            await RecordAsync(kind, now, run, userId: null, db =>
                AuditTrail.Record(db, now, (Guid?)null, SystemUsername, AuditActions.AutomaticBackupCreated,
                    details: Details(run) + when + (removed == 0 ? string.Empty : $" {removed} older backup(s) removed, keeping the latest {settings.RetentionCount}.")),
                cancellationToken);
            if (markAutomatic)
            {
                await using var db = dbFactory.CreateDbContext();
                await AppSettingsStore.WriteAsync(db, AppSettingKeys.LastAutomaticBackupUtc, AppSettingsStore.Format(now), now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }

            logger.LogInformation("Automatic backup ({Kind}) created at {Path}; {Removed} old backup(s) removed", kind, run.Path, removed);
            return new AutomaticBackupResult(run.Path, removed) { Copies = run.Copies };
        }
        catch (Exception ex) when (IsBackupFailure(ex))
        {
            logger.LogError(ex, "Automatic backup ({Kind}) to {Folder} failed", kind, settings.Folder);
            await RecordFailureAsync(kind, now, settings.Folder, userId: null, ex, db =>
                AuditTrail.Record(db, now, (Guid?)null, SystemUsername, AuditActions.AutomaticBackupFailed,
                    details: $"Folder '{settings.Folder}'{when}: {ex.Message}"), cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Writes one backup: the online database copy, checked and described, packed into the folder, then copied to the
    /// extra places of <paramref name="settings"/> (each copy checked against the checksum after writing).
    /// </summary>
    private async Task<BackupRunResult> RunAsync(BackupKind kind, string folder, BackupSettings? settings, CancellationToken cancellationToken)
    {
        if (!maintenance.AllowsAccess)
        {
            throw new AppValidationException("A restore is running. Make the backup after the program has restarted.");
        }

        var now = Now;
        string? password = null;
        if (settings is { Encrypt: true })
        {
            password = await ReadPasswordAsync(cancellationToken)
                ?? throw new AppValidationException("The backup password cannot be read on this computer. Type it again on the Backup and Restore page.");
        }

        var work = Path.Combine(Path.GetTempPath(), "ApexSolePOS", "backup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(work);
            var databaseCopy = Path.Combine(work, Path.GetFileName(databaseBackup.BackupEntry));
            await databaseBackup.BackupToAsync(databaseCopy, cancellationToken);

            // Describe the copy itself (not the live data, which may have moved on), and check it once more.
            IReadOnlyList<string> migrations;
            BackupContents contents;
            if (databaseCheck is not null && databaseBackup.Provider == "Sqlite")
            {
                var check = await databaseCheck.CheckAsync(databaseCopy, cancellationToken);
                if (!check.IsSound)
                {
                    throw new InvalidOperationException(check.Problem);
                }

                (migrations, contents) = (check.Migrations, check.Contents);
            }
            else
            {
                migrations = await databaseBackup.GetAppliedMigrationsAsync(cancellationToken);
                contents = await databaseBackup.SummarizeAsync(cancellationToken);
            }

            var manifest = new BackupManifest(BackupArchive.FormatVersion, ProductInfo.EngineName, ProductInfo.Version, now, kind.ToString(),
                databaseBackup.Provider, databaseBackup.BackupEntry, migrations, contents, Environment.MachineName, []);
            Directory.CreateDirectory(folder);
            var path = UniquePath(folder, displayTimeZone.ToLocal(now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            var support = supportFiles.Paths.Select(p => (Path.GetFileName(p), p)).ToList();
            var hash = await BackupArchive.WriteAsync(path, manifest, databaseCopy, support, password, cancellationToken);
            await File.WriteAllTextAsync(path + BackupArchive.ChecksumExtension, BackupArchive.ChecksumLine(hash, Path.GetFileName(path)) + Environment.NewLine,
                cancellationToken);
            var size = new FileInfo(path).Length;

            var copies = new List<BackupCopyResult>();
            foreach (var target in kind is BackupKind.BeforeRestore ? [] : settings?.Copies ?? [])
            {
                copies.Add(await CopyAsync(path, hash, size, target, settings!, cancellationToken));
            }

            var removed = settings is { KeepsAll: false } ? RemoveOldBackups(folder, settings.RetentionCount) : 0;
            return new BackupRunResult(path, size, hash, password is not null, copies) { RemovedOldBackups = removed };
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Temporary backup files in {Folder} could not be removed", work);
            }
        }
    }

    private async Task<BackupCopyResult> CopyAsync(string source, string hash, long size, BackupTarget target, BackupSettings settings,
        CancellationToken cancellationToken)
    {
        var destination = target.Describe();
        var path = Path.Combine(target.Folder, Path.GetFileName(source));
        var partial = path + ".partial";
        try
        {
            var root = Path.GetPathRoot(target.Folder);
            if (!string.IsNullOrEmpty(root) && !target.Folder.StartsWith(@"\\", StringComparison.Ordinal) && !Directory.Exists(root))
            {
                throw new IOException($"{destination} is not connected.");
            }

            Directory.CreateDirectory(target.Folder);
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
            await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await input.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }

            if (!string.Equals(await BackupArchive.HashAsync(partial, cancellationToken), hash, StringComparison.Ordinal))
            {
                throw new IOException($"The copy on {destination} does not match the backup (the drive may be failing).");
            }

            File.Move(partial, path, overwrite: true);
            await File.WriteAllTextAsync(path + BackupArchive.ChecksumExtension, BackupArchive.ChecksumLine(hash, Path.GetFileName(path)) + Environment.NewLine,
                cancellationToken);
            if (!settings.KeepsAll)
            {
                RemoveOldBackups(target.Folder, settings.RetentionCount);
            }

            return new BackupCopyResult(destination, path, size, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The backup copy to {Destination} ({Folder}) failed", destination, target.Folder);
            try
            {
                File.Delete(partial);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(cleanup, "Could not remove {Partial}", partial);
            }

            return new BackupCopyResult(destination, target.Folder, 0, ex.Message);
        }
    }

    private async Task<BackupSettings?> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        await using var db = dbFactory.CreateDbContext();
        return SystemSettingsService.ReadBackup(await AppSettingsStore.ReadAsync(db, SystemSettingsService.BackupKeys, cancellationToken));
    }

    private async Task RecordFailureAsync(BackupKind kind, DateTime startedUtc, string folder, Guid? userId, Exception ex, Action<IAppDbContext> audit,
        CancellationToken cancellationToken)
    {
        if (!maintenance.AllowsAccess)
        {
            return;
        }

        await using var db = dbFactory.CreateDbContext();
        db.BackupHistories.Add(new BackupHistory(kind, startedUtc, Now, succeeded: false, folder, 0, null, userId, ex.Message, MainDestination));
        audit(db);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static bool IsBackupFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException or AppValidationException
            or System.Security.Cryptography.CryptographicException;

    private static string Details(BackupRunResult run) =>
        run.Path + (run.Encrypted ? " (password-protected)" : string.Empty) +
        string.Concat(run.Copies.Select(c => c.Succeeded ? $"; copy on {c.Destination}" : $"; copy on {c.Destination} FAILED: {c.Error}"));

    private static string UniquePath(string folder, string stamp)
    {
        var path = Path.Combine(folder, $"{FilePrefix}{stamp}{FileExtension}");
        for (var i = 2; File.Exists(path); i++)
        {
            path = Path.Combine(folder, $"{FilePrefix}{stamp}-{i}{FileExtension}");
        }

        return path;
    }
}

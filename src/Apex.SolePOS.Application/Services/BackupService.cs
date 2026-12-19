using System.Globalization;
using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.SystemData;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Services;

public sealed record BackupInfo(DateTime? LastBackupUtc, string? LastBackupPath);

/// <summary>The outcome of an automatic backup: the new file and how many old backups the retention rule removed.</summary>
public sealed record AutomaticBackupResult(string Path, int RemovedOldBackups);

public sealed class BackupService(
    IAppDbContextFactory dbFactory,
    IDatabaseBackup databaseBackup,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<BackupService> logger)
{
    public const string FilePrefix = "ApexSolePOS-backup-";
    public const string FileExtension = ".db";
    public const string SystemUsername = "System";

    private static readonly string[] ScheduleKeys =
    [
        AppSettingKeys.BackupFolder, AppSettingKeys.BackupSchedule, AppSettingKeys.BackupTime, AppSettingKeys.BackupRetention,
        AppSettingKeys.LastAutomaticBackupUtc,
    ];

    /// <summary>Writes a consistent copy of the database into <paramref name="destinationFolder"/> and returns the file path.</summary>
    public async Task<string> CreateBackupAsync(string destinationFolder, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.BackupCreate);
        if (string.IsNullOrWhiteSpace(destinationFolder))
        {
            throw new AppValidationException("Choose a folder for the backup.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        string path;
        try
        {
            path = await WriteBackupFileAsync(destinationFolder, now, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            await using var failed = dbFactory.CreateDbContext();
            failed.BackupHistories.Add(History(BackupKind.Manual, now, destinationFolder, actor.UserId, ex.Message));
            await failed.SaveChangesAsync(cancellationToken);
            throw;
        }

        await using var db = dbFactory.CreateDbContext();
        await RecordLastBackupAsync(db, path, now, cancellationToken);
        db.BackupHistories.Add(History(BackupKind.Manual, now, path, actor.UserId, error: null));
        AuditTrail.Record(db, now, actor, AuditActions.BackupCreated, details: path);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Database backup created at {Path} by {User}", path, actor.Username);
        return path;
    }

    /// <summary>
    /// Runs the automatic backup when the schedule set by an administrator says one is due, then removes the oldest
    /// backups beyond the retention count. A system task: it needs no signed-in user, takes no input from the UI, and
    /// is recorded in the audit log as "System". Returns null when no backup was due.
    /// </summary>
    public async Task<AutomaticBackupResult?> RunScheduledBackupIfDueAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        BackupSettings? settings;
        DateTime lastRunUtc;
        await using (var db = dbFactory.CreateDbContext())
        {
            var values = await AppSettingsStore.ReadAsync(db, ScheduleKeys, cancellationToken);
            settings = SystemSettingsService.ReadBackup(values);
            lastRunUtc = AppSettingsStore.ParseUtc(values, AppSettingKeys.LastAutomaticBackupUtc) ?? now;
        }

        if (settings is not { Schedule: BackupSchedule.Daily } ||
            !BackupPlanner.IsDue(displayTimeZone.ToLocal(now), settings.Time, displayTimeZone.ToLocal(lastRunUtc)))
        {
            return null;
        }

        try
        {
            var path = await WriteBackupFileAsync(settings.Folder, now, cancellationToken);
            var removed = settings.KeepsAll ? 0 : RemoveOldBackups(settings.Folder, settings.RetentionCount);

            await using var db = dbFactory.CreateDbContext();
            await RecordLastBackupAsync(db, path, now, cancellationToken);
            await AppSettingsStore.WriteAsync(db, AppSettingKeys.LastAutomaticBackupUtc, AppSettingsStore.Format(now), now, cancellationToken);
            db.BackupHistories.Add(History(BackupKind.Automatic, now, path, userId: null, error: null));
            AuditTrail.Record(db, now, (Guid?)null, SystemUsername, AuditActions.AutomaticBackupCreated,
                details: removed == 0 ? path : $"{path} ({removed} older backup(s) removed, keeping the latest {settings.RetentionCount}).");
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Automatic backup created at {Path}; {Removed} old backup(s) removed", path, removed);
            return new AutomaticBackupResult(path, removed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            logger.LogError(ex, "Automatic backup to {Folder} failed", settings.Folder);
            await using var db = dbFactory.CreateDbContext();
            db.BackupHistories.Add(History(BackupKind.Automatic, now, settings.Folder, userId: null, ex.Message));
            AuditTrail.Record(db, now, (Guid?)null, SystemUsername, AuditActions.AutomaticBackupFailed,
                details: $"Folder '{settings.Folder}': {ex.Message}");
            await db.SaveChangesAsync(cancellationToken);
            throw;
        }
    }

    public async Task<BackupInfo> GetLastBackupAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var settings = await AppSettingsStore.ReadAsync(db, [AppSettingKeys.LastBackupUtc, AppSettingKeys.LastBackupPath], cancellationToken);
        return new BackupInfo(AppSettingsStore.ParseUtc(settings, AppSettingKeys.LastBackupUtc), settings.GetValueOrDefault(AppSettingKeys.LastBackupPath));
    }

    /// <summary>
    /// Deletes the oldest backup files in <paramref name="folder"/> so that <paramref name="keep"/> remain. Only files
    /// named by this application (ApexSolePOS-backup-YYYYMMDD-HHmmss.db) are considered; nothing else is touched.
    /// </summary>
    public static int RemoveOldBackups(string folder, int keep)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keep, 1);
        var old = Directory.EnumerateFiles(folder, $"{FilePrefix}*{FileExtension}", SearchOption.TopDirectoryOnly)
            .Where(f => IsBackupFileName(Path.GetFileName(f)))
            .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Skip(keep)
            .ToList();
        foreach (var file in old)
        {
            File.Delete(file);
        }

        return old.Count;
    }

    /// <summary>True for names this application writes: the prefix, a yyyyMMdd-HHmmss stamp, an optional -n suffix.</summary>
    public static bool IsBackupFileName(string fileName)
    {
        if (!fileName.StartsWith(FilePrefix, StringComparison.Ordinal) || !fileName.EndsWith(FileExtension, StringComparison.Ordinal))
        {
            return false;
        }

        var stamp = fileName[FilePrefix.Length..^FileExtension.Length];
        if (stamp.Length < 15)
        {
            return false;
        }

        var dash = stamp.IndexOf('-', 9);
        var core = dash < 0 ? stamp : stamp[..dash];
        return DateTime.TryParseExact(core, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
               (dash < 0 || stamp[(dash + 1)..].All(char.IsAsciiDigit));
    }

    private async Task<string> WriteBackupFileAsync(string destinationFolder, DateTime now, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destinationFolder);
        var stamp = displayTimeZone.ToLocal(now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(destinationFolder, $"{FilePrefix}{stamp}{FileExtension}");
        for (var i = 2; File.Exists(path); i++)
        {
            path = Path.Combine(destinationFolder, $"{FilePrefix}{stamp}-{i}{FileExtension}");
        }

        await databaseBackup.BackupToAsync(path, cancellationToken);
        return path;
    }

    /// <summary>A <see cref="BackupHistory"/> row; for a successful backup with the file's size and SHA-256 checksum.</summary>
    private BackupHistory History(BackupKind kind, DateTime startedUtc, string path, Guid? userId, string? error)
    {
        var completed = timeProvider.GetUtcNow().UtcDateTime;
        if (error is not null || !File.Exists(path))
        {
            return new BackupHistory(kind, startedUtc, completed, succeeded: false, path, 0, null, userId, error ?? "The backup file was not created.");
        }

        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        return new BackupHistory(kind, startedUtc, completed, succeeded: true, path, stream.Length, hash, userId, null);
    }

    private static async Task RecordLastBackupAsync(IAppDbContext db, string path, DateTime now, CancellationToken cancellationToken)
    {
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LastBackupUtc, AppSettingsStore.Format(now), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.LastBackupPath, path, now, cancellationToken);
    }
}

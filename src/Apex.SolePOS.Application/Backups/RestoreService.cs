using System.Text.Json;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.SystemData;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Backups;

/// <summary>One line of the checks shown before a restore.</summary>
public sealed record RestoreCheckItem(string Text, bool Passed);

/// <summary>What a backup holds and whether it can be restored, shown before anything changes.</summary>
public sealed record RestorePreview(
    string Path,
    BackupFileFormat Format,
    DateTime? MadeAtUtc,
    string? MadeOn,
    string? AppVersion,
    BackupContents Contents,
    bool NeedsUpgrade,
    IReadOnlyList<RestoreCheckItem> Checks,
    string? Blocker)
{
    public bool CanRestore => Blocker is null;
    public bool Encrypted => Format == BackupFileFormat.EncryptedPackage;
}

/// <param name="BackupPassword">The password of an encrypted backup (null: the password saved on this computer is tried).</param>
/// <param name="CurrentPassword">The signed-in administrator's own password, typed again.</param>
/// <param name="Confirmation">The word <see cref="RestoreService.ConfirmationWord"/>, typed by the person.</param>
public sealed record RestoreRequest(string Path, string? BackupPassword, string CurrentPassword, string Confirmation);

/// <summary>A finished restore: from which file, where the copy of the replaced data is, and what the data now holds.</summary>
public sealed record RestoreResult(string RestoredFrom, string SafetyBackupPath, BackupContents Contents, bool Upgraded);

/// <summary>The operations of <see cref="RestoreService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IRestoreService
{
    Task<RestorePreview> InspectAsync(string path, string? backupPassword, CancellationToken cancellationToken = default);
    Task<RestoreResult> RestoreAsync(RestoreRequest request, CancellationToken cancellationToken = default);
    Task<string?> ReviewInterruptedRestoreAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Restores the shop's data from a backup, step by step: (1) only a person with "Restore database" who types their
/// own password again; (2) the chosen file; (3) its checksums and the database's own integrity check; (4) its schema
/// version against this program (newer is refused, older is updated after restoring); (5) a safety copy of the current
/// data; (6) the person's typed confirmation; (7) maintenance mode (nothing else may use the database); (8) the data is
/// written by SQLite's backup API into the live database (never a file overwrite); (9) the restored data is checked
/// (integrity, the same figures as the backup, journal debits equal credits) or the safety copy is put back; (10) the
/// program restarts. A restore is never done silently: every step needs the person.
/// </summary>
public sealed class RestoreService(
    IUserContext userContext,
    IAppDbContextFactory dbFactory,
    IDatabaseRestore databaseRestore,
    IDatabaseInitializer initializer,
    IPasswordHasher passwordHasher,
    BackupService backups,
    MaintenanceMode maintenance,
    TimeProvider timeProvider,
    ILogger<RestoreService> logger) : IRestoreService
{
    public const string ConfirmationWord = "RESTORE";

    /// <summary>Written next to the database while a restore runs, so an interrupted restore is noticed at the next start.</summary>
    public const string MarkerFileName = "restore-in-progress.json";

    /// <summary>Steps 1–4: opens and checks a backup without changing anything.</summary>
    public async Task<RestorePreview> InspectAsync(string path, string? backupPassword, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.BackupRestore);
        var work = WorkFolder();
        try
        {
            var (preview, _) = await OpenAndCheckAsync(path, backupPassword, work, cancellationToken);
            return preview;
        }
        finally
        {
            DeleteFolder(work);
        }
    }

    /// <summary>Steps 1–9. Throws <see cref="AppValidationException"/> (nothing changed) when anything is not right.</summary>
    public async Task<RestoreResult> RestoreAsync(RestoreRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = userContext.Demand(Permissions.BackupRestore);
        if (!string.Equals(request.Confirmation?.Trim(), ConfirmationWord, StringComparison.OrdinalIgnoreCase))
        {
            throw new AppValidationException($"Type {ConfirmationWord} to confirm that the current data will be replaced.");
        }

        await using (var db = dbFactory.CreateDbContext())
        {
            var hash = await db.Users.AsNoTracking().Where(u => u.Id == actor.UserId).Select(u => u.PasswordHash).SingleAsync(cancellationToken);
            if (string.IsNullOrEmpty(request.CurrentPassword) || passwordHasher.Verify(hash, request.CurrentPassword) == PasswordVerificationResult.Failed)
            {
                logger.LogWarning("Restore from {Path} refused for {User}: wrong password", request.Path, actor.Username);
                throw new AppValidationException("Your password is not right. Type the password you sign in with.");
            }
        }

        using var maintenanceMode = maintenance.TryEnter()
            ?? throw new AppValidationException("A restore is already running.");
        var work = WorkFolder();
        var marker = Path.Combine(Path.GetDirectoryName(backups.DatabaseLocation) ?? ".", MarkerFileName);
        try
        {
            var (preview, opened) = await OpenAndCheckAsync(request.Path, request.BackupPassword, work, cancellationToken);
            if (!preview.CanRestore)
            {
                throw new AppValidationException(preview.Blocker!);
            }

            var safety = await backups.CreatePreRestoreBackupAsync(cancellationToken);
            await File.WriteAllTextAsync(marker, JsonSerializer.Serialize(new RestoreMarker(request.Path, safety.Path, Now)), cancellationToken);
            logger.LogWarning("Restoring the database from {Path}; the current data was saved to {Safety}", request.Path, safety.Path);

            BackupContents contents;
            try
            {
                await databaseRestore.RestoreAsync(opened.DatabaseFile, cancellationToken);
                await initializer.InitializeAsync(cancellationToken); // brings an older backup up to this version
                contents = await VerifyAsync(preview, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The restore from {Path} failed; putting back the data saved in {Safety}", request.Path, safety.Path);
                await PutBackAsync(safety.Path, cancellationToken);
                File.Delete(marker);
                throw new AppValidationException(
                    $"The restore did not work ({(ex is AppValidationException ? ex.Message : "the restored data did not pass its checks")}). " +
                    "The data is as it was before. Try another backup copy, or contact support.");
            }

            await RecordAsync(actor, request.Path, preview, safety, cancellationToken);
            File.Delete(marker);
            logger.LogWarning("Database restored from {Path} by {User}", request.Path, actor.Username);
            return new RestoreResult(request.Path, safety.Path, contents, preview.NeedsUpgrade);
        }
        finally
        {
            DeleteFolder(work);
        }
    }

    /// <summary>
    /// At start-up: if a restore was cut off (power cut, crash), says so and checks the data. SQLite wrote the restore in
    /// one transaction, so the data is either the old or the new; the safety copy taken before is named either way.
    /// </summary>
    public async Task<string?> ReviewInterruptedRestoreAsync(CancellationToken cancellationToken = default)
    {
        var marker = Path.Combine(Path.GetDirectoryName(backups.DatabaseLocation) ?? ".", MarkerFileName);
        if (!File.Exists(marker))
        {
            return null;
        }

        RestoreMarker? info = null;
        try
        {
            info = JsonSerializer.Deserialize<RestoreMarker>(await File.ReadAllTextAsync(marker, cancellationToken));
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "The restore marker could not be read");
        }

        var check = await databaseRestore.CheckLiveAsync(cancellationToken);
        File.Delete(marker);
        logger.LogWarning("A restore was interrupted (from {From}); the data check {Result}", info?.From, check.IsSound ? "passed" : check.Problem);
        var copy = info is null ? string.Empty : $" The data as it was before the restore is saved in {info.Safety}.";
        return check.IsSound
            ? "The last restore was interrupted (the program closed while restoring). The data was checked and is in order, but check the latest sales." + copy
            : "The last restore was interrupted and the data did not pass its check. Restore the copy made before the restore from Backup and Restore." + copy;
    }

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private async Task<(RestorePreview Preview, OpenedBackup Opened)> OpenAndCheckAsync(string path, string? backupPassword, string work,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new AppValidationException("Choose the backup file to restore.");
        }

        var password = backupPassword;
        if (string.IsNullOrEmpty(password) && BackupArchive.Detect(path) == BackupFileFormat.EncryptedPackage)
        {
            password = await backups.ReadPasswordAsync(cancellationToken)
                ?? throw new AppValidationException("This backup is protected with a password. Type the backup password.");
        }

        var opened = await BackupArchive.OpenAsync(path, password, work, cancellationToken);
        var checks = new List<RestoreCheckItem>
        {
            new(opened.Manifest is null ? "Older backup without checksums (made by an earlier version)" : "Every file matches its checksum", true),
        };
        var manifest = opened.Manifest;
        if (manifest is not null && manifest.Provider != "Sqlite")
        {
            return (Preview(path, opened, DatabaseSummary(manifest), false, checks,
                "This is a backup of a PostgreSQL server database. It is restored on the server with pg_restore (see the recovery guide)."), opened);
        }

        var check = await databaseRestore.CheckAsync(opened.DatabaseFile, cancellationToken);
        checks.Add(new RestoreCheckItem(check.IsSound ? "The database passed SQLite's integrity check" : check.Problem!, check.IsSound));
        if (!check.IsSound)
        {
            return (Preview(path, opened, check.Contents, false, checks, check.Problem), opened);
        }

        var known = databaseRestore.KnownMigrations;
        var unknown = check.Migrations.Except(known, StringComparer.Ordinal).ToList();
        var newer = unknown.Count > 0;
        var older = !newer && check.Migrations.Count < known.Count;
        checks.Add(new RestoreCheckItem(
            newer ? "Made by a newer version of the program" : older ? "Made by an earlier version: it will be updated after restoring" : "Same database version as this program",
            !newer));
        if (manifest is not null)
        {
            var same = manifest.Contents with { LastSaleUtc = null } == check.Contents with { LastSaleUtc = null };
            checks.Add(new RestoreCheckItem(same ? "Its figures match the backup's description" : "Its figures differ from the backup's description", same));
            if (!same)
            {
                return (Preview(path, opened, check.Contents, older, checks, "The backup does not match its own description. Try another backup copy."), opened);
            }
        }

        var balanced = check.Contents.JournalDebitMinor == check.Contents.JournalCreditMinor;
        checks.Add(new RestoreCheckItem(balanced ? "The accounts balance (debits equal credits)" : "The accounts in the backup do not balance", balanced));
        var blocker = newer
            ? "This backup was made by a newer version of the program. Install that version (or a later one) first, then restore."
            : !balanced ? "The accounts in this backup do not balance, so it is not restored. Try another backup copy." : null;
        return (Preview(path, opened, check.Contents, older, checks, blocker), opened);
    }

    private static BackupContents DatabaseSummary(BackupManifest manifest) => manifest.Contents;

    private static RestorePreview Preview(string path, OpenedBackup opened, BackupContents contents, bool older, List<RestoreCheckItem> checks, string? blocker) =>
        new(path, opened.Format, opened.Manifest?.CreatedAtUtc ?? File.GetLastWriteTimeUtc(path), opened.Manifest?.ComputerName, opened.Manifest?.AppVersion,
            contents, older, checks, blocker);

    /// <summary>Step 9: the live data now passes the integrity check, holds the backup's figures and balances.</summary>
    private async Task<BackupContents> VerifyAsync(RestorePreview preview, CancellationToken cancellationToken)
    {
        var live = await databaseRestore.CheckLiveAsync(cancellationToken);
        if (!live.IsSound)
        {
            throw new InvalidOperationException(live.Problem);
        }

        var expected = preview.Contents;
        var actual = live.Contents;
        var same = preview.NeedsUpgrade
            ? actual.Sales == expected.Sales && actual.Products == expected.Products && actual.Customers == expected.Customers
            : actual == expected;
        if (!same || actual.JournalDebitMinor != actual.JournalCreditMinor)
        {
            throw new InvalidOperationException("The restored figures differ from the backup.");
        }

        return actual;
    }

    private async Task PutBackAsync(string safetyPath, CancellationToken cancellationToken)
    {
        var work = WorkFolder();
        try
        {
            var opened = await BackupArchive.OpenAsync(safetyPath, null, work, cancellationToken);
            await databaseRestore.RestoreAsync(opened.DatabaseFile, cancellationToken);
        }
        finally
        {
            DeleteFolder(work);
        }
    }

    /// <summary>Into the restored data: the safety copy in the history, and the restore in the audit log.</summary>
    private async Task RecordAsync(AuthenticatedUser actor, string path, RestorePreview preview, BackupRunResult safety, CancellationToken cancellationToken)
    {
        var now = Now;
        await using var db = dbFactory.CreateDbContext();
        var known = await db.Users.AnyAsync(u => u.Id == actor.UserId, cancellationToken);
        db.BackupHistories.Add(new BackupHistory(BackupKind.BeforeRestore, now, now, succeeded: true, safety.Path, safety.SizeBytes, safety.Sha256,
            known ? actor.UserId : null, null, BackupService.MainDestination));
        AuditTrail.Record(db, now, known ? actor.UserId : null, actor.Username, AuditActions.DatabaseRestored,
            details: $"Restored from '{path}' (made {preview.MadeAtUtc:yyyy-MM-dd HH:mm} UTC{(preview.NeedsUpgrade ? ", updated to this version" : string.Empty)}). " +
                     $"The data before the restore was saved to '{safety.Path}'.");
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string WorkFolder() => BackupWorkFolder.New("restore");

    private void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Temporary restore files in {Folder} could not be removed", folder);
        }
    }

    private sealed record RestoreMarker(string From, string Safety, DateTime StartedAtUtc);
}

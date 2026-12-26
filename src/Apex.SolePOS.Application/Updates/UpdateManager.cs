using System.Security.Cryptography;
using System.Text.Json;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Updates;

/// <summary>Reads the published update file and downloads a setup file. The only network use of updates; https only.</summary>
public interface IUpdateSource
{
    /// <exception cref="AppValidationException">The address could not be reached; the message is for the person.</exception>
    Task<string> ReadManifestAsync(Uri address, CancellationToken cancellationToken = default);

    /// <summary>Writes the file to <paramref name="destination"/> and stops as soon as it is longer than <paramref name="size"/>.</summary>
    Task DownloadAsync(Uri address, Stream destination, long size, IProgress<double>? progress, CancellationToken cancellationToken = default);
}

/// <summary>Starts a setup file that was verified. Windows then asks for an administrator's permission.</summary>
public interface IUpdateLauncher
{
    /// <exception cref="AppValidationException">Setup did not start (for example the Windows question was answered with No).</exception>
    void Launch(string setupFile, string logFile);
}

/// <summary>What this installation is, for updates: its brand, its version and its folder for updates.</summary>
public sealed record UpdateEnvironment(string BrandId, string CurrentVersion, string? ManifestUrl, string Folder, bool AutomaticByDefault = false)
{
    public const string FolderName = "Updates";
    public const string MarkerFileName = "update-in-progress.json";

    public string MarkerFile => Path.Combine(Folder, MarkerFileName);

    /// <summary>The signed description of an update that is being, or was, downloaded by itself.</summary>
    public string PendingFile => Path.Combine(Folder, "pending.apexupdate");

    /// <summary>The setup's own log, for support when an update fails.</summary>
    public string SetupLogFile => Path.Combine(Folder, "setup.log");
}

/// <summary>An update whose signature was checked. <see cref="Blocker"/> says why it cannot be installed here.</summary>
/// <param name="SignedText">The signed file itself: checked again just before installing.</param>
/// <param name="LocalFolder">The folder of an update that was opened from a file; null when it was found online.</param>
/// <param name="DatabaseSteps">How many steps the shop's data will be upgraded by.</param>
public sealed record UpdateOffer(UpdateManifest Manifest, string SignedText, string? LocalFolder, int DatabaseSteps, bool IsNewer, string? Blocker)
{
    public bool CanInstall => IsNewer && Blocker is null;
}

/// <summary>An update found by itself. <paramref name="Ready"/>: its setup file is here and checked, so it can be installed at once.</summary>
public sealed record PreparedUpdate(UpdateOffer Offer, bool Ready);

/// <summary>Written before setup starts and read at the next start of the program, whichever version that is.</summary>
public sealed record UpdateMarker(string FromVersion, string ToVersion, string BackupPath, DateTime StartedUtc, string StartedBy);

/// <summary>What became of the last update, told once at the next start.</summary>
public sealed record UpdateOutcome(bool Succeeded, string Message);

public sealed record UpdateSettings(bool AutomaticCheck, DateTime? LastCheckUtc);

/// <summary>
/// Program updates, installed only by a person with "Install program updates". By itself the program at most looks for a
/// new version once a day and downloads it (<see cref="PrepareAutomaticallyAsync"/>); it never installs one. Installing means: check the signature
/// again, check that the update fits this shop's program and data, check the setup file's size and SHA-256, make a
/// backup, note what is happening, and only then start setup. Any failure on the way leaves everything as it was.
/// </summary>
public sealed class UpdateManager(IAppDbContextFactory dbFactory, IDatabaseBackup database, BackupService backups, IUserContext userContext,
    UpdateVerifier verifier, UpdateEnvironment environment, IUpdateSource source, IUpdateLauncher launcher, TimeProvider timeProvider,
    ILogger<UpdateManager> logger)
{
    /// <summary>The automatic check runs at most once in this time.</summary>
    public static readonly TimeSpan AutomaticInterval = TimeSpan.FromDays(1);

    /// <summary>One download at a time, by itself or for a person, because both write the same file.</summary>
    private static readonly SemaphoreSlim Downloading = new(1, 1);

    public const string NotSetUpMessage =
        "Program updates are not set up in this version yet. When a new version is ready, Apex Integrated Services will contact you.";

    private const string ChangedPackageMessage =
        "The setup file is damaged or was changed, so it was deleted or left unused. Nothing was installed. Get the update again.";

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>The program was built with an update key, so signed updates can be checked and installed.</summary>
    public bool IsSetUp => verifier.IsSetUp;

    /// <summary>An address is set for this brand; otherwise updates come only as files.</summary>
    public bool CanCheckOnline => IsSetUp && environment.ManifestUrl is not null;

    public async Task<UpdateSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.UpdatesManage);
        await using var db = dbFactory.CreateDbContext();
        return await ReadSettingsAsync(db, cancellationToken);
    }

    public async Task SetAutomaticCheckAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.UpdatesManage, cancellationToken);
        if (enabled && !CanCheckOnline)
        {
            throw new AppValidationException(IsSetUp ? "No update address is set up for this program. Install updates from a file." : NotSetUpMessage);
        }

        if ((await ReadSettingsAsync(db, cancellationToken)).AutomaticCheck == enabled)
        {
            return;
        }

        await AppSettingsStore.WriteAsync(db, AppSettingKeys.UpdateAutomaticCheck, enabled ? "true" : "false", Now, cancellationToken);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.UpdateCheckChanged,
            details: enabled ? "Automatic check for updates switched on (looks once a day and downloads; never installs)." : "Automatic check for updates switched off.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>"Check for updates": reads the published description now.</summary>
    public async Task<UpdateOffer> CheckOnlineAsync(CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.UpdatesManage, cancellationToken);
        if (!CanCheckOnline)
        {
            throw new AppValidationException(IsSetUp ? "No update address is set up for this program. Install updates from a file." : NotSetUpMessage);
        }

        var text = await source.ReadManifestAsync(new Uri(environment.ManifestUrl!), cancellationToken);
        var offer = await OfferAsync(db, actor.Session, text, localFolder: null, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.UpdateLastCheckUtc, AppSettingsStore.Format(Now), Now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return offer;
    }

    /// <summary>
    /// The daily check, unless it is switched off. It only reads the description and returns an update to tell people
    /// about; nothing is downloaded or installed.
    /// </summary>
    public async Task<UpdateOffer?> CheckAutomaticallyAsync(CancellationToken cancellationToken = default) => (await LookAsync(cancellationToken)).Offer;

    /// <summary>
    /// Finds and downloads a new version by itself, unless that is switched off. The signature, the brand, the version and
    /// the checksum are checked, and again when a person installs it. An update found earlier is kept (also over a restart
    /// or without internet) until the published description no longer offers it. Null: nothing to tell.
    /// </summary>
    public async Task<PreparedUpdate?> PrepareAutomaticallyAsync(CancellationToken cancellationToken = default)
    {
        if (!CanCheckOnline)
        {
            return null;
        }

        await using var db = dbFactory.CreateDbContext();
        if (!(await ReadSettingsAsync(db, cancellationToken)).AutomaticCheck)
        {
            return null;
        }

        var update = await ReadPendingAsync(cancellationToken);
        try
        {
            var (looked, found) = await LookAsync(cancellationToken);
            if (looked)
            {
                update = found;
                await KeepPendingAsync(found, cancellationToken);
            }
        }
        catch (AppValidationException ex) when (update is not null)
        {
            logger.LogInformation("No look for a newer update today: {Message}", ex.Message);
        }

        if (update is not { CanInstall: true, Manifest.PackageUrl: not null })
        {
            return update is null ? null : new PreparedUpdate(update, Ready: false);
        }

        var manifest = update.Manifest;
        var package = Path.Combine(environment.Folder, manifest.PackageFile);
        var downloaded = await FetchAsync(update, package, progress: null, cancellationToken);
        if (downloaded)
        {
            bool matches;
            await using (var file = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                matches = await MatchesAsync(file, manifest, cancellationToken);
            }

            if (!matches)
            {
                // Not tried again before the next daily look, so a wrong file is not downloaded over and over.
                File.Delete(package);
                File.Delete(environment.PendingFile);
                logger.LogWarning("The downloaded setup file of version {Version} does not match its signed checksum; it was deleted", manifest.Version);
                return null;
            }

            AuditTrail.Record(db, Now, (Guid?)null, BackupService.SystemUsername, AuditActions.UpdateDownloaded, "Program", manifest.Version,
                $"Version {manifest.Version} was downloaded and checked. It is installed only when a person chooses to.");
            await db.SaveChangesAsync(cancellationToken);
        }

        return new PreparedUpdate(update, Ready: true);
    }

    private async Task<UpdateOffer?> ReadPendingAsync(CancellationToken cancellationToken)
    {
        var file = new FileInfo(environment.PendingFile);
        if (!file.Exists || file.Length > SignedUpdate.MaxLength)
        {
            return null;
        }

        var text = await File.ReadAllTextAsync(file.FullName, cancellationToken);
        if (verifier.Verify(text).Manifest is { } manifest && manifest.BrandId == environment.BrandId
            && await AssessAsync(manifest, text, localFolder: null, cancellationToken) is { IsNewer: true } offer)
        {
            return offer;
        }

        file.Delete(); // installed meanwhile, or changed by someone
        return null;
    }

    private async Task KeepPendingAsync(UpdateOffer? offer, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(environment.Folder);
        RemoveSetupFiles(except: offer?.Manifest.PackageFile);
        if (offer is null)
        {
            File.Delete(environment.PendingFile);
            return;
        }

        await File.WriteAllTextAsync(environment.PendingFile, offer.SignedText, cancellationToken);
    }

    /// <summary>Reads the published description when a day has passed. <c>Looked</c>: a genuine description was read.</summary>
    private async Task<(bool Looked, UpdateOffer? Offer)> LookAsync(CancellationToken cancellationToken)
    {
        if (!CanCheckOnline)
        {
            return (false, null);
        }

        await using var db = dbFactory.CreateDbContext();
        var settings = await ReadSettingsAsync(db, cancellationToken);
        if (!settings.AutomaticCheck || (settings.LastCheckUtc is { } last && last <= Now && Now - last < AutomaticInterval))
        {
            return (false, null);
        }

        // Noted first: without internet the program does not try again every few minutes.
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.UpdateLastCheckUtc, AppSettingsStore.Format(Now), Now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var text = await source.ReadManifestAsync(new Uri(environment.ManifestUrl!), cancellationToken);
        var verification = verifier.Verify(text);
        if (verification.Manifest is not { } manifest)
        {
            logger.LogWarning("The published update description was refused by the automatic check");
            return (false, null);
        }

        var offer = await AssessAsync(manifest, text, localFolder: null, cancellationToken);
        return (true, offer.IsNewer && manifest.BrandId == environment.BrandId ? offer : null);
    }

    /// <summary>"Install from a file": the .apexupdate file with the setup file beside it (USB drive, WhatsApp, e-mail).</summary>
    public async Task<UpdateOffer> OpenFileAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.UpdatesManage, cancellationToken);
        if (!IsSetUp)
        {
            throw new AppValidationException(NotSetUpMessage);
        }

        var file = new FileInfo(path);
        if (!file.Exists || file.Length > SignedUpdate.MaxLength)
        {
            throw new AppValidationException("This is not an update file. Choose the .apexupdate file you received from support.");
        }

        return await OfferAsync(db, actor.Session, await File.ReadAllTextAsync(path, cancellationToken), file.DirectoryName, cancellationToken);
    }

    /// <summary>
    /// Installs an update the person has read about and confirmed. When this returns, setup is running and the program
    /// must close. It throws, with everything unchanged, when any check or the backup fails.
    /// </summary>
    public async Task<UpdateMarker> InstallAsync(UpdateOffer offer, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(offer);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.UpdatesManage, cancellationToken);

        // Nothing the screen kept is trusted: the signed text is checked and compared with this shop again.
        var current = await OfferAsync(db, actor.Session, offer.SignedText, offer.LocalFolder, cancellationToken);
        if (!current.CanInstall)
        {
            throw new AppValidationException(current.Blocker ?? $"Version {current.Manifest.Version} is not newer than the installed version {environment.CurrentVersion}.");
        }

        var manifest = current.Manifest;
        Directory.CreateDirectory(environment.Folder);
        var package = Path.Combine(environment.Folder, manifest.PackageFile);
        await FetchAsync(current, package, progress, cancellationToken);

        // The file stays open, without sharing for writing or deleting, from the check until setup has started:
        // what was checked is what runs.
        await using var locked = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!await MatchesAsync(locked, manifest, cancellationToken))
        {
            await locked.DisposeAsync();
            File.Delete(package);
            await RefuseAsync(db, actor.Session, manifest.Version, "The setup file does not match its signed checksum.", cancellationToken);
            throw new AppValidationException(ChangedPackageMessage);
        }

        var backup = await backups.CreatePreUpdateBackupAsync(actor.Session.UserId, cancellationToken);
        var marker = new UpdateMarker(environment.CurrentVersion, manifest.Version, backup.Path, Now, actor.Session.Username);
        await File.WriteAllTextAsync(environment.MarkerFile, JsonSerializer.Serialize(marker), cancellationToken);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.UpdateStarted, "Program", manifest.Version,
            $"Update from {marker.FromVersion} to {marker.ToVersion} started. Backup made before it: {Path.GetFileName(backup.Path)}.");
        await db.SaveChangesAsync(cancellationToken);
        try
        {
            launcher.Launch(package, environment.SetupLogFile);
        }
        catch (Exception ex)
        {
            File.Delete(environment.MarkerFile);
            AuditTrail.Record(db, Now, actor.Session, AuditActions.UpdateNotInstalled, "Program", manifest.Version, "Setup did not start. Nothing was changed.");
            await db.SaveChangesAsync(CancellationToken.None);
            if (ex is AppValidationException)
            {
                throw;
            }

            logger.LogError(ex, "The setup of an update could not be started");
            throw new AppValidationException("Setup could not be started. Nothing was changed; you can go on working.", ex);
        }

        logger.LogInformation("Setup of version {Version} was started; the program closes now", manifest.Version);
        return marker;
    }

    /// <summary>
    /// At start-up, after the database was opened: says whether the last update worked. The backup made before the update
    /// is kept either way; the setup files are removed.
    /// </summary>
    public async Task<UpdateOutcome?> ReviewLastUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(environment.MarkerFile))
        {
            return null;
        }

        var marker = ReadMarker(environment.MarkerFile);
        File.Delete(environment.MarkerFile);
        if (marker is null)
        {
            logger.LogWarning("The note about the last update could not be read");
            return null;
        }

        var succeeded = marker.ToVersion == environment.CurrentVersion;
        var message = succeeded
            ? $"The program was updated from version {marker.FromVersion} to {marker.ToVersion}. Your data was backed up first:\n{marker.BackupPath}"
            : $"The update to version {marker.ToVersion} was not completed. You are still using version {environment.CurrentVersion} and your data is unchanged. " +
              "You can try again from Help and Support → Updates.";
        await using var db = dbFactory.CreateDbContext();
        AuditTrail.Record(db, Now, (Guid?)null, BackupService.SystemUsername, succeeded ? AuditActions.UpdateInstalled : AuditActions.UpdateNotInstalled,
            "Program", marker.ToVersion, $"Update from {marker.FromVersion} to {marker.ToVersion}, started by {marker.StartedBy}: " +
            (succeeded ? "installed." : $"not completed; version {environment.CurrentVersion} is running."));
        await db.SaveChangesAsync(cancellationToken);
        RemoveSetupFiles();
        return new UpdateOutcome(succeeded, message);
    }

    /// <summary>
    /// What to tell the person when the program cannot start right after an update (the database step failed). The note is
    /// kept, so the message appears until the program starts again. Null when no update was running.
    /// </summary>
    public static string? RecoveryAdvice(string markerFile) => File.Exists(markerFile) && ReadMarker(markerFile) is { } marker
        ? $"The program was being updated from version {marker.FromVersion} to {marker.ToVersion}. Your data was saved before the update:\n{marker.BackupPath}\n\n" +
          "Do not delete anything. Start the program once more. If it still does not start, install the previous version again with its setup file, or contact support."
        : null;

    private async Task<UpdateSettings> ReadSettingsAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var values = await AppSettingsStore.ReadAsync(db, [AppSettingKeys.UpdateAutomaticCheck, AppSettingKeys.UpdateLastCheckUtc], cancellationToken);
        var chosen = values.GetValueOrDefault(AppSettingKeys.UpdateAutomaticCheck);
        return new UpdateSettings(chosen is null ? environment.AutomaticByDefault && CanCheckOnline : chosen == "true",
            AppSettingsStore.ParseUtc(values, AppSettingKeys.UpdateLastCheckUtc));
    }

    private async Task<UpdateOffer> OfferAsync(IAppDbContext db, AuthenticatedUser user, string text, string? localFolder, CancellationToken cancellationToken)
    {
        var verification = verifier.Verify(text);
        if (verification.Manifest is { } manifest && manifest.BrandId == environment.BrandId)
        {
            return await AssessAsync(manifest, text, localFolder, cancellationToken);
        }

        var problem = verification.Problem ?? "This update is for another shop's edition of the program. It was not installed.";
        await RefuseAsync(db, user, verification.Manifest?.Version, problem, cancellationToken);
        throw new AppValidationException(problem);
    }

    private async Task<UpdateOffer> AssessAsync(UpdateManifest manifest, string signedText, string? localFolder, CancellationToken cancellationToken)
    {
        var installed = UpdateManifest.ParseVersion(environment.CurrentVersion)
            ?? throw new InvalidOperationException($"The program's version '{environment.CurrentVersion}' is not valid.");
        var isNewer = UpdateManifest.ParseVersion(manifest.Version)! > installed;
        var applied = await database.GetAppliedMigrationsAsync(cancellationToken);
        var blocker = !isNewer ? null
            : installed < UpdateManifest.ParseVersion(manifest.MinimumVersion)!
                ? $"This update needs at least version {manifest.MinimumVersion}. You have {environment.CurrentVersion}. Install the versions in between first; support can help."
            : applied.Except(manifest.Migrations, StringComparer.Ordinal).Any()
                ? "This update cannot take over this shop's data: the data has changes the update does not know. Contact support."
            : null;
        return new UpdateOffer(manifest, signedText, localFolder, manifest.Migrations.Except(applied, StringComparer.Ordinal).Count(), isNewer, blocker);
    }

    /// <summary>
    /// Copies the setup file from the update's folder, or downloads it. A complete earlier download is used again (then it
    /// returns false).
    /// </summary>
    private async Task<bool> FetchAsync(UpdateOffer offer, string package, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await Downloading.WaitAsync(cancellationToken);
        try
        {
            return await FetchOneAsync(offer, package, progress, cancellationToken);
        }
        finally
        {
            Downloading.Release();
        }
    }

    private async Task<bool> FetchOneAsync(UpdateOffer offer, string package, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var manifest = offer.Manifest;
        if (File.Exists(package))
        {
            await using var earlier = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (await MatchesAsync(earlier, manifest, cancellationToken))
            {
                return false;
            }
        }

        try
        {
            await using var destination = new FileStream(package, FileMode.Create, FileAccess.Write, FileShare.None);
            if (offer.LocalFolder is { } folder)
            {
                var beside = Path.Combine(folder, manifest.PackageFile);
                if (!File.Exists(beside))
                {
                    throw new AppValidationException($"The setup file {manifest.PackageFile} is missing. Keep it in the same folder as the update file, then try again.");
                }

                await using var original = new FileStream(beside, FileMode.Open, FileAccess.Read, FileShare.Read);
                await original.CopyToAsync(destination, cancellationToken);
            }
            else
            {
                var address = manifest.PackageUrl ?? throw new AppValidationException("This update cannot be downloaded. Ask support for the update file.");
                await source.DownloadAsync(new Uri(address), destination, manifest.PackageSize, progress, cancellationToken);
            }
        }
        catch
        {
            File.Delete(package);
            throw;
        }

        return true;
    }

    private static async Task<bool> MatchesAsync(FileStream file, UpdateManifest manifest, CancellationToken cancellationToken)
    {
        if (file.Length != manifest.PackageSize)
        {
            return false;
        }

        file.Position = 0;
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken)) == manifest.PackageSha256;
    }

    private async Task RefuseAsync(IAppDbContext db, AuthenticatedUser user, string? version, string reason, CancellationToken cancellationToken)
    {
        AuditTrail.Record(db, Now, user, AuditActions.UpdateRejected, "Program", version, reason);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static UpdateMarker? ReadMarker(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<UpdateMarker>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void RemoveSetupFiles(string? except = null)
    {
        foreach (var file in Directory.EnumerateFiles(environment.Folder, "*.exe").Where(f => !string.Equals(Path.GetFileName(f), except, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Setup may still be closing; the file is removed after the next update.
                logger.LogInformation(ex, "A setup file could not be removed yet");
            }
        }
    }
}

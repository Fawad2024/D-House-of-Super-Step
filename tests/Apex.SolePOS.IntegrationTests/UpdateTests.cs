using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Application.Support;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.SystemData;
using Apex.SolePOS.LicenseGenerator;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using ProductInfo = Apex.SolePOS.Application.Common.ProductInfo;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>Program updates and support diagnostics against a real database, with a throwaway signing key and a setup file that is never run.</summary>
public sealed class UpdateTests
{
    private const string KeyId = "test-updates";
    private const string Brand = "test-shop";
    private const string ManifestUrl = "https://updates.example.com/latest.apexupdate";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class FakeSource : IUpdateSource
    {
        public string? Manifest { get; set; }
        public byte[] Package { get; set; } = [];
        public int ManifestReads { get; private set; }
        public int Downloads { get; private set; }

        public Task<string> ReadManifestAsync(Uri address, CancellationToken cancellationToken = default)
        {
            ManifestReads++;
            return Manifest is null ? throw new AppValidationException("offline") : Task.FromResult(Manifest);
        }

        public async Task DownloadAsync(Uri address, Stream destination, long size, IProgress<double>? progress, CancellationToken cancellationToken = default)
        {
            Downloads++;
            await destination.WriteAsync(Package, cancellationToken);
        }
    }

    private sealed class FakeLauncher : IUpdateLauncher
    {
        public List<byte[]> Launched { get; } = [];
        public bool WasLocked { get; private set; }
        public Exception? Fail { get; set; }

        public void Launch(string setupFile, string logFile)
        {
            if (Fail is not null)
            {
                throw Fail;
            }

            // The checked file cannot be replaced or changed while it is being started.
            WasLocked = Throws(() => File.WriteAllText(setupFile, "evil")) && Throws(() => File.Delete(setupFile));
            using var file = new FileStream(setupFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var copy = new MemoryStream();
            file.CopyTo(copy);
            Launched.Add(copy.ToArray());
        }

        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (IOException)
            {
                return true;
            }
        }
    }

    private sealed class Shop : IAsyncDisposable
    {
        public required TestHost Host { get; init; }
        public required ECDsa Key { get; init; }
        public FakeSource Source { get; } = new();
        public FakeLauncher Launcher { get; } = new();
        public byte[] Package { get; } = RandomNumberGenerator.GetBytes(4096);
        public string Folder => Path.Combine(Host.Directory, "Updates");
        public UpdateManager Updates => As("1.0.0");

        public UpdateManager As(string version, string? url = ManifestUrl, bool automatic = false) => ActivatorUtilities.CreateInstance<UpdateManager>(Host.Services,
            new UpdateVerifier(new Dictionary<string, string> { [KeyId] = Key.ExportSubjectPublicKeyInfoPem() }),
            new UpdateEnvironment(Brand, version, url, Folder, automatic), Source, Launcher);

        public static async Task<Shop> CreateAsync()
        {
            var host = await TestHost.CreateAsync();
            await host.SetUpAndSignInAsAdminAsync();
            return new Shop { Host = host, Key = ECDsa.Create(ECCurve.NamedCurves.nistP256) };
        }

        public async Task<string> SignAsync(Func<UpdateManifest, UpdateManifest>? change = null)
        {
            var steps = await Host.Get<IDatabaseBackup>().GetAppliedMigrationsAsync(Token);
            var manifest = new UpdateManifest(UpdateManifest.CurrentFormat, UpdateManifest.UpdateKind, ProductInfo.EngineName, Brand, "1.1.0", new DateOnly(2026, 12, 13),
                "1.0.0", "Setup-1.1.0.exe", "https://updates.example.com/Setup-1.1.0.exe", Package.Length, Convert.ToHexStringLower(SHA256.HashData(Package)),
                [.. steps, "20270101000000_Next"], ["Faster search"], "Apex");
            return UpdateSigner.Sign(change?.Invoke(manifest) ?? manifest, KeyId, Key).ToText();
        }

        public async Task PublishAsync(Func<UpdateManifest, UpdateManifest>? change = null)
        {
            Source.Manifest = await SignAsync(change);
            Source.Package = Package;
        }

        public async Task<List<string>> AuditAsync(string action)
        {
            await using var db = Host.CreateDbContext();
            return await db.AuditLogs.Where(a => a.Action == action).Select(a => a.Details!).ToListAsync(Token);
        }

        public bool NothingStarted => Launcher.Launched.Count == 0 && !File.Exists(Path.Combine(Folder, UpdateEnvironment.MarkerFileName));

        public async ValueTask DisposeAsync()
        {
            Key.Dispose();
            await Host.DisposeAsync();
        }
    }

    [Fact]
    public async Task An_update_is_checked_backed_up_started_and_confirmed_at_the_next_start()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.PublishAsync();
        var offer = await shop.Updates.CheckOnlineAsync(Token);
        Assert.True(offer.CanInstall);
        Assert.Equal(1, offer.DatabaseSteps);
        Assert.Equal(["Faster search"], offer.Manifest.Notes);
        Assert.Equal(0, shop.Source.Downloads);   // looking never downloads

        var marker = await shop.Updates.InstallAsync(offer, cancellationToken: Token);
        Assert.Equal(shop.Package, Assert.Single(shop.Launcher.Launched));
        Assert.True(shop.Launcher.WasLocked);
        Assert.True(File.Exists(marker.BackupPath));
        Assert.Contains(BackupService.PreUpdateFolderName, marker.BackupPath, StringComparison.Ordinal);
        await using (var db = shop.Host.CreateDbContext())
        {
            Assert.True(await db.BackupHistories.AnyAsync(b => b.Kind == BackupKind.BeforeUpgrade && b.Succeeded && b.FilePath == marker.BackupPath, Token));
        }

        Assert.Contains(marker.BackupPath, UpdateManager.RecoveryAdvice(Path.Combine(shop.Folder, UpdateEnvironment.MarkerFileName)), StringComparison.Ordinal);
        var outcome = await shop.As("1.1.0").ReviewLastUpdateAsync(Token);
        Assert.True(outcome!.Succeeded);
        Assert.Null(await shop.As("1.1.0").ReviewLastUpdateAsync(Token));   // told once
        Assert.Empty(Directory.GetFiles(shop.Folder, "*.exe"));
        Assert.True(File.Exists(marker.BackupPath));
        Assert.Single(await shop.AuditAsync(AuditActions.UpdateStarted));
        Assert.Single(await shop.AuditAsync(AuditActions.UpdateInstalled));
    }

    [Fact]
    public async Task A_changed_setup_file_is_never_started()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.PublishAsync();
        var offer = await shop.Updates.CheckOnlineAsync(Token);
        shop.Source.Package = [.. shop.Package[..^1], (byte)(shop.Package[^1] ^ 1)];   // same size, one bit different
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.InstallAsync(offer, cancellationToken: Token));
        shop.Source.Package = shop.Package[..100];
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.InstallAsync(offer, cancellationToken: Token));
        Assert.True(shop.NothingStarted);
        Assert.Empty(Directory.GetFiles(shop.Folder, "*.exe"));
        Assert.Equal(2, (await shop.AuditAsync(AuditActions.UpdateRejected)).Count);

        // Something left in the folder beforehand is not trusted either: it is replaced by the right file.
        await File.WriteAllTextAsync(Path.Combine(shop.Folder, "Setup-1.1.0.exe"), "evil", Token);
        shop.Source.Package = shop.Package;
        await shop.Updates.InstallAsync(offer, cancellationToken: Token);
        Assert.Equal(shop.Package, Assert.Single(shop.Launcher.Launched));
    }

    [Fact]
    public async Task Unsigned_foreign_old_and_unsuitable_updates_are_refused()
    {
        await using var shop = await Shop.CreateAsync();
        shop.Source.Manifest = (await shop.SignAsync()).Replace("\"payload\": \"", "\"payload\": \"AAAA", StringComparison.Ordinal);
        Assert.Equal(UpdateVerifier.TamperedMessage, (await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.CheckOnlineAsync(Token))).Message);
        await shop.PublishAsync(m => m with { BrandId = "another-shop" });
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.CheckOnlineAsync(Token));
        Assert.Equal(2, (await shop.AuditAsync(AuditActions.UpdateRejected)).Count);

        foreach (var change in new Func<UpdateManifest, UpdateManifest>[]
                 {
                     m => m with { Version = "1.0.0" },                                   // the same version
                     m => m with { Version = "0.9.0", MinimumVersion = "0.9.0" },         // older: never go back
                     m => m with { Version = "3.0.0", MinimumVersion = "2.0.0" },         // needs a version in between
                     m => m with { Migrations = [.. m.Migrations.Skip(1)] },              // does not know this data
                 })
        {
            await shop.PublishAsync(change);
            var offer = await shop.Updates.CheckOnlineAsync(Token);
            Assert.False(offer.CanInstall);

            // Even if a screen claimed otherwise.
            await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.InstallAsync(offer with { IsNewer = true, Blocker = null }, cancellationToken: Token));
        }

        Assert.True(shop.NothingStarted);
        Assert.Equal(0, shop.Source.Downloads);
    }

    [Fact]
    public async Task An_update_can_come_from_a_usb_drive()
    {
        await using var shop = await Shop.CreateAsync();
        var usb = Directory.CreateDirectory(Path.Combine(shop.Host.Directory, "usb")).FullName;
        var file = Path.Combine(usb, "Setup-1.1.0.apexupdate");
        await File.WriteAllTextAsync(file, await shop.SignAsync(m => m with { PackageUrl = null }), Token);
        var offer = await shop.As("1.0.0", url: null).OpenFileAsync(file, Token);
        Assert.Contains("missing", (await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.InstallAsync(offer, cancellationToken: Token))).Message, StringComparison.Ordinal);
        Assert.True(shop.NothingStarted);
        await File.WriteAllBytesAsync(Path.Combine(usb, "Setup-1.1.0.exe"), shop.Package, Token);
        await shop.Updates.InstallAsync(offer, cancellationToken: Token);
        Assert.Equal(shop.Package, Assert.Single(shop.Launcher.Launched));
        Assert.Equal(0, shop.Source.Downloads + shop.Source.ManifestReads);
    }

    [Fact]
    public async Task Without_a_backup_nothing_is_installed()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.PublishAsync();
        var offer = await shop.Updates.CheckOnlineAsync(Token);
        await File.WriteAllTextAsync(Path.Combine(shop.Host.Directory, BackupService.PreUpdateFolderName), "a file where the folder should be", Token);
        Assert.Contains("backup", (await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.InstallAsync(offer, cancellationToken: Token))).Message, StringComparison.Ordinal);
        Assert.True(shop.NothingStarted);
        Assert.Empty(await shop.AuditAsync(AuditActions.UpdateStarted));
    }

    [Fact]
    public async Task A_setup_that_does_not_start_or_finish_leaves_the_old_version_in_use()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.PublishAsync();
        var offer = await shop.Updates.CheckOnlineAsync(Token);
        shop.Launcher.Fail = new AppValidationException("Windows was not given permission");
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.InstallAsync(offer, cancellationToken: Token));
        Assert.True(shop.NothingStarted);
        Assert.Null(await shop.Updates.ReviewLastUpdateAsync(Token));
        Assert.Single(await shop.AuditAsync(AuditActions.UpdateNotInstalled));

        shop.Launcher.Fail = null;
        await shop.Updates.InstallAsync(offer, cancellationToken: Token);
        var outcome = await shop.Updates.ReviewLastUpdateAsync(Token);   // still 1.0.0 at the next start
        Assert.False(outcome!.Succeeded);
        Assert.Contains("unchanged", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(2, (await shop.AuditAsync(AuditActions.UpdateNotInstalled)).Count);
    }

    [Fact]
    public async Task The_daily_check_is_off_until_switched_on_and_only_looks()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.PublishAsync();
        Assert.False((await shop.Updates.GetSettingsAsync(Token)).AutomaticCheck);
        Assert.Null(await shop.Updates.CheckAutomaticallyAsync(Token));
        Assert.Equal(0, shop.Source.ManifestReads);

        await shop.Updates.SetAutomaticCheckAsync(true, Token);
        Assert.Single(await shop.AuditAsync(AuditActions.UpdateCheckChanged));
        shop.Host.Session.SignOut();
        Assert.Equal("1.1.0", (await shop.Updates.CheckAutomaticallyAsync(Token))!.Manifest.Version);
        Assert.Null(await shop.Updates.CheckAutomaticallyAsync(Token));   // once a day
        Assert.Equal(1, shop.Source.ManifestReads);
        shop.Host.Clock.Advance(TimeSpan.FromHours(25));
        shop.Source.Manifest = null;
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Updates.CheckAutomaticallyAsync(Token));
        Assert.Null(await shop.Updates.CheckAutomaticallyAsync(Token));   // no internet: tomorrow again
        Assert.Equal(0, shop.Source.Downloads);
        Assert.True(shop.NothingStarted);
    }

    [Fact]
    public async Task A_new_version_is_downloaded_by_itself_and_waits_for_a_person()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.PublishAsync();
        var updates = shop.As("1.0.0", automatic: true); // as the brand pack says, before anybody chose
        Assert.True((await updates.GetSettingsAsync(Token)).AutomaticCheck);
        var update = await updates.PrepareAutomaticallyAsync(Token);
        Assert.True(update!.Ready);
        Assert.Equal(shop.Package, await File.ReadAllBytesAsync(Path.Combine(shop.Folder, "Setup-1.1.0.exe"), Token));
        Assert.Single(await shop.AuditAsync(AuditActions.UpdateDownloaded));
        Assert.True(shop.NothingStarted);

        // After a restart and without internet it is still ready, and it is not downloaded again.
        shop.Source.Manifest = null;
        Assert.True((await shop.As("1.0.0", automatic: true).PrepareAutomaticallyAsync(Token))!.Ready);
        shop.Host.Clock.Advance(TimeSpan.FromHours(25));
        update = await shop.As("1.0.0", automatic: true).PrepareAutomaticallyAsync(Token);
        Assert.True(update!.Ready);
        await updates.InstallAsync(update.Offer, cancellationToken: Token);
        Assert.Equal(shop.Package, Assert.Single(shop.Launcher.Launched));
        Assert.Equal(1, shop.Source.Downloads);
        Assert.True((await shop.As("1.1.0").ReviewLastUpdateAsync(Token))!.Succeeded);
        Assert.Null(await shop.As("1.1.0", automatic: true).PrepareAutomaticallyAsync(Token));

        // Switched off, it neither looks nor downloads.
        await updates.SetAutomaticCheckAsync(false, Token);
        shop.Host.Clock.Advance(TimeSpan.FromHours(25));
        var reads = shop.Source.ManifestReads;
        Assert.Null(await updates.PrepareAutomaticallyAsync(Token));
        Assert.Equal(reads, shop.Source.ManifestReads);
    }

    [Fact]
    public async Task A_wrong_or_withdrawn_download_is_never_offered()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.PublishAsync();
        var updates = shop.As("1.0.0", automatic: true);
        var setup = Path.Combine(shop.Folder, "Setup-1.1.0.exe");
        shop.Source.Package = [.. shop.Package[..^1], (byte)(shop.Package[^1] ^ 1)];
        Assert.Null(await updates.PrepareAutomaticallyAsync(Token));
        Assert.False(File.Exists(setup));
        Assert.Null(await updates.PrepareAutomaticallyAsync(Token));
        Assert.Equal(1, shop.Source.Downloads); // not over and over: tomorrow again

        shop.Source.Package = shop.Package;
        shop.Host.Clock.Advance(TimeSpan.FromHours(25));
        Assert.True((await updates.PrepareAutomaticallyAsync(Token))!.Ready);
        await File.WriteAllTextAsync(setup, "evil", Token); // changed on this computer: fetched again
        Assert.True((await updates.PrepareAutomaticallyAsync(Token))!.Ready);
        Assert.Equal(shop.Package, await File.ReadAllBytesAsync(setup, Token));

        await shop.PublishAsync(m => m with { Version = "1.0.0" }); // the developer took the version back
        shop.Host.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Null(await updates.PrepareAutomaticallyAsync(Token));
        Assert.False(File.Exists(setup));

        await shop.PublishAsync(m => m with { Version = "3.0.0", MinimumVersion = "2.0.0" }); // told, but not downloaded
        shop.Host.Clock.Advance(TimeSpan.FromHours(25));
        var downloads = shop.Source.Downloads;
        Assert.False((await updates.PrepareAutomaticallyAsync(Token))!.Ready);
        Assert.Equal(downloads, shop.Source.Downloads);
        Assert.True(shop.NothingStarted);
    }

    [Fact]
    public async Task Only_people_with_the_permission_can_check_or_install()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.PublishAsync();
        var offer = await shop.Updates.CheckOnlineAsync(Token);
        var roles = await shop.Host.Get<UserManagementService>().GetRolesAsync(Token);
        await shop.Host.CreateAndSignInAsync("manager1", roles.Single(r => r.Name == SystemRoles.Manager).Id);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Updates.GetSettingsAsync(Token));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Updates.SetAutomaticCheckAsync(true, Token));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Updates.CheckOnlineAsync(Token));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Updates.OpenFileAsync("x", Token));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Updates.InstallAsync(offer, cancellationToken: Token));
        Assert.True(shop.NothingStarted);
    }

    [Fact]
    public async Task Diagnostics_show_the_state_to_everyone_but_a_package_needs_permission()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.Get<BackupService>().BackupNowAsync(host.BackupFolder, Token);
        var state = await host.Get<DiagnosticsService>().PrepareSupportPackageAsync(Token);
        Assert.True(state.DatabaseChecked);
        Assert.Null(state.DatabaseProblem);
        Assert.True(state.DatabaseSizeBytes > 0);
        Assert.NotNull(state.LastBackupUtc);
        Assert.Equal(ProductInfo.Version, state.ProgramVersion);
        await using (var db = host.CreateDbContext())
        {
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.SupportPackagePrepared, Token));
        }

        // No people, no shop, no folders in it.
        var text = System.Text.Json.JsonSerializer.Serialize(state);
        Assert.All(new[] { TestHost.AdminUsername + "\"", "Shop Owner", "Airport Road", host.Directory }, s => Assert.DoesNotContain(s, text, StringComparison.OrdinalIgnoreCase));

        var roles = await host.Get<UserManagementService>().GetRolesAsync(Token);
        await host.CreateAndSignInAsync("cashier1", roles.Single(r => r.Name == SystemRoles.Cashier).Id);
        Assert.False((await host.Get<DiagnosticsService>().GetAsync(Token)).DatabaseChecked);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<DiagnosticsService>().PrepareSupportPackageAsync(Token));
        host.Session.SignOut();
        await Assert.ThrowsAnyAsync<PermissionDeniedException>(() => host.Get<DiagnosticsService>().GetAsync(Token));
    }

    [Fact]
    public async Task A_failed_data_upgrade_puts_everything_back()
    {
        await using var host = await TestHost.CreateAsync(initialize: false);
        const string before = "20261222072933_AuditDetails";
        await using (var db = host.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(before, Token);

            // The step after the next one creates an index of this name, so it fails after one step has already been saved.
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX \"IX_Licenses_IsActive\" ON \"Licenses\" (\"IsActive\");", Token);
        }

        SqliteConnection.ClearAllPools();
        var problem = await Assert.ThrowsAsync<AppValidationException>(() => host.Get<IDatabaseInitializer>().InitializeAsync(Token));
        Assert.Contains("put back", problem.Message, StringComparison.Ordinal);
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal(before, (await db.Database.GetAppliedMigrationsAsync(Token)).Last());
        }

        // With the cause removed, the next start upgrades normally.
        await using (var db = host.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("DROP INDEX \"IX_Licenses_IsActive\";", Token);
        }

        await host.Get<IDatabaseInitializer>().InitializeAsync(Token);
        await using (var db = host.CreateDbContext())
        {
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(Token));
        }
    }

    [Fact]
    public async Task An_older_program_does_not_touch_newer_data()
    {
        await using var host = await TestHost.CreateAsync();
        await using (var db = host.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("INSERT INTO \"__EFMigrationsHistory\" VALUES ('20990101000000_Future', '99.0');", Token);
        }

        var problem = await Assert.ThrowsAsync<AppValidationException>(() => host.Get<IDatabaseInitializer>().InitializeAsync(Token));
        Assert.Contains("newer version", problem.Message, StringComparison.Ordinal);
    }
}

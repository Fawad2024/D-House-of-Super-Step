using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.SystemData;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Persistence;

/// <summary>
/// Brings the database up to date on every start: applies pending migrations (each provider has its own set), turns
/// on SQLite's write-ahead log, and synchronises the reference data the code depends on: the permission list and the
/// built-in roles. No business data is ever seeded.
/// </summary>
public sealed class DatabaseInitializer(
    AppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    ILogger<DatabaseInitializer> logger,
    IDatabaseBackup? databaseBackup = null,
    IDatabaseRestore? databaseRestore = null) : IDatabaseInitializer
{
    /// <summary>Folder, next to the database file, that receives the copy made before an upgrade.</summary>
    public const string UpgradeBackupFolderName = "UpgradeBackups";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateContext();
        await RefuseNewerDataAsync(db, cancellationToken);
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        string? upgradeBackup = null;
        var startedUtc = timeProvider.GetUtcNow().UtcDateTime;
        if (pending.Count > 0)
        {
            logger.LogInformation("Applying {Count} database migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
            upgradeBackup = await BackupBeforeUpgradeAsync(db, startedUtc, cancellationToken);

            // Only when something is pending: MigrateAsync takes the migration lock and compares the model even when
            // there is nothing to do, which costs about a second at every start.
            try
            {
                await db.Database.MigrateAsync(cancellationToken);
            }
            catch (Exception ex) when (upgradeBackup is not null && databaseRestore is not null && ex is not OperationCanceledException)
            {
                await PutBackAsync(db, databaseRestore, upgradeBackup, ex);
                throw new AppValidationException("The shop's data could not be updated for this version. It was put back exactly as it was before; nothing is lost. " +
                    $"Contact support. A copy is also kept in {upgradeBackup}.", ex);
            }
        }
        if (db.Provider == DatabaseProvider.Sqlite)
        {
            // Persistent setting of the database file: readers do not block the writer and a crash cannot corrupt it.
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
        }

        await SyncPermissionsAsync(db, cancellationToken);
        await SeedRolesAsync(db, cancellationToken);
        await EnsureOwnerAsync(db, cancellationToken);
        if (await db.Organizations.OrderBy(o => o.CreatedAtUtc).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(cancellationToken) is { } organizationId)
        {
            // Databases set up before product management get the default categories once.
            await CatalogDefaults.ApplyDefaultCategoriesAsync(db, organizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
            await CatalogDefaults.ApplyDefaultCollectionsAsync(db, organizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
            await EnsureDefaultWarehousesAsync(db, cancellationToken);

            // The accounts stock postings use (reference data, like the roles).
            await Application.Inventory.SystemAccountSeeder.EnsureAsync(db, organizationId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await CatalogDefaults.ApplyDefaultExpenseCategoriesAsync(db, organizationId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await Application.Accounts.OpeningMoneyAccounts.LinkBankAccountsAsync(db, organizationId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await PostEarlierOpeningBalancesAsync(db, cancellationToken);
            await Application.Accounts.FiscalCalendar.EnsureCoveringAsync(db, organizationId,
                DateOnly.FromDateTime(displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime)), cancellationToken);
            await ExpirePointsAsync(db, organizationId, cancellationToken);
        }

        if (db.Provider == DatabaseProvider.Sqlite)
        {
            // SQLite only chooses the right index when it knows roughly what is in each table; without this, one figure of the
            // dashboard took half a minute in a shop with a million sale lines. Only tables that are new or have grown
            // tenfold since the last time are counted, so almost every start does nothing here. The count is complete: a
            // sample guesses badly where a few values (one branch, one stock location) have almost all rows.
            await db.Database.ExecuteSqlRawAsync("PRAGMA analysis_limit=0; PRAGMA optimize=0x10002;", cancellationToken);
        }

        if (upgradeBackup is not null)
        {
            // Read as a stream: the copy of a shop with many years of sales can be larger than the memory.
            string hash;
            await using (var file = File.OpenRead(upgradeBackup))
            {
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
            }

            db.BackupHistories.Add(new BackupHistory(BackupKind.BeforeUpgrade, startedUtc, timeProvider.GetUtcNow().UtcDateTime, succeeded: true,
                upgradeBackup, new FileInfo(upgradeBackup).Length, hash, userId: null, errorMessage: null));
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// An older program must not write into data that a newer version has already changed (for example after going back
    /// to the previous version). It stops before touching anything and says what to do.
    /// </summary>
    private static async Task RefuseNewerDataAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        if ((await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Any(m => !known.Contains(m)))
        {
            throw new AppValidationException("The shop's data was already used with a newer version of this program, so this older version does not open it. " +
                "Install the newest version. To go back to the older version, the data must be restored from the backup made before the update; support can help.");
        }
    }

    /// <summary>A failed upgrade may have finished some of its steps: the copy made just before it is put back whole.</summary>
    private async Task PutBackAsync(AppDbContext db, IDatabaseRestore restore, string upgradeBackup, Exception reason)
    {
        logger.LogError(reason, "Upgrading the database failed; putting back the copy made before it");
        await db.Database.CloseConnectionAsync();
        await restore.RestoreAsync(upgradeBackup, CancellationToken.None);
    }

    /// <summary>
    /// Opening stock entered before stock accounting, and the opening cash and bank balances of shops set up before the
    /// accounts module, get their accounts entries once, in one transaction. A closed accounting month stops it (logged;
    /// the accountant decides), and the start continues.
    /// </summary>
    private async Task PostEarlierOpeningBalancesAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var posted = await Application.Inventory.OpeningStockAccounts.PostMissingAsync(db, timeProvider.GetUtcNow().UtcDateTime, cancellationToken)
                + await Application.Accounts.OpeningMoneyAccounts.PostMissingAsync(db, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
            if (posted == 0)
            {
                return;
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Posted the accounts entries of {Count} earlier opening balance(s)", posted);
        }
        catch (Application.Common.AppValidationException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            logger.LogWarning("The accounts entries of earlier opening balances were not posted: {Reason}", ex.Message);
        }
    }

    /// <summary>
    /// Loyalty points that were not used in time are taken off at each start. Another computer doing the same at this
    /// moment, or a closed accounting month, only postpones it: expired points cannot be used in any case.
    /// </summary>
    private async Task ExpirePointsAsync(AppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var now = timeProvider.GetUtcNow().UtcDateTime;
            var points = await Application.Customers.LoyaltyExpiry.RunAsync(db, organizationId, DateOnly.FromDateTime(displayTimeZone.ToLocal(now)), now, cancellationToken);
            if (points > 0)
            {
                await transaction.CommitAsync(cancellationToken);
                logger.LogInformation("{Points} loyalty point(s) expired", points);
            }
        }
        catch (Exception ex) when (ex is Application.Common.AppValidationException or DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            logger.LogWarning(ex, "Expired loyalty points were not taken off now; the next start tries again");
        }
    }

    /// <summary>
    /// Every branch needs a default stock location for stock to be entered. Setup creates it, but shops set up before
    /// setup asked for one have none: they get "Main Store" once (a place, not a transaction).
    /// </summary>
    private async Task EnsureDefaultWarehousesAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var withDefault = await db.Warehouses.IgnoreQueryFilters().Where(w => w.IsDefault).Select(w => w.BranchId).ToListAsync(cancellationToken);
        var branches = await db.Branches.Where(b => !withDefault.Contains(b.Id)).Select(b => new { b.Id, b.Name }).ToListAsync(cancellationToken);
        foreach (var branch in branches)
        {
            db.Warehouses.Add(new Warehouse(branch.Id, Warehouse.DefaultName, isDefault: true));
            logger.LogInformation("Created the default stock location {Warehouse} for branch {Branch}", Warehouse.DefaultName, branch.Name);
        }
    }

    /// <summary>
    /// Copies an existing SQLite database before migrations change it, because upgrades are forward-only. Returns the
    /// copy's path, or null for a new database (nothing to protect) or another provider (the server's own backups apply).
    /// A failed copy stops the upgrade: the database is left untouched.
    /// </summary>
    private async Task<string?> BackupBeforeUpgradeAsync(AppDbContext db, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (databaseBackup is null || db.Provider != DatabaseProvider.Sqlite || !(await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Any())
        {
            return null;
        }

        var folder = Path.Combine(Path.GetDirectoryName(databaseBackup.DatabaseLocation) ?? ".", UpgradeBackupFolderName);
        var path = Path.Combine(folder, $"before-upgrade-{nowUtc:yyyyMMdd-HHmmss}-utc.db");
        for (var i = 2; File.Exists(path); i++)
        {
            path = Path.Combine(folder, $"before-upgrade-{nowUtc:yyyyMMdd-HHmmss}-utc-{i}.db");
        }

        await databaseBackup.BackupToAsync(path, check: true, cancellationToken);
        logger.LogInformation("Copied the database to {Path} before upgrading it", path);
        return path;
    }

    /// <summary>Makes the Permissions table match <see cref="Permissions.All"/> (grants of removed codes are dropped).</summary>
    private async Task SyncPermissionsAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var stored = await db.Permissions.ToListAsync(cancellationToken);
        foreach (var definition in Permissions.Definitions)
        {
            var permission = stored.SingleOrDefault(p => p.Code == definition.Code);
            if (permission is null)
            {
                db.Permissions.Add(new Permission(definition.Code, definition.Category, definition.Name));
            }
            else if (permission.Description != definition.Name || permission.Group != definition.Category)
            {
                permission.Describe(definition.Category, definition.Name);
            }
        }

        foreach (var removed in stored.Where(p => !Permissions.All.ContainsKey(p.Code)))
        {
            logger.LogInformation("Removing permission {Permission}, which this version no longer uses", removed.Code);
            db.Permissions.Remove(removed);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task SeedRolesAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var applied = await db.AppSettings.SingleOrDefaultAsync(s => s.Key == AppSettingKeys.DefaultPermissionsApplied, cancellationToken);
        var alreadyApplied = (applied?.Value ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);

        var roles = await db.Roles.Include(r => r.Permissions).ToListAsync(cancellationToken);
        foreach (var (name, defaults) in SystemRoles.DefaultPermissions)
        {
            var role = roles.SingleOrDefault(r => r.NormalizedName == Role.Normalize(name));
            if (role is null)
            {
                role = new Role(name, SystemRoles.Descriptions[name], isSystem: true);
                foreach (var permission in defaults)
                {
                    role.Grant(permission);
                }

                db.Roles.Add(role);
                logger.LogInformation("Created built-in role {Role}", name);
                continue;
            }

            // Upgrading a database from before role descriptions could be edited: the built-in roles get the
            // current descriptions (the old ones no longer match what the roles allow).
            if (applied is null && role.IsSystem && role.Description != SystemRoles.Descriptions[name])
            {
                role.Update(role.Name, SystemRoles.Descriptions[name]);
            }

            // A permission introduced by a newer version is granted to the built-in roles that have it by default,
            // once. Permissions an administrator later removes are not granted again.
            foreach (var permission in defaults.Where(p => !alreadyApplied.Contains(p) && !role.HasPermission(p)))
            {
                role.Grant(permission);
                logger.LogInformation("Granted new default permission {Permission} to built-in role {Role}", permission, name);
            }

            if (name == SystemRoles.Owner)
            {
                // The Owner always holds every permission.
                foreach (var permission in Permissions.All.Keys.Where(p => !role.HasPermission(p)))
                {
                    role.Grant(permission);
                }
            }
        }

        var allCodes = string.Join(',', Permissions.All.Keys.Order(StringComparer.Ordinal));
        if (applied is null)
        {
            db.AppSettings.Add(new AppSetting(AppSettingKeys.DefaultPermissionsApplied, allCodes, now));
        }
        else if (applied.Value != allCodes)
        {
            applied.SetValue(allCodes, now);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Databases from before the Owner role (and restored older backups) have their owner in the Administrator role.
    /// When nobody holds the Owner role yet, it goes to the earliest active administrator: the account created at
    /// first-run setup. Owners cannot be removed afterwards (the last active owner is protected), so this runs once.
    /// </summary>
    private async Task EnsureOwnerAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var ownerName = Role.Normalize(SystemRoles.Owner);
        var adminName = Role.Normalize(SystemRoles.Administrator);
        if (await db.UserRoles.AnyAsync(r => r.Role!.NormalizedName == ownerName, cancellationToken))
        {
            return;
        }

        var owner = await db.Users.Include(u => u.Roles)
            .Where(u => u.IsActive && u.Roles.Any(r => r.Role!.NormalizedName == adminName))
            .OrderBy(u => u.CreatedAtUtc).ThenBy(u => u.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (owner is null)
        {
            return;
        }

        // The Owner role includes everything the Administrator role allows, so it replaces it.
        var roles = await db.Roles.Where(r => r.NormalizedName == ownerName || r.NormalizedName == adminName).ToListAsync(cancellationToken);
        var ownerRole = roles.Single(r => r.NormalizedName == ownerName);
        var adminRole = roles.Single(r => r.NormalizedName == adminName);
        owner.SetRoles([.. owner.Roles.Select(r => r.RoleId).Where(id => id != adminRole.Id), ownerRole.Id]);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Gave the Owner role to {Username}, the first administrator", owner.Username);
    }
}

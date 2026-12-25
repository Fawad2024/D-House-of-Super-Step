using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Licensing;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.Application.Support;

/// <summary>
/// The state of the shop's data for the Help page and the support package. It holds no business data: no names, no
/// amounts, no counts of sales or customers, and no folder of the database.
/// </summary>
/// <param name="MigrationsInstalled">Schema steps in the database; <paramref name="LatestMigration"/> is the newest.</param>
/// <param name="DatabaseProblem">Result of the integrity check (only made for a support package); null when sound or not checked.</param>
public sealed record SystemDiagnostics(
    string ProgramVersion,
    string DatabaseProvider,
    long? DatabaseSizeBytes,
    int MigrationsInstalled,
    string? LatestMigration,
    bool DatabaseChecked,
    string? DatabaseProblem,
    DateTime? LastBackupUtc,
    bool LastBackupAttemptFailed,
    DateTime? NextAutomaticBackupUtc,
    string LicenseStatus,
    DateTime CheckedAtUtc);

/// <summary>The operations of <see cref="DiagnosticsService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IDiagnosticsService
{
    Task<SystemDiagnostics> GetAsync(CancellationToken cancellationToken = default);
    Task<SystemDiagnostics> PrepareSupportPackageAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the state of the data. Everyone signed in may see it on the Help page; preparing a support package needs
/// "Save support diagnostics" and is recorded. Nothing is sent: the person saves a file and decides what to do with it.
/// </summary>
public sealed class DiagnosticsService(IAppDbContextFactory dbFactory, IDatabaseBackup database, BackupService backups, LicenseGate licenses,
    IUserContext userContext, TimeProvider timeProvider, IDatabaseRestore? databaseCheck = null) : IDiagnosticsService
{
    public Task<SystemDiagnostics> GetAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        return ReadAsync(check: false, cancellationToken);
    }

    /// <summary>The same, with the database's integrity check, for the package.</summary>
    public async Task<SystemDiagnostics> PrepareSupportPackageAsync(CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SupportDiagnostics, cancellationToken);
        var state = await ReadAsync(check: true, cancellationToken);
        AuditTrail.Record(db, timeProvider.GetUtcNow().UtcDateTime, actor.Session, AuditActions.SupportPackagePrepared,
            details: "A support package was prepared (program state and errors, without business data).");
        await db.SaveChangesAsync(cancellationToken);
        return state;
    }

    private async Task<SystemDiagnostics> ReadAsync(bool check, CancellationToken cancellationToken)
    {
        var migrations = await database.GetAppliedMigrationsAsync(cancellationToken);
        var backup = await backups.GetStatusAsync(cancellationToken);
        await using var db = dbFactory.CreateDbContext();
        var license = await licenses.ReadAsync(db, cancellationToken);
        var checkedNow = check && databaseCheck is not null && database.Provider == "Sqlite";
        var problem = checkedNow ? (await databaseCheck!.CheckLiveAsync(cancellationToken)).Problem : null;
        return new SystemDiagnostics(ProductInfo.Version, database.Provider == "Sqlite" ? "SQLite" : "PostgreSQL", database.GetDatabaseSize(),
            migrations.Count, migrations.Count == 0 ? null : migrations[^1], checkedNow, problem, backup.LastSuccessUtc, backup.LastAttemptFailed,
            backup.NextAutomaticUtc, license.Title, timeProvider.GetUtcNow().UtcDateTime);
    }
}

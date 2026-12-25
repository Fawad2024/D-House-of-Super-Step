using Apex.SolePOS.Application.Backups;

namespace Apex.SolePOS.Application.Abstractions;

/// <summary>Creates or upgrades the database schema and required reference data (roles, permissions).</summary>
public interface IDatabaseInitializer
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
}

/// <summary>Produces a consistent copy of the live database.</summary>
public interface IDatabaseBackup
{
    /// <summary>Location of the live database (for display).</summary>
    string DatabaseLocation { get; }

    /// <summary>"Sqlite" or "PostgreSql", as written in a backup's manifest.</summary>
    string Provider { get; }

    /// <summary>The name of the database copy inside a backup package.</summary>
    string BackupEntry { get; }

    /// <summary>Size in bytes of the live database, or null when it cannot be determined.</summary>
    long? GetDatabaseSize();

    /// <summary>
    /// Writes a consistent copy while the application runs: SQLite's online backup API (never a plain file copy of
    /// the live file), or pg_dump for PostgreSQL.
    /// </summary>
    /// <param name="check">Whether to check the finished copy; false when the caller checks it itself, more thoroughly.</param>
    Task BackupToAsync(string destinationFile, bool check = true, CancellationToken cancellationToken = default);

    /// <summary>The migrations applied to the live database, oldest first (its schema version).</summary>
    Task<IReadOnlyList<string>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default);

    /// <summary>Counts and totals of the live database (for the backup's description and to check a restore).</summary>
    Task<BackupContents> SummarizeAsync(CancellationToken cancellationToken = default);
}

/// <summary>The result of checking a database copy before or after a restore.</summary>
/// <param name="Problem">Null when the copy is sound; otherwise what is wrong, in plain words.</param>
public sealed record DatabaseCheck(string? Problem, IReadOnlyList<string> Migrations, BackupContents Contents)
{
    public bool IsSound => Problem is null;
}

/// <summary>Checks a database copy and puts it in place of the live data (SQLite).</summary>
public interface IDatabaseRestore
{
    /// <summary>The migrations this version of the program knows, oldest first.</summary>
    IReadOnlyList<string> KnownMigrations { get; }

    /// <summary>Integrity check, foreign keys, schema version and contents of a database file (not the live one).</summary>
    Task<DatabaseCheck> CheckAsync(string databaseFile, CancellationToken cancellationToken = default);

    /// <summary>The same checks on the live database (after a restore).</summary>
    Task<DatabaseCheck> CheckLiveAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the live data with <paramref name="databaseFile"/> through SQLite's backup API: the live file is written
    /// by SQLite itself in one transaction (never overwritten as a file), so a power cut leaves the old data or the new.
    /// </summary>
    Task RestoreAsync(string databaseFile, CancellationToken cancellationToken = default);
}

/// <summary>
/// Maintenance mode: while a restore runs, no other part of the program may open the database (the context factory
/// refuses, automatic backups wait). Only the code flow that entered it (the restore itself) keeps access.
/// </summary>
public sealed class MaintenanceMode
{
    private static readonly AsyncLocal<bool> Owner = new();
    private int _active;

    public bool IsActive => Volatile.Read(ref _active) == 1;

    /// <summary>True when the database may be used here: not in maintenance, or inside the restore that started it.</summary>
    public bool AllowsAccess => !IsActive || Owner.Value;

    /// <summary>Enters maintenance mode for the calling flow; null when a restore is already running.</summary>
    public IDisposable? TryEnter()
    {
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
        {
            return null;
        }

        Owner.Value = true;
        return new Exit(this);
    }

    private sealed class Exit(MaintenanceMode mode) : IDisposable
    {
        public void Dispose()
        {
            Owner.Value = false;
            Volatile.Write(ref mode._active, 0);
        }
    }
}

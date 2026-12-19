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

    /// <summary>Size in bytes of the live database, or null when it cannot be determined.</summary>
    long? GetDatabaseSize();

    Task BackupToAsync(string destinationFile, CancellationToken cancellationToken = default);
}

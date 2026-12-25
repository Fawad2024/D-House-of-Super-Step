using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Persistence;

/// <summary>What the installer learns after copying the program files. The numbers are the program's exit codes.</summary>
public enum InstallationCheckResult
{
    Ready = 0,

    /// <summary>A part of the program is missing or cannot be loaded (also when it ends with any other code).</summary>
    ProgramDamaged = 10,

    /// <summary>The Windows user cannot write in the data folder.</summary>
    DataFolderNotWritable = 11,

    /// <summary>The shop's data was already used with a newer version.</summary>
    DataIsNewer = 12,

    /// <summary>The shop's data file cannot be read.</summary>
    DataUnreadable = 13,
}

/// <summary>
/// Checks an installation without changing anything: the database engine loads, the data folder can be written by the
/// person who runs the program (not only by an administrator), and existing data fits this version. Upgrading the data
/// itself happens at the next normal start, after a copy was made (<see cref="DatabaseInitializer"/>).
/// </summary>
public static class InstallationCheck
{
    public static async Task<(InstallationCheckResult Result, string Detail)> RunAsync(string dataDirectory, string databaseFile,
        CancellationToken cancellationToken = default)
    {
        string engine;
        try
        {
            await using var memory = new SqliteConnection("Data Source=:memory:");
            await memory.OpenAsync(cancellationToken);
            engine = memory.ServerVersion;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (InstallationCheckResult.ProgramDamaged, $"The database engine could not be loaded: {ex.GetBaseException().Message}");
        }

        try
        {
            Directory.CreateDirectory(dataDirectory);
            var probe = Path.Combine(dataDirectory, $"write-check-{Guid.NewGuid():N}.tmp");
            await File.WriteAllTextAsync(probe, "check", cancellationToken);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (InstallationCheckResult.DataFolderNotWritable, $"{dataDirectory}: {ex.Message}");
        }

        if (!File.Exists(databaseFile))
        {
            return (InstallationCheckResult.Ready, $"Database engine {engine}; no shop data yet.");
        }

        try
        {
            var connection = new SqliteConnectionStringBuilder { DataSource = databaseFile, Mode = SqliteOpenMode.ReadWrite, Pooling = false };
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection.ToString()).Options;
            await using var db = new AppDbContext(options, TimeProvider.System, userContext: null);
            var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
            var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            return applied.Any(m => !known.Contains(m))
                ? (InstallationCheckResult.DataIsNewer, "The shop's data was already used with a newer version of the program.")
                : (InstallationCheckResult.Ready, $"Database engine {engine}; shop data found, {known.Count - applied.Count} step(s) to upgrade at the next start.");
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            return (InstallationCheckResult.DataUnreadable, ex.GetBaseException().Message);
        }
    }
}

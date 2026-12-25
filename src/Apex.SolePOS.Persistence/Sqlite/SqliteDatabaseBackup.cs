using System.Data.Common;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Backups;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Persistence.Sqlite;

/// <summary>
/// Uses SQLite's online backup API, which produces a consistent copy even while the application is running (the live
/// file is never simply copied: a copy taken during a write, or without its -wal file, can be incomplete).
/// </summary>
public sealed class SqliteDatabaseBackup(SqliteConnectionInfo connectionInfo) : IDatabaseBackup
{
    public string DatabaseLocation => connectionInfo.DatabaseFile;

    public string Provider => "Sqlite";

    public string BackupEntry => BackupArchive.SqliteEntry;

    public long? GetDatabaseSize()
    {
        var file = new FileInfo(connectionInfo.DatabaseFile);
        return file.Exists ? file.Length : null;
    }

    public Task BackupToAsync(string destinationFile, bool check = true, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(Path.GetFullPath(destinationFile));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var source = new SqliteConnection(connectionInfo.ConnectionString);
            source.Open();
            using (var destination = new SqliteConnection(SqliteFiles.ConnectionString(destinationFile, readOnly: false)))
            {
                destination.Open();
                source.BackupDatabase(destination);

                // Make the backup a single self-contained file and confirm it is readable.
                using var command = destination.CreateCommand();
                command.CommandText = "PRAGMA journal_mode=DELETE;";
                command.ExecuteNonQuery();
                if (!check)
                {
                    return;
                }

                command.CommandText = SqliteFiles.FastReading;
                command.ExecuteNonQuery();
                command.CommandText = "PRAGMA quick_check;";
                var result = command.ExecuteScalar() as string;
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"The backup file failed its integrity check: {result}");
                }
            }
        }, cancellationToken);

    public async Task<IReadOnlyList<string>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionInfo.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return await SqliteFiles.MigrationsAsync(connection, cancellationToken);
    }

    public async Task<BackupContents> SummarizeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionInfo.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return await DatabaseSummary.ReadAsync(connection, moneyInMinorUnits: true, cancellationToken);
    }
}

/// <summary>Checks SQLite database copies and restores one into the live database.</summary>
public sealed class SqliteDatabaseRestore(SqliteConnectionInfo connectionInfo, AppDbContextFactory contexts) : IDatabaseRestore
{
    private IReadOnlyList<string>? _known;

    public IReadOnlyList<string> KnownMigrations
    {
        get
        {
            if (_known is null)
            {
                using var context = contexts.CreateContext();
                _known = [.. context.Database.GetMigrations()];
            }

            return _known;
        }
    }

    public Task<DatabaseCheck> CheckAsync(string databaseFile, CancellationToken cancellationToken = default)
    {
        if (string.Equals(Path.GetFullPath(databaseFile), connectionInfo.DatabaseFile, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Use CheckLiveAsync for the live database.");
        }

        return CheckFileAsync(SqliteFiles.ConnectionString(databaseFile, readOnly: true), cancellationToken);
    }

    public Task<DatabaseCheck> CheckLiveAsync(CancellationToken cancellationToken = default) =>
        CheckFileAsync(SqliteFiles.ConnectionString(connectionInfo.DatabaseFile, readOnly: true), cancellationToken);

    public Task RestoreAsync(string databaseFile, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Close the program's idle pooled connections so that nothing else holds the live file.
            SqliteConnection.ClearAllPools();
            using var source = new SqliteConnection(SqliteFiles.ConnectionString(databaseFile, readOnly: true));
            source.Open();
            using var live = new SqliteConnection(SqliteFiles.ConnectionString(connectionInfo.DatabaseFile, readOnly: false));
            live.Open();

            // SQLite writes every page of the live database itself, under its own lock and journal: all or nothing.
            source.BackupDatabase(live);
            using var command = live.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL;";
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            command.ExecuteNonQuery();
            live.Close();
            SqliteConnection.ClearAllPools();
        }, cancellationToken);

    private static async Task<DatabaseCheck> CheckFileAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = SqliteFiles.FastReading;
            await command.ExecuteNonQueryAsync(cancellationToken);
            command.CommandText = "PRAGMA integrity_check;";
            var integrity = await command.ExecuteScalarAsync(cancellationToken) as string;
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return Failed($"The database in the backup is damaged ({integrity}).");
            }

            command.CommandText = "PRAGMA foreign_key_check;";
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                if (await reader.ReadAsync(cancellationToken))
                {
                    return Failed($"The database in the backup has broken links between records (table {reader.GetString(0)}).");
                }
            }

            if (!await SqliteFiles.HasTableAsync(connection, "Organizations", cancellationToken) ||
                !await SqliteFiles.HasTableAsync(connection, "__EFMigrationsHistory", cancellationToken))
            {
                return Failed("This database is not one of this program's databases.");
            }

            var migrations = await SqliteFiles.MigrationsAsync(connection, cancellationToken);
            var contents = await DatabaseSummary.ReadAsync(connection, moneyInMinorUnits: true, cancellationToken);
            return new DatabaseCheck(null, migrations, contents);
        }
        catch (SqliteException ex)
        {
            return Failed($"The database in the backup cannot be read ({ex.Message}).");
        }
    }

    private static DatabaseCheck Failed(string problem) => new(problem, [], DatabaseSummary.Empty);
}

internal static class SqliteFiles
{
    /// <summary>
    /// For checking a whole file on a connection of its own: up to 256 MB are kept in memory until the check is over. A check
    /// jumps between tables and indexes, and with SQLite's small cache it reads the same places again and again. The file is
    /// not mapped into memory: a disk fault would then end the program instead of being reported.
    /// </summary>
    public const string FastReading = "PRAGMA cache_size = -262144;";

    public static string ConnectionString(string file, bool readOnly) => new SqliteConnectionStringBuilder
    {
        DataSource = file,
        Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        Pooling = false,
        DefaultTimeout = 30,
    }.ToString();

    public static async Task<bool> HasTableAsync(SqliteConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    public static async Task<IReadOnlyList<string>> MigrationsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        if (!await HasTableAsync(connection, "__EFMigrationsHistory", cancellationToken))
        {
            return [];
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\";";
        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }
}

/// <summary>
/// Counts and totals that describe a database (business name, products, photos, customers, sales, journal totals,
/// stock movements). A table missing in an older database counts as zero.
/// </summary>
public static class DatabaseSummary
{
    public static readonly BackupContents Empty = new(null, 0, 0, 0, 0, null, 0, 0, 0, 0);

    public static async Task<BackupContents> ReadAsync(DbConnection connection, bool moneyInMinorUnits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var money = moneyInMinorUnits ? "COALESCE(SUM(\"{0}\"), 0)" : "COALESCE(ROUND(SUM(\"{0}\") * 100), 0)";
        var name = await ScalarAsync(connection, "SELECT \"Name\" FROM \"Organizations\" ORDER BY \"Name\" LIMIT 1", cancellationToken) as string;
        var lastSale = await ScalarAsync(connection, "SELECT MAX(\"PostedAtUtc\") FROM \"Sales\"", cancellationToken);
        return new BackupContents(
            name,
            await CountAsync(connection, "Products", cancellationToken),
            await CountAsync(connection, "ProductImages", cancellationToken),
            await CountAsync(connection, "Customers", cancellationToken),
            await CountAsync(connection, "Sales", cancellationToken),
            lastSale switch
            {
                DateTime value => DateTime.SpecifyKind(value, DateTimeKind.Utc),
                string text when DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) => parsed,
                _ => null,
            },
            await CountAsync(connection, "JournalEntries", cancellationToken),
            await LongAsync(connection, $"SELECT {string.Format(System.Globalization.CultureInfo.InvariantCulture, money, "Debit")} FROM \"JournalEntryLines\"", cancellationToken),
            await LongAsync(connection, $"SELECT {string.Format(System.Globalization.CultureInfo.InvariantCulture, money, "Credit")} FROM \"JournalEntryLines\"", cancellationToken),
            await CountAsync(connection, "InventoryTransactions", cancellationToken));
    }

    private static async Task<int> CountAsync(DbConnection connection, string table, CancellationToken cancellationToken) =>
        (int)await LongAsync(connection, $"SELECT COUNT(*) FROM \"{table}\"", cancellationToken);

    private static async Task<long> LongAsync(DbConnection connection, string sql, CancellationToken cancellationToken) =>
        await ScalarAsync(connection, sql, cancellationToken) is { } value and not DBNull
            ? Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)
            : 0;

    private static async Task<object?> ScalarAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteScalarAsync(cancellationToken);
        }
        catch (DbException)
        {
            return null; // an older database without this table or column
        }
    }
}

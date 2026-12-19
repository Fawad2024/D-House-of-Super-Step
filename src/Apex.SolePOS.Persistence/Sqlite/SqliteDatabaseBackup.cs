using Apex.SolePOS.Application.Abstractions;
using Microsoft.Data.Sqlite;

namespace Apex.SolePOS.Persistence.Sqlite;

/// <summary>
/// Uses SQLite's online backup API, which produces a consistent copy even while the application is running.
/// </summary>
public sealed class SqliteDatabaseBackup(SqliteConnectionInfo connectionInfo) : IDatabaseBackup
{
    public string DatabaseLocation => connectionInfo.DatabaseFile;

    public long? GetDatabaseSize()
    {
        var file = new FileInfo(connectionInfo.DatabaseFile);
        return file.Exists ? file.Length : null;
    }

    public Task BackupToAsync(string destinationFile, CancellationToken cancellationToken = default) =>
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
            var destinationConnectionString = new SqliteConnectionStringBuilder { DataSource = destinationFile, Pooling = false }.ToString();
            using (var destination = new SqliteConnection(destinationConnectionString))
            {
                destination.Open();
                source.BackupDatabase(destination);

                // Make the backup a single self-contained file and confirm it is readable.
                using var command = destination.CreateCommand();
                command.CommandText = "PRAGMA journal_mode=DELETE;";
                command.ExecuteNonQuery();
                command.CommandText = "PRAGMA quick_check;";
                var result = command.ExecuteScalar() as string;
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"The backup file failed its integrity check: {result}");
                }
            }
        }, cancellationToken);
}

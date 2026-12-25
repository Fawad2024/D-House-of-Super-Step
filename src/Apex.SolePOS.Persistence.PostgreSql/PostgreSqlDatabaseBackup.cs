using System.Diagnostics;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Backups;
using Apex.SolePOS.Persistence.Sqlite;
using Npgsql;

namespace Apex.SolePOS.Persistence.PostgreSql;

/// <summary>
/// Network mode backups with PostgreSQL's own tool, pg_dump, in its custom format (compressed, restored with
/// pg_restore). The password is passed through the PGPASSWORD environment variable of the pg_dump process, never on
/// its command line. pg_dump must be installed (it comes with PostgreSQL); its folder may be set in configuration.
/// </summary>
public sealed class PostgreSqlDatabaseBackup(string connectionString, string? pgDumpPath = null) : IDatabaseBackup
{
    private readonly NpgsqlConnectionStringBuilder _settings = new(connectionString);

    public string DatabaseLocation => $"PostgreSQL {_settings.Host}:{_settings.Port}/{_settings.Database}";

    public string Provider => "PostgreSql";

    public string BackupEntry => BackupArchive.PostgreSqlEntry;

    public long? GetDatabaseSize() => null;

    public async Task BackupToAsync(string destinationFile, bool check = true, CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo(pgDumpPath ?? "pg_dump")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in Arguments(_settings, destinationFile))
        {
            start.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrEmpty(_settings.Password))
        {
            start.Environment["PGPASSWORD"] = _settings.Password;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("pg_dump could not be started.");
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"pg_dump failed ({process.ExitCode}): {(await errors).Trim()}");
        }
    }

    /// <summary>The pg_dump arguments: custom format, no owner or privileges, the server, user and database (no password).</summary>
    public static IReadOnlyList<string> Arguments(NpgsqlConnectionStringBuilder settings, string destinationFile)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return
        [
            "--format=custom", "--no-owner", "--no-privileges", "--compress=6",
            $"--host={settings.Host}", $"--port={settings.Port}", $"--username={settings.Username}",
            $"--file={destinationFile}", settings.Database ?? throw new InvalidOperationException("The connection string names no database."),
        ];
    }

    public async Task<IReadOnlyList<string>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"";
        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    public async Task<BackupContents> SummarizeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return await DatabaseSummary.ReadAsync(connection, moneyInMinorUnits: false, cancellationToken);
    }
}

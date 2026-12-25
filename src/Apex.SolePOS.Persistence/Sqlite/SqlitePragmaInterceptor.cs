using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Apex.SolePOS.Persistence.Sqlite;

/// <summary>
/// Per-connection SQLite settings, applied every time a connection opens (they are not stored in the file):
/// <list type="bullet">
/// <item><c>synchronous=FULL</c>: a committed sale is flushed to disk before the commit returns, so a power cut
/// (load-shedding) cannot lose it. WAL mode keeps this fast.</item>
/// <item><c>busy_timeout</c>: a connection waits up to 30 seconds for another writer instead of failing at once.</item>
/// <item><c>cache_size</c>: up to 32 MB of the file stays in memory (SQLite's own default is 2 MB, too little for a shop with
/// years of sales). It is a limit, used only as far as needed, so a small shop on a small computer never reaches it.</item>
/// </list>
/// Foreign keys are switched on by the connection string (<see cref="SqliteConnectionInfo"/>).
/// </summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    public const int BusyTimeoutMilliseconds = 30_000;
    public const int CacheKilobytes = 32 * 1024;
    private static readonly string Pragmas = $"PRAGMA synchronous = FULL; PRAGMA busy_timeout = {BusyTimeoutMilliseconds}; PRAGMA cache_size = -{CacheKilobytes};";

    public static SqlitePragmaInterceptor Instance { get; } = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = Pragmas;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Apex.SolePOS.Persistence.PostgreSql;

/// <summary>
/// Transactions of the shop server run one after another, as they do on SQLite. Every posting reads the stock, balances
/// and document numbers inside its transaction and counts on nobody changing them before it is saved. PostgreSQL would
/// let two counters read the same figures at once; the second then failed. Each transaction therefore first waits for the
/// lock of this database, which PostgreSQL releases at commit, rollback or a lost connection. Reading without a
/// transaction (lists, reports, backups) never waits.
/// </summary>
internal sealed class PostingLockInterceptor : DbTransactionInterceptor
{
    public static readonly PostingLockInterceptor Instance = new();

    private const string Lock = "SELECT pg_advisory_xact_lock(4707381926);"; // any fixed number; advisory locks belong to one database

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        using var command = Command(connection, result);
        command.ExecuteNonQuery();
        return result;
    }

    public override async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        await using var command = Command(connection, result);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return result;
    }

    private static DbCommand Command(DbConnection connection, DbTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.CommandText = Lock;
        command.Transaction = transaction;
        return command;
    }
}

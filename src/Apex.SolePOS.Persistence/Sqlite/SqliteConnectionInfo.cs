using Microsoft.Data.Sqlite;

namespace Apex.SolePOS.Persistence.Sqlite;

public sealed class SqliteConnectionInfo
{
    public SqliteConnectionInfo(string databaseFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseFile);
        DatabaseFile = Path.GetFullPath(databaseFile);
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabaseFile,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public string DatabaseFile { get; }
    public string ConnectionString { get; }
}

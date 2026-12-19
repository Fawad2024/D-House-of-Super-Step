namespace Apex.SolePOS.Persistence.Conventions;

/// <summary>The database engines the schema is built for.</summary>
public enum DatabaseProvider
{
    /// <summary>Standalone mode: one SQLite file on the shop computer (default).</summary>
    Sqlite = 0,

    /// <summary>Network and multi-branch mode: a PostgreSQL server.</summary>
    PostgreSql = 1,
}

public static class DatabaseProviders
{
    public const string SqliteProviderName = "Microsoft.EntityFrameworkCore.Sqlite";
    public const string PostgreSqlProviderName = "Npgsql.EntityFrameworkCore.PostgreSQL";

    public static DatabaseProvider FromProviderName(string? providerName) => providerName switch
    {
        SqliteProviderName => DatabaseProvider.Sqlite,
        PostgreSqlProviderName => DatabaseProvider.PostgreSql,
        _ => throw new NotSupportedException($"The database provider '{providerName}' is not supported."),
    };
}

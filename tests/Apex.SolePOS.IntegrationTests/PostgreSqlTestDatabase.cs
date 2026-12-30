using Apex.SolePOS.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Throw-away databases on a real PostgreSQL server, for the tests that also run there. Needs
/// <see cref="PostgreSqlSchemaTests.ServerVariable"/> (a login that may create databases); without it those tests are skipped.
/// </summary>
internal static class PostgreSqlTestDatabase
{
    /// <summary>Set to 1 to run every test that uses <see cref="TestHost"/> on PostgreSQL instead of SQLite (docs/TESTING.md).</summary>
    public const string EverythingVariable = "APEX_TEST_POSTGRES_ALL";

    private static readonly Lazy<Task<string>> Template = new(CreateTemplateAsync);

    public static string? Server => Environment.GetEnvironmentVariable(PostgreSqlSchemaTests.ServerVariable) is { Length: > 0 } server ? server : null;

    public static bool ForEverything => Server is not null && Environment.GetEnvironmentVariable(EverythingVariable) == "1";

    /// <summary>For tests of SQLite itself (its files, commands, old migrations and restore), which mean nothing on PostgreSQL.</summary>
    public static void SkipSqliteOnly() => Assert.SkipWhen(ForEverything, "Tests SQLite itself.");

    /// <summary>The connection string of a new name on the server; the program creates and fills the database itself.</summary>
    public static string NewConnection() =>
        new NpgsqlConnectionStringBuilder(Server) { Database = $"apex_test_{Guid.NewGuid():N}", MaxPoolSize = 10 }.ConnectionString;

    /// <summary>A copy of a database migrated once per test run.</summary>
    public static async Task CopyTemplateAsync(string connection)
    {
        var template = await Template.Value;
        await ExecuteAsync($"CREATE DATABASE \"{new NpgsqlConnectionStringBuilder(connection).Database}\" TEMPLATE \"{template}\" STRATEGY FILE_COPY;");
    }

    public static async Task DropAsync(string connection)
    {
        await using (var pool = new NpgsqlConnection(connection))
        {
            NpgsqlConnection.ClearPool(pool);
        }

        await ExecuteAsync($"DROP DATABASE IF EXISTS \"{new NpgsqlConnectionStringBuilder(connection).Database}\" WITH (FORCE);");
    }

    private static async Task<string> CreateTemplateAsync()
    {
        var connection = NewConnection();
        await using (var db = new AppDbContext(Persistence.PostgreSql.DependencyInjection.CreateOptions(connection), TimeProvider.System, null))
        {
            await db.Database.MigrateAsync();
        }

        await using (var pool = new NpgsqlConnection(connection))
        {
            NpgsqlConnection.ClearPool(pool);
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => DropAsync(connection).GetAwaiter().GetResult();
        return new NpgsqlConnectionStringBuilder(connection).Database!;
    }

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Server) { Database = "postgres", Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }
}

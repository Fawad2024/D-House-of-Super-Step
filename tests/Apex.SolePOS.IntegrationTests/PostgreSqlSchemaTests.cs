using Apex.SolePOS.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The PostgreSQL provider. The first tests need no server: they check the PostgreSQL migrations against the model and
/// the SQL they produce. The last one runs against a real server only when <see cref="ServerVariable"/> holds a
/// connection string for an account that may create databases; otherwise it is skipped.
/// </summary>
public sealed class PostgreSqlSchemaTests
{
    public const string ServerVariable = "APEX_TEST_POSTGRES";

    private static AppDbContext CreateContext(string connectionString = "Host=localhost;Database=apex_offline_check") =>
        new(Persistence.PostgreSql.DependencyInjection.CreateOptions(connectionString), TimeProvider.System, userContext: null);

    [Fact]
    public void PostgreSql_migrations_match_the_model()
    {
        using var db = CreateContext();
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);
        Assert.NotEmpty(db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges(),
            "The model has changes without a PostgreSQL migration. Add one with -p src/Apex.SolePOS.Persistence.PostgreSql.");
    }

    [Fact]
    public void PostgreSql_schema_uses_exact_numbers_and_creates_every_trigger()
    {
        using var db = CreateContext();
        var script = db.GetService<IMigrator>().GenerateScript();

        // Money is numeric (exact decimal), never floating point; keys are uuid and times timestamptz.
        var amount = db.Model.FindEntityType(typeof(Domain.Sales.Sale))!.FindProperty(nameof(Domain.Sales.Sale.GrandTotal))!;
        Assert.Equal("numeric(18,2)", amount.GetColumnType());
        var cost = db.Model.FindEntityType(typeof(Domain.Inventory.InventoryBalance))!.FindProperty(nameof(Domain.Inventory.InventoryBalance.AverageUnitCost))!;
        Assert.Equal("numeric(18,4)", cost.GetColumnType());
        Assert.DoesNotContain("double precision", script, StringComparison.Ordinal);
        Assert.DoesNotContain(" real", script, StringComparison.Ordinal);
        Assert.Contains("\"Id\" uuid NOT NULL", script, StringComparison.Ordinal);
        Assert.Contains("timestamp with time zone", script, StringComparison.Ordinal);

        foreach (var trigger in db.Model.GetEntityTypes().SelectMany(e => e.GetDeclaredTriggers()))
        {
            Assert.Contains($"CREATE TRIGGER \"{trigger.ModelName}\"", script, StringComparison.Ordinal);
        }

        Assert.Contains("CREATE OR REPLACE FUNCTION apex_reject_change()", script, StringComparison.Ordinal);
        Assert.DoesNotContain("PRAGMA", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostgreSql_server_enforces_the_same_rules()
    {
        var server = Environment.GetEnvironmentVariable(ServerVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(server), $"Set {ServerVariable} to a PostgreSQL connection string to run this test.");

        var builder = new NpgsqlConnectionStringBuilder(server) { Database = $"apex_test_{Guid.NewGuid():N}" };
        await using var db = CreateContext(builder.ConnectionString);
        try
        {
            await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));

            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal;";
            var expected = db.Model.GetEntityTypes().Sum(e => e.GetDeclaredTriggers().Count());
            Assert.Equal((long)expected, (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);

            command.CommandText = """
                INSERT INTO "LoginHistories" ("Id", "OccurredAtUtc", "UsernameAttempted", "Method", "Succeeded", "Result", "MachineName")
                VALUES ('0193b2c4-0000-7000-8000-000000000001', now(), 'owner', 'Password', TRUE, 'Success', 'TILL-1');
                """;
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            command.CommandText = "UPDATE \"LoginHistories\" SET \"Succeeded\" = FALSE;";
            await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await db.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        }
    }
}

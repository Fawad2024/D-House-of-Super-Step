using System.Security.Cryptography;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Persistence;
using Apex.SolePOS.Persistence.Sqlite;
using Apex.SolePOS.Persistence.Transfer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The controlled move of a standalone shop's SQLite data to the server's database: everything copied exactly, every
/// figure checked, the original never changed, and a copy that does not agree is reported, never accepted.
/// The engine works between any two databases of the model: SQLite to SQLite here, SQLite to PostgreSQL opt-in.
/// </summary>
public sealed class DataMigrationTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time

    /// <summary>A shop with history: products and stock, a cash sale, a credit sale, and an unpaid supplier bill.</summary>
    private static async Task<TestHost> ShopWithHistoryAsync()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly(); // the shop that moves is a SQLite file
        var host = await TestHost.CreateAsync();
        var till = await SalesTests.TillAsync(host);
        await till.Sales.CompleteAsync(SalesTests.Bill(SalesTests.Line(till, "1056-BLK-36", 2)) with
        {
            Payments = [SalesTests.Pay(till, SystemPaymentMethods.Cash, 9_000m)],
        });
        var bilal = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0333-4445556", 10_000m));
        await till.Sales.CompleteAsync(SalesTests.Bill(SalesTests.Line(till, "1056-BLK-37", 1)) with
        {
            CustomerId = bilal.Id,
            Payments = [SalesTests.Pay(till, SystemPaymentMethods.Cash, 1_500m), SalesTests.Pay(till, SystemPaymentMethods.CustomerCredit, 3_000m)],
        });
        var supplier = await host.Get<SupplierService>().CreateAsync(new SupplierInput("Stylo Traders"));
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, till.Shop.Warehouse, Today, "INV-9",
            [new PurchaseLineInput(till.Shop.Variants["1056-BLK-38"], 6, 2_000m, null)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()));

        // As when the program is closed: everything written into the database file itself.
        await using (var db = host.CreateDbContext())
        {
            await ((DbContext)db).Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);");
        }

        SqliteConnection.ClearAllPools();
        return host;
    }

    private static Func<AppDbContext> SqliteTarget(string file, TimeProvider clock)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(new SqliteConnectionInfo(file).ConnectionString)
            .AddInterceptors(SqlitePragmaInterceptor.Instance).Options;
        return () => new AppDbContext(options, clock, null);
    }

    private static string NewFolder() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "move-" + Guid.NewGuid().ToString("N"))).FullName;

    private static void DeleteFolder(string folder)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [Fact]
    public async Task Everything_is_moved_exactly_checked_and_the_original_is_never_changed()
    {
        await using var host = await ShopWithHistoryAsync();
        var folder = NewFolder();
        try
        {
            var hashBefore = await SHA256.HashDataAsync(File.OpenRead(host.DatabaseFile));
            var target = SqliteTarget(Path.Combine(folder, "server.db"), host.Clock);
            var result = await SqliteDataMigration.RunAsync(host.DatabaseFile, target, Path.Combine(folder, "work"), host.Clock);

            Assert.True(result.Succeeded, result.Report.ToText());
            Assert.True(result.OriginalUnchanged);
            Assert.All(result.Report.Tables, t => Assert.True(t.Matches, t.Table));
            Assert.Equal(["Products", "Article numbers", "Stock on hand by size, colour and location", "Sale history", "Customer balances", "Supplier balances",
                "Account balances", "Original database"], result.Report.Checks.Select(c => c.Name));
            string Detail(string check) => result.Report.Checks.Single(c => c.Name == check).Detail;
            Assert.Equal("sales: 2, total: Rs 13,500.00", Detail("Sale history"));
            Assert.Equal("customers with a balance: 1, owed in total: Rs 3,000.00", Detail("Customer balances"));
            Assert.Equal("suppliers with a ledger: 1, payable in total: Rs 12,000.00", Detail("Supplier balances"));
            Assert.EndsWith("debits equal credits: yes", Detail("Account balances"), StringComparison.Ordinal);
            Assert.Equal(hashBefore, await SHA256.HashDataAsync(File.OpenRead(host.DatabaseFile)));
            Assert.True(File.Exists(result.ReportFile));
            Assert.Equal([result.ReportFile], Directory.GetFiles(Path.Combine(folder, "work"))); // the working copy is removed

            // Values are copied as they were: times, row versions, audit details; and the move itself is recorded.
            await using var source = host.CreateDbContext();
            await using var copy = target();
            var originalSale = await source.Sales.AsNoTracking().OrderBy(s => s.Number).FirstAsync();
            var copiedSale = await copy.Sales.AsNoTracking().SingleAsync(s => s.Id == originalSale.Id);
            Assert.Equal((originalSale.CreatedAtUtc, originalSale.Version, originalSale.GrandTotal, originalSale.CounterId),
                (copiedSale.CreatedAtUtc, copiedSale.Version, copiedSale.GrandTotal, copiedSale.CounterId));
            var firstAudit = await source.AuditLogs.AsNoTracking().OrderBy(a => a.OccurredAtUtc).ThenBy(a => a.Id).FirstAsync();
            var copiedAudit = await copy.AuditLogs.AsNoTracking().SingleAsync(a => a.Id == firstAudit.Id);
            Assert.Equal((firstAudit.BranchId, firstAudit.Counter, firstAudit.MachineName), (copiedAudit.BranchId, copiedAudit.Counter, copiedAudit.MachineName));
            Assert.Equal(await source.AuditLogs.CountAsync() + 1, await copy.AuditLogs.CountAsync());
            Assert.Single(await copy.AuditLogs.Where(a => a.Action == AuditActions.DataMigrated).ToListAsync());

            // The copy is protected exactly like the original: every trigger is back and posted history stays final.
            Assert.Equal(await DatabaseTransfer.CountTriggersAsync((AppDbContext)source), await DatabaseTransfer.CountTriggersAsync(copy));
            Assert.True(await DatabaseTransfer.CountTriggersAsync(copy) > 20);
            await Assert.ThrowsAsync<SqliteException>(() => copy.Database.ExecuteSqlRawAsync("UPDATE \"JournalEntryLines\" SET \"Debit\" = \"Debit\" + 1;"));
            await Assert.ThrowsAsync<SqliteException>(() => copy.Database.ExecuteSqlRawAsync("DELETE FROM \"SupplierLedgerEntries\";"));

            // Data is only ever moved into an empty database.
            var again = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqliteDataMigration.RunAsync(host.DatabaseFile, target, Path.Combine(folder, "work"), host.Clock));
            Assert.Contains("not empty", again.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public async Task A_copy_that_does_not_agree_is_reported_and_a_database_in_use_is_refused()
    {
        await using var host = await ShopWithHistoryAsync();
        var folder = NewFolder();
        try
        {
            var target = SqliteTarget(Path.Combine(folder, "server.db"), host.Clock);
            Assert.True((await SqliteDataMigration.RunAsync(host.DatabaseFile, target, Path.Combine(folder, "work"), host.Clock)).Succeeded);

            // Someone changes the copy: the comparison says exactly what differs.
            await using (var copy = target())
            {
                await copy.Database.ExecuteSqlRawAsync("UPDATE \"InventoryBalances\" SET \"QuantityOnHand\" = \"QuantityOnHand\" + 1;");
            }

            await using (var source = host.CreateDbContext())
            await using (var copy = target())
            {
                var report = await TransferValidation.CompareAsync((AppDbContext)source, copy);
                Assert.False(report.Succeeded);
                var stock = report.Checks.Single(c => c.Name == "Stock on hand by size, colour and location");
                Assert.False(stock.Passed);
                Assert.Contains("in the original", stock.Detail, StringComparison.Ordinal);
                Assert.True(report.Checks.Single(c => c.Name == "Sale history").Passed);
                Assert.Contains("NOT agree", report.ToText(), StringComparison.Ordinal);
            }

            // A database that is still open elsewhere (unfinished write-ahead log) is not moved.
            var inUse = Path.Combine(folder, "in-use.db");
            File.Copy(host.DatabaseFile, inUse);
            await File.WriteAllBytesAsync(inUse + "-wal", [1, 2, 3]);
            var refused = await Assert.ThrowsAsync<AppValidationException>(() =>
                SqliteDataMigration.RunAsync(inUse, SqliteTarget(Path.Combine(folder, "other.db"), host.Clock), Path.Combine(folder, "work"), host.Clock));
            Assert.Contains("still in use", refused.Message, StringComparison.Ordinal);
            await Assert.ThrowsAsync<AppValidationException>(() =>
                SqliteDataMigration.RunAsync(Path.Combine(folder, "missing.db"), target, Path.Combine(folder, "work"), host.Clock));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public async Task The_server_command_needs_a_source_file_and_the_server_database()
    {
        var folder = NewFolder();
        try
        {
            var paths = new Infrastructure.Environment.AppPaths(folder);
            IConfiguration Settings(params (string Key, string Value)[] values) =>
                new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

            Assert.Equal(2, await Api.MigrationCommand.RunAsync([Api.MigrationCommand.Name], Settings(), paths));
            // A server still on SQLite has nowhere to move the data to.
            Assert.Equal(2, await Api.MigrationCommand.RunAsync([Api.MigrationCommand.Name, "--source", "shop.db"], Settings(("Database:Provider", "Sqlite")), paths));
            Assert.Equal(1, await Api.MigrationCommand.RunAsync([Api.MigrationCommand.Name, "--source", Path.Combine(folder, "missing.db")],
                Settings(("Database:Provider", "PostgreSql"), ("ConnectionStrings:Apex", "Host=localhost;Database=apex_never_used")), paths));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public async Task A_shop_moves_to_a_real_postgresql_server()
    {
        var server = Environment.GetEnvironmentVariable(PostgreSqlSchemaTests.ServerVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(server), $"Set {PostgreSqlSchemaTests.ServerVariable} to a PostgreSQL connection string to run this test.");

        await using var host = await ShopWithHistoryAsync();
        var folder = NewFolder();
        var builder = new NpgsqlConnectionStringBuilder(server) { Database = $"apex_move_{Guid.NewGuid():N}" };
        var options = Persistence.PostgreSql.DependencyInjection.CreateOptions(builder.ConnectionString);
        try
        {
            var result = await SqliteDataMigration.RunAsync(host.DatabaseFile, () => new AppDbContext(options, host.Clock, null), Path.Combine(folder, "work"), host.Clock);
            Assert.True(result.Succeeded, result.Report.ToText());
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using (var db = new AppDbContext(options, host.Clock, null))
            {
                await db.Database.EnsureDeletedAsync();
            }

            DeleteFolder(folder);
        }
    }
}

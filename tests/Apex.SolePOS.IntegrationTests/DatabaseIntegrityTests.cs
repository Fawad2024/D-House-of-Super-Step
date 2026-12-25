using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Purchasing;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The rules the database enforces by itself (triggers, constraints, unique indexes, concurrency tokens), checked on a
/// real SQLite file created by the real migrations.
/// </summary>
public sealed class DatabaseIntegrityTests
{
    private static readonly DateOnly Today = new(2026, 12, 13);

    /// <summary>A set-up shop with one product (article B-2081) in two sizes.</summary>
    private sealed record Shop(Guid OrganizationId, Guid BranchId, Guid WarehouseId, Guid UserId, Guid CategoryId, Guid ProductId, Guid VariantId, Guid SecondVariantId);

    private static async Task<Shop> CreateShopAsync(TestHost host)
    {
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();
        var organization = await db.Organizations.SingleAsync();
        var branch = await db.Branches.SingleAsync();
        var warehouse = await db.Warehouses.SingleAsync();
        var user = await db.Users.SingleAsync();
        var category = new Category(organization.Id, "Ladies");
        var product = new Product(organization.Id, "B-2081", "Ladies sandal", category.Id, 2_499.50m);
        var group = new SizeGroup(organization.Id, "Ladies EU");
        var size38 = new Size(group.Id, "38", 1);
        var size39 = new Size(group.Id, "39", 2);
        var variant = new ProductVariant(product.Id, null, size38.Id, Sku.Create(product.NormalizedArticleNumber, null, "38"), 2_499.50m);
        var second = new ProductVariant(product.Id, null, size39.Id, Sku.Create(product.NormalizedArticleNumber, null, "39"), 2_499.50m);
        db.AddRange(category, product, group, size38, size39, variant, second);
        await db.SaveChangesAsync();
        return new Shop(organization.Id, branch.Id, warehouse.Id, user.Id, category.Id, product.Id, variant.Id, second.Id);
    }

    private static async Task<T> ScalarAsync<T>(AppDbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync())!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<List<string>> ColumnAsync(AppDbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(Convert.ToString(reader.GetValue(reader.FieldCount - 1), System.Globalization.CultureInfo.InvariantCulture)!); // EXPLAIN puts "detail" last
        }

        return values;
    }

    [Fact]
    public async Task Every_trigger_the_model_declares_exists_in_the_database()
    {
        await using var host = await TestHost.CreateAsync();
        await using var db = host.CreateDbContext();
        var declared = db.Model.GetEntityTypes().SelectMany(e => e.GetDeclaredTriggers()).Select(t => t.ModelName).Order().ToList();
        var actual = (await ColumnAsync(db, "SELECT \"name\" FROM sqlite_master WHERE \"type\" = 'trigger';")).Order().ToList();

        Assert.True(declared.Count > 60, $"Only {declared.Count} triggers declared.");
        Assert.Equal(declared, actual);
    }

    [Fact]
    public async Task Connections_use_safe_sqlite_settings()
    {
        await using var host = await TestHost.CreateAsync();
        await using var db = host.CreateDbContext();
        Assert.Equal(1L, await ScalarAsync<long>(db, "PRAGMA foreign_keys;"));
        Assert.Equal(2L, await ScalarAsync<long>(db, "PRAGMA synchronous;")); // FULL: a committed sale survives a power cut
        Assert.Equal(30_000L, await ScalarAsync<long>(db, "PRAGMA busy_timeout;"));
        Assert.Equal("wal", await ScalarAsync<string>(db, "PRAGMA journal_mode;"));
        Assert.Equal("ok", await ScalarAsync<string>(db, "PRAGMA integrity_check;"));
    }

    [Fact]
    public async Task A_query_with_more_items_than_the_database_has_variables_works()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await InventoryManagementTests.ShopAsync(host);
        List<Guid> ids = [.. Enumerable.Range(0, 100_000).Select(_ => Guid.CreateVersion7()), .. shop.Variants.Values];
        await using var db = host.CreateDbContext();

        Assert.Equal(shop.Variants.Count, await db.ProductVariants.CountAsync(v => ids.Contains(v.Id)));

        // The same on the shop server's database (the text of the query; no server is needed for it).
        await using var server = new Persistence.AppDbContext(Persistence.PostgreSql.DependencyInjection.CreateOptions("Host=localhost;Database=none"), TimeProvider.System, null);
        Assert.Contains("= ANY (@", server.ProductVariants.Where(v => ids.Contains(v.Id)).ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Money_is_stored_as_exact_integers_and_summed_exactly_in_sql()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        await using (var db = host.CreateDbContext())
        {
            for (var i = 0; i < 30; i++)
            {
                var sale = new Sale(shop.BranchId, shop.WarehouseId, null, null, shop.UserId, Guid.CreateVersion7(), Today);
                sale.AddLine(shop.VariantId, 1, 0.10m, 0m, 0m, 0m);
                db.Sales.Add(sale);
            }

            await db.SaveChangesAsync();
        }

        await using var check = host.CreateDbContext();
        Assert.Equal("integer", await ScalarAsync<string>(check, "SELECT DISTINCT typeof(\"SalePrice\") FROM \"ProductVariants\";"));
        Assert.Equal(249_950L, await ScalarAsync<long>(check, "SELECT \"SalePrice\" FROM \"ProductVariants\" LIMIT 1;"));

        // SUM, filters and ordering run in SQL on the integer column: 30 × 0.10 is exactly 3.00.
        Assert.Equal(3.00m, await check.SaleLines.SumAsync(l => l.UnitPrice));
        Assert.Equal(30, await check.SaleLines.CountAsync(l => l.UnitPrice == 0.10m));
        Assert.Equal(2_499.50m, await check.ProductVariants.OrderByDescending(v => v.SalePrice).Select(v => v.SalePrice).FirstAsync());
    }

    [Fact]
    public async Task Amount_and_status_constraints_hold_even_for_direct_sql()
    {
        await using var host = await TestHost.CreateAsync();
        await CreateShopAsync(host);
        await using var db = host.CreateDbContext();
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"ProductVariants\" SET \"SalePrice\" = -1;"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"Products\" SET \"Audience\" = 'Aliens';"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"Products\" SET \"CategoryId\" = '99999999-9999-9999-9999-999999999999';"));
    }

    [Fact]
    public async Task Article_numbers_are_unique_per_organization_after_normalization()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);

        // "b-2081" is the same article as "B-2081".
        await using (var db = host.CreateDbContext())
        {
            db.Products.Add(new Product(shop.OrganizationId, "b - 2081", "Copy", shop.CategoryId, 1m));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        // Leading zeros and letters make different articles; the typed form is kept for display.
        await using (var db = host.CreateDbContext())
        {
            db.Products.AddRange(
                new Product(shop.OrganizationId, "00125", "A", shop.CategoryId, 1m),
                new Product(shop.OrganizationId, "125", "B", shop.CategoryId, 1m),
                new Product(shop.OrganizationId, "B2081", "C", shop.CategoryId, 1m),
                new Product(shop.OrganizationId, "lad-001", "D", shop.CategoryId, 1m));
            await db.SaveChangesAsync();
        }

        await using var check = host.CreateDbContext();
        Assert.Equal(["00125", "125", "B-2081", "B2081", "lad-001"], await check.Products.OrderBy(p => p.NormalizedArticleNumber).Select(p => p.ArticleNumber).ToListAsync());
        Assert.Equal("lad-001", (await check.Products.SingleAsync(p => p.NormalizedArticleNumber == ArticleNumber.Normalize("LAD-001"))).ArticleNumber);

        // Look-ups and prefix searches on the normalized article number use its index.
        foreach (var condition in new[] { "= 'B-2081'", ">= 'B-2' AND \"NormalizedArticleNumber\" < 'B-3'" })
        {
            var plan = string.Join(" | ", await ColumnAsync(check,
                $"EXPLAIN QUERY PLAN SELECT \"Id\" FROM \"Products\" WHERE \"OrganizationId\" = 'X' AND \"NormalizedArticleNumber\" {condition};"));
            Assert.Contains("INDEX IX_Products_OrganizationId_NormalizedArticleNumber", plan, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Variants_skus_and_barcodes_are_unique_and_barcodes_are_optional()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var size38 = (await db.ProductVariants.SingleAsync(v => v.Id == shop.VariantId)).SizeId;
            db.ProductVariants.Add(new ProductVariant(shop.ProductId, null, size38, "OTHER-SKU", 1m)); // same size again
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = host.CreateDbContext())
        {
            db.ProductVariants.Add(new ProductVariant(shop.ProductId, null, null, "B-2081-38", 1m)); // SKU taken
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = host.CreateDbContext())
        {
            db.ProductBarcodes.Add(new ProductBarcode(shop.VariantId, "4006381333931", BarcodeKind.Ean13, isPrimary: true));
            await db.SaveChangesAsync();
        }

        await using (var db = host.CreateDbContext())
        {
            db.ProductBarcodes.Add(new ProductBarcode(shop.SecondVariantId, "4006381333931", BarcodeKind.Ean13, isPrimary: true));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = host.CreateDbContext())
        {
            db.ProductBarcodes.Add(new ProductBarcode(shop.VariantId, "B-2081-38", BarcodeKind.Code128, isPrimary: true)); // second primary
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using var check = host.CreateDbContext();
        Assert.Equal(0, await check.ProductBarcodes.CountAsync(b => b.ProductVariantId == shop.SecondVariantId)); // fine without one
    }

    [Fact]
    public async Task Supplier_article_references_are_kept_apart_from_the_shop_article_number()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var first = new Supplier(shop.OrganizationId, "S1", "Service Shoes");
            var second = new Supplier(shop.OrganizationId, "S2", "Stylo Wholesale");
            var other = new Product(shop.OrganizationId, "LAD-001", "Ladies pump", shop.CategoryId, 1m);
            db.AddRange(first, second, other,
                new SupplierProductReference(first.Id, shop.ProductId, "A-100"),
                new SupplierProductReference(second.Id, other.Id, "a-100")); // two suppliers, same reference, different shop articles
            await db.SaveChangesAsync();

            db.Add(new SupplierProductReference(first.Id, other.Id, "a-100")); // same supplier, same reference in other capitals
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Posted_documents_and_their_lines_cannot_be_changed_even_with_direct_sql()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        Guid draftId;
        await using (var db = host.CreateDbContext())
        {
            var posted = new StockAdjustment(shop.BranchId, shop.WarehouseId, Today, AdjustmentReason.OpeningStock);
            posted.AddLine(shop.VariantId, 12, 1_450m);
            var draft = new StockAdjustment(shop.BranchId, shop.WarehouseId, Today, AdjustmentReason.Found);
            draft.AddLine(shop.VariantId, 1, 1_450m);
            db.StockAdjustments.AddRange(posted, draft);
            await db.SaveChangesAsync();
            posted.Post("ADJ-000001", host.Clock.Now.UtcDateTime, shop.UserId);
            await db.SaveChangesAsync();
            draftId = draft.Id;
        }

        // Through the application's data layer.
        await using (var db = host.CreateDbContext())
        {
            var posted = await db.StockAdjustments.Include(a => a.Lines).SingleAsync(a => a.Status == DocumentStatus.Posted);
            db.StockAdjustments.Remove(posted);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        // Directly in the database (one connection held open: the TEMP table below exists only on it).
        await using (var db = host.CreateDbContext())
        {
            await db.Database.OpenConnectionAsync();
            const string postedFilter = "\"StockAdjustmentId\" IN (SELECT \"Id\" FROM \"StockAdjustments\" WHERE \"Status\" = 'Posted')";
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"StockAdjustments\" SET \"Notes\" = 'edited' WHERE \"Status\" = 'Posted';"));
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"StockAdjustments\" SET \"Status\" = 'Draft' WHERE \"Status\" = 'Posted';"));
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"StockAdjustments\" WHERE \"Status\" = 'Posted';"));
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync($"UPDATE \"StockAdjustmentLines\" SET \"QuantityChange\" = 99 WHERE {postedFilter};"));
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync($"DELETE FROM \"StockAdjustmentLines\" WHERE {postedFilter};"));
            await db.Database.ExecuteSqlRawAsync($"CREATE TEMP TABLE \"Copy\" AS SELECT * FROM \"StockAdjustmentLines\" WHERE {postedFilter};");
            await db.Database.ExecuteSqlRawAsync("UPDATE \"Copy\" SET \"Id\" = '11111111-1111-1111-1111-111111111111', \"LineNumber\" = 2;");
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("INSERT INTO \"StockAdjustmentLines\" SELECT * FROM \"Copy\";"));

            // A posted document needs its number.
            var draftKey = draftId.ToString().ToUpperInvariant();
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlAsync(
                $"UPDATE \"StockAdjustments\" SET \"Status\" = 'Posted' WHERE \"Id\" = {draftKey};"));
        }

        // Drafts stay editable.
        await using (var db = host.CreateDbContext())
        {
            var draft = await db.StockAdjustments.Include(a => a.Lines).SingleAsync(a => a.Id == draftId);
            draft.SetNotes("Found in the back room");
            draft.AddLine(shop.SecondVariantId, 2, 1_450m);
            await db.SaveChangesAsync();
            db.StockAdjustments.Remove(draft);
            await db.SaveChangesAsync();
        }

        await using var check = host.CreateDbContext();
        var kept = await check.StockAdjustments.Include(a => a.Lines).SingleAsync();
        Assert.Equal(("ADJ-000001", 12), (kept.Number, Assert.Single(kept.Lines).QuantityChange));
    }

    [Fact]
    public async Task Ledger_rows_are_append_only()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync(); // writes a login history row
        await using var db = host.CreateDbContext();
        Assert.True(await db.LoginHistories.AnyAsync());
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"LoginHistories\" SET \"Succeeded\" = 0;"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"LoginHistories\";"));

        var row = await db.LoginHistories.FirstAsync();
        db.LoginHistories.Remove(row);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task An_unbalanced_journal_entry_cannot_be_posted_and_a_reversal_corrects_a_posted_one()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        Guid draftId;
        await using (var db = host.CreateDbContext())
        {
            // 1000 "Cash in shop" and 4000 "Sales" are system accounts created at setup.
            var cash = await db.Accounts.SingleAsync(a => a.OrganizationId == shop.OrganizationId && a.Code == SystemAccounts.CashInShop);
            var sales = new Account(shop.OrganizationId, "4900", "Other income", AccountType.Income, null, isPostable: true);
            var entry = new JournalEntry(shop.BranchId, Today, "Cash sales");
            entry.Debit(cash.Id, 5_000.25m);
            entry.Credit(sales.Id, 5_000.25m);
            var draft = new JournalEntry(shop.BranchId, Today, "Draft");
            draft.Debit(cash.Id, 10m);
            draft.Credit(sales.Id, 10m);
            db.AddRange(sales, entry, draft);
            await db.SaveChangesAsync();
            entry.Post("JV-000001", host.Clock.Now.UtcDateTime, shop.UserId);
            await db.SaveChangesAsync();

            var reversal = entry.CreateReversal(Today, "Reversal of JV-000001");
            db.JournalEntries.Add(reversal);
            await db.SaveChangesAsync();
            reversal.Post("JV-000002", host.Clock.Now.UtcDateTime, shop.UserId);
            await db.SaveChangesAsync();
            draftId = draft.Id;
        }

        await using var check = host.CreateDbContext();
        var id = draftId.ToString().ToUpperInvariant();
        await check.Database.ExecuteSqlAsync($"UPDATE \"JournalEntryLines\" SET \"Debit\" = 1100 WHERE \"JournalEntryId\" = {id} AND \"LineNumber\" = 1;"); // drafts may change
        Assert.Equal(1, await check.JournalEntryLines.CountAsync(l => l.JournalEntryId == draftId && l.Debit == 11m));
        await Assert.ThrowsAsync<SqliteException>(() => check.Database.ExecuteSqlAsync(
            $"UPDATE \"JournalEntries\" SET \"Status\" = 'Posted', \"Number\" = 'JV-000003' WHERE \"Id\" = {id};"));

        var balances = await check.JournalEntryLines
            .Where(l => check.JournalEntries.Any(e => e.Id == l.JournalEntryId && e.Status == DocumentStatus.Posted))
            .GroupBy(l => l.AccountId).Select(g => g.Sum(l => l.Debit) - g.Sum(l => l.Credit)).ToListAsync();
        Assert.All(balances, b => Assert.Equal(0m, b)); // the reversal cancels the entry exactly
    }

    [Fact]
    public async Task Concurrent_edits_of_the_same_record_are_detected()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        await using var first = host.CreateDbContext();
        await using var second = host.CreateDbContext();
        var a = await first.ProductVariants.SingleAsync(v => v.Id == shop.VariantId);
        var b = await second.ProductVariants.SingleAsync(v => v.Id == shop.VariantId);
        Assert.Equal(1L, a.Version);

        a.ChangeSalePrice(2_599m);
        await first.SaveChangesAsync();
        Assert.Equal(2L, a.Version);

        b.ChangeSalePrice(2_299m);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        await using var check = host.CreateDbContext();
        Assert.Equal(2_599m, (await check.ProductVariants.SingleAsync(v => v.Id == shop.VariantId)).SalePrice);
    }

    [Fact]
    public async Task Two_computers_cannot_take_the_same_invoice_number()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var first = host.CreateDbContext();
        await using var second = host.CreateDbContext();
        var one = await first.DocumentSequences.SingleAsync(s => s.DocumentType == DocumentType.Sale);
        var two = await second.DocumentSequences.SingleAsync(s => s.DocumentType == DocumentType.Sale);

        Assert.Equal("DH-000001", one.Allocate());
        Assert.Equal("DH-000001", two.Allocate());
        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        // The second computer reloads and gets the next number.
        await using var retry = host.CreateDbContext();
        Assert.Equal("DH-000002", (await retry.DocumentSequences.SingleAsync(s => s.DocumentType == DocumentType.Sale)).Allocate());
    }

    [Fact]
    public async Task A_sale_or_payment_cannot_be_saved_twice()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        var key = Guid.CreateVersion7();
        await using (var db = host.CreateDbContext())
        {
            db.Sales.Add(new Sale(shop.BranchId, shop.WarehouseId, null, null, shop.UserId, key, Today));
            await db.SaveChangesAsync();
        }

        await using var again = host.CreateDbContext();
        again.Sales.Add(new Sale(shop.BranchId, shop.WarehouseId, null, null, shop.UserId, key, Today)); // a double click resent it
        await Assert.ThrowsAsync<DbUpdateException>(() => again.SaveChangesAsync());
    }

    [Fact]
    public async Task Master_records_are_soft_deleted_and_hidden_but_kept()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var brand = new Brand(shop.OrganizationId, "Stylo");
            db.Brands.Add(brand);
            await db.SaveChangesAsync();
            db.Brands.Remove(brand);
            await db.SaveChangesAsync();
        }

        await using var check = host.CreateDbContext();
        Assert.Empty(await check.Brands.ToListAsync());
        var deleted = await check.Brands.IgnoreQueryFilters().SingleAsync();
        Assert.True(deleted.IsDeleted);
        Assert.Equal(host.Clock.Now.UtcDateTime, deleted.DeletedAtUtc);
    }

    [Fact]
    public async Task Stock_is_kept_per_warehouse_and_branch()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await CreateShopAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var godown = new Warehouse(shop.BranchId, "Godown", isDefault: false);
            db.Warehouses.Add(godown);
            var main = new InventoryBalance(shop.WarehouseId, shop.VariantId);
            main.Receive(StockState.Good, 10, 1_450m, host.Clock.Now.UtcDateTime);
            var back = new InventoryBalance(godown.Id, shop.VariantId);
            back.Receive(StockState.Good, 4, 1_450m, host.Clock.Now.UtcDateTime);
            db.InventoryBalances.AddRange(main, back);
            await db.SaveChangesAsync();

            db.InventoryBalances.Add(new InventoryBalance(shop.WarehouseId, shop.VariantId)); // a second balance row for the same place
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using var check = host.CreateDbContext();
        var branchStock = await check.InventoryBalances
            .Where(b => check.Warehouses.Any(w => w.Id == b.WarehouseId && w.BranchId == shop.BranchId))
            .SumAsync(b => b.QuantityOnHand);
        Assert.Equal(14, branchStock);
    }
}

using System.Diagnostics;
using System.Globalization;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Settings;
using Microsoft.Data.Sqlite;

namespace Apex.SolePOS.Benchmark;

/// <summary>
/// Fills a new folder with a large invented shop. The program itself sets up the shop, one article and one sale; those
/// real rows are then repeated with new keys, dates, articles and amounts, so every row has the shape the program
/// writes. Stock, cash and the accounts are kept in agreement, which <see cref="CrashTest.VerifyAsync"/> confirms.
/// </summary>
internal static class LargeShop
{
    private const int Articles = 10_000;
    private const int VariantsPerArticle = 10;
    private const int Days = 3 * 365;
    private const int LeftInStock = 5;

    public static async Task CreateAsync(string folder, int saleLines)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new InvalidOperationException($"{folder} is not empty. The benchmark only works in a new folder.");
        }

        Directory.CreateDirectory(Path.Combine(folder, "Data"));
        var watch = Stopwatch.StartNew();
        string file;
        Guid article, saleId;
        await using (var host = await BenchmarkHost.OpenAsync(folder, signIn: false))
        {
            file = host.DatabaseFile;
            var password = BenchmarkHost.Password;
            await host.Get<SetupService>().CompleteSetupAsync(new SetupRequest(InstallationMode.Standalone,
                new BusinessDetails("Benchmark Shoe Shop", "Main Branch", "Test Street", ReceiptFooter: "Thank you!"), null,
                new AdministratorAccount("Benchmark Owner", BenchmarkHost.Owner, password, password), new OpeningSetup("Main Store", 0m, null),
                HardwareSettings.None, new BackupSettings(Path.Combine(folder, "Backups"), BackupSchedule.Off, new TimeOnly(21, 0), 30)));
            var signedIn = await host.Get<AuthenticationService>().LoginAsync(BenchmarkHost.Owner, password);
            host.Get<CurrentSession>().SignIn(signedIn.User!);

            var category = (await host.Get<CatalogService>().GetCategoriesAsync())[0].Id;
            var products = host.Get<ProductService>();
            article = await products.CreateAsync(new ProductInput("10000", "Benchmark Shoe", category, 2_000m, 3_500m, Brand: "Benchmark"),
                new VariantPlan(SizeSystem.EU, ["Black", "Brown"], ["38", "39", "40", "41", "42"]));
            var variants = (await products.GetDetailsAsync(article)).Variants;
            var stock = host.Get<StockService>();
            var warehouse = (await stock.GetWarehousesAsync())[0].Id;
            await stock.PostOpeningStockAsync(new OpeningStockRequest(article, warehouse, [.. variants.Select(v => new OpeningStockLine(v.Id, 6))]));
            var shifts = host.Get<ShiftService>();
            var shift = await shifts.OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(0m)));
            var sales = host.Get<SaleService>();
            var cash = (await sales.GetTillAsync()).PaymentMethods.Single(m => m.Name == SystemPaymentMethods.Cash).Id;
            saleId = (await sales.CompleteAsync(new CompleteSaleRequest(Guid.CreateVersion7(), [new SaleLineInput(variants[0].Id, 1, 3_500m, 0m)],
                [new SalePaymentInput(cash, 3_500m, null, null)]))).SaleId;
            await shifts.CloseShiftAsync(new CloseShiftRequest(shift.Id, CashCountInput.Total(3_500m)));
        }

        SqliteConnection.ClearAllPools();
        Fill(file, article, saleId, saleLines);
        Console.WriteLine($"Created in {watch.Elapsed.TotalSeconds:0} s: {new FileInfo(file).Length / 1048576.0:N0} MB");
    }

    private static string Key(Guid id) => id.ToString().ToUpperInvariant();

    private static void Fill(string file, Guid article, Guid saleId, int saleLines)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        Execute(connection, "PRAGMA foreign_keys=OFF; PRAGMA synchronous=OFF; PRAGMA cache_size=-400000;");
        var triggers = Rows(connection, "SELECT name, sql FROM sqlite_master WHERE type='trigger'");
        using var transaction = connection.BeginTransaction();
        foreach (var trigger in triggers)
        {
            Execute(connection, $"DROP TRIGGER \"{trigger["name"]}\"");
        }

        var (sale, product) = (Key(saleId), Key(article));
        var saleRow = One(connection, "Sales", $"Id='{sale}'");
        var lineRow = One(connection, "SaleLines", $"SaleId='{sale}'");
        var paymentRow = One(connection, "SalePayments", $"SaleId='{sale}'");
        var outRow = One(connection, "InventoryTransactions", $"SourceDocumentId='{sale}'");
        var openingRow = One(connection, "InventoryTransactions", "Type='Opening' LIMIT 1");
        var journalRow = One(connection, "JournalEntries", $"SourceDocumentId='{sale}'");
        var journalLines = Rows(connection, $"SELECT * FROM JournalEntryLines WHERE JournalEntryId='{journalRow["Id"]}' ORDER BY LineNumber");
        var openingJournal = One(connection, "JournalEntries", "SourceDocumentType='StockAdjustment' LIMIT 1");
        var openingLines = Rows(connection, $"SELECT * FROM JournalEntryLines WHERE JournalEntryId='{openingJournal["Id"]}' ORDER BY LineNumber");
        var receiptRow = One(connection, "ReceiptSnapshots", $"DocumentId='{sale}'");
        var auditRows = Rows(connection, $"SELECT * FROM AuditLogs WHERE EntityId='{saleId}' OR EntityId='{sale}'");
        var shiftRow = One(connection, "CashierShifts", "Status='Closed' LIMIT 1");
        var productRow = One(connection, "Products", $"Id='{product}'");
        var variantRows = Rows(connection, $"SELECT * FROM ProductVariants WHERE ProductId='{product}' ORDER BY Sku");
        var balanceRow = One(connection, "InventoryBalances", $"ProductVariantId='{variantRows[0]["Id"]}'");
        var sizes = variantRows.ToDictionary(v => (string)v["Id"]!, v => One(connection, "InventoryTransactions", $"ProductVariantId='{v["Id"]}' AND Type='Opening'"));

        // Articles: numbers of every kind the shop uses, some very long names.
        var count = Articles * VariantsPerArticle;
        var (variantIds, productIds, prices, costs) = (new string[count], new string[count], new long[count], new long[count]);
        using (var addProduct = new Inserter(connection, "Products", productRow))
        using (var addVariant = new Inserter(connection, "ProductVariants", variantRows[0]))
        {
            for (var p = 0; p < Articles; p++)
            {
                var (retail, cost) = (250_000L + (p % 60 * 10_000L), 150_000L + (p % 60 * 5_000L));
                var id = p == 0 ? product : Key(Guid.CreateVersion7());
                var number = (p % 3) switch { 0 => $"{10_000 + p}", 1 => $"AB-{10_000 + p}", _ => $"0{10_000 + p}" };
                if (p > 0)
                {
                    addProduct.Add(("Id", id), ("ArticleNumber", number), ("NormalizedArticleNumber", number), ("Name", $"{Names[p % Names.Length]} {p}"),
                        ("DefaultSalePrice", retail), ("PurchaseCost", cost));
                }

                for (var v = 0; v < VariantsPerArticle; v++)
                {
                    var (template, index) = (variantRows[v], (p * VariantsPerArticle) + v);
                    (productIds[index], prices[index], costs[index]) = (id, p == 0 ? 350_000L : retail, p == 0 ? 200_000L : cost);
                    variantIds[index] = p == 0 ? (string)template["Id"]! : Key(Guid.CreateVersion7());
                    if (p > 0)
                    {
                        addVariant.Add(("Id", variantIds[index]), ("ProductId", id), ("Sku", ((string)template["Sku"]!).Replace("10000", number, StringComparison.Ordinal)),
                            ("ColourId", template["ColourId"]), ("SizeId", template["SizeId"]), ("VariantKey", template["VariantKey"]), ("SalePrice", retail), ("CostPrice", cost));
                    }
                }
            }
        }

        // Which variant every line sells: a tenth of the articles make half of the sales.
        var random = new Random(29);
        var sold = new int[count];
        var picks = new int[saleLines];
        for (var i = 0; i < saleLines; i++)
        {
            picks[i] = VariantsPerArticle + (random.Next(2) == 0 ? random.Next((count / 10) - VariantsPerArticle) : random.Next(count - VariantsPerArticle));
            sold[picks[i]]++;
        }

        var start = DateTime.UtcNow.Date.AddDays(-Days);
        var before = Stamp(start.AddDays(-1));
        var stock = new int[count];
        long openingValue = 0;
        using (var addOpening = new Inserter(connection, "InventoryTransactions", openingRow))
        using (var addBalance = new Inserter(connection, "InventoryBalances", balanceRow))
        {
            for (var i = VariantsPerArticle; i < count; i++)
            {
                stock[i] = sold[i] + LeftInStock;
                var size = sizes[(string)variantRows[i % VariantsPerArticle]["Id"]!];
                openingValue += stock[i] * costs[i];
                addOpening.Add(("Id", Key(Guid.CreateVersion7(new DateTimeOffset(start)))), ("ProductId", productIds[i]), ("ProductVariantId", variantIds[i]),
                    ("QuantityChange", stock[i]), ("BalanceAfter", stock[i]), ("UnitCost", costs[i] * 100), ("ValueChange", stock[i] * costs[i]),
                    ("SourceLineId", Key(Guid.CreateVersion7())), ("Colour", size["Colour"]), ("Size", size["Size"]), ("OccurredAtUtc", before), ("BusinessDate", Day(start.AddDays(-1))));
                addBalance.Add(("Id", Key(Guid.CreateVersion7())), ("ProductVariantId", variantIds[i]), ("QuantityOnHand", LeftInStock),
                    ("AverageUnitCost", costs[i] * 100), ("StockValue", LeftInStock * costs[i]));
            }
        }

        var journalNumber = 100L;
        AddJournal(connection, openingJournal, openingLines, Guid.CreateVersion7(), $"JV-{journalNumber++:000000}", start.AddDays(-1), [openingValue, openingValue], "Opening stock");
        AddSales(connection, new Templates(saleRow, lineRow, paymentRow, outRow, journalRow, journalLines, receiptRow, auditRows, shiftRow, sizes, variantRows),
            picks, stock, variantIds, productIds, prices, costs, start, ref journalNumber);

        Execute(connection, $"UPDATE DocumentSequences SET NextNumber={journalNumber} WHERE DocumentType='JournalEntry'");
        foreach (var trigger in triggers)
        {
            Execute(connection, (string)trigger["sql"]!);
        }

        transaction.Commit();
        // No ANALYZE here: the program must cope with what it finds, as in a real shop.
        Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
    }

    private static readonly string[] Names =
    [
        "Ladies Formal Heel", "Men Leather Oxford", "Kids School Shoe", "Bridal Sandal with Stones", "Peshawari Chappal", "Running Shoe",
        "Handmade Double Sole Premium Leather Peshawari Chappal with Extra Soft Inner Sole and Stitched Border (Wedding Collection)",
    ];

    private sealed record Templates(Dictionary<string, object?> Sale, Dictionary<string, object?> Line, Dictionary<string, object?> Payment, Dictionary<string, object?> Out,
        Dictionary<string, object?> Journal, List<Dictionary<string, object?>> JournalLines, Dictionary<string, object?> Receipt, List<Dictionary<string, object?>> Audits,
        Dictionary<string, object?> Shift, Dictionary<string, Dictionary<string, object?>> Sizes, List<Dictionary<string, object?>> Variants);

    private static void AddSales(SqliteConnection connection, Templates t, int[] picks, int[] stock, string[] variantIds, string[] productIds, long[] prices, long[] costs,
        DateTime start, ref long journalNumber)
    {
        using var addSale = new Inserter(connection, "Sales", t.Sale);
        using var addLine = new Inserter(connection, "SaleLines", t.Line);
        using var addPayment = new Inserter(connection, "SalePayments", t.Payment);
        using var addOut = new Inserter(connection, "InventoryTransactions", t.Out);
        using var addJournal = new Inserter(connection, "JournalEntries", t.Journal);
        using var addJournalLine = new Inserter(connection, "JournalEntryLines", t.JournalLines[0]);
        using var addReceipt = new Inserter(connection, "ReceiptSnapshots", t.Receipt);
        using var addAudit = new Inserter(connection, "AuditLogs", t.Audits[0]);
        using var addShift = new Inserter(connection, "CashierShifts", t.Shift);
        var (number, day, shiftId, shiftCash, shifts) = (2, -1, string.Empty, 0L, 100);
        var sales = (picks.Length * 2 / 5) + 1;
        for (int i = 0, s = 0; i < picks.Length; s++)
        {
            var today = (int)((long)s * Days / sales);
            if (today != day)
            {
                CloseShift();
                (day, shiftId, shiftCash) = (today, Key(Guid.CreateVersion7(new DateTimeOffset(start.AddDays(today)))), 0);
            }

            var at = start.AddDays(day).AddHours(5).AddSeconds(s * 37 % 36_000);
            var (id, stamp, date) = (Guid.CreateVersion7(new DateTimeOffset(at)), Stamp(at), Day(at));
            var (key, invoice, total, cost) = (Key(id), $"DH-{number++:000000}", 0L, 0L);
            for (var (line, lines) = (1, Math.Min((s % 4) + 1, picks.Length - i)); line <= lines; line++, i++)
            {
                var v = picks[i];
                var lineId = Key(Guid.CreateVersion7(new DateTimeOffset(at)));
                var size = t.Sizes[(string)t.Variants[v % VariantsPerArticle]["Id"]!];
                (total, cost, stock[v]) = (total + prices[v], cost + costs[v], stock[v] - 1);
                addLine.Add(("Id", lineId), ("SaleId", key), ("LineNumber", line), ("ProductVariantId", variantIds[v]), ("UnitPrice", prices[v]), ("GrossAmount", prices[v]),
                    ("NetAmount", prices[v]), ("UnitCost", costs[v] * 100));
                addOut.Add(("Id", Key(Guid.CreateVersion7(new DateTimeOffset(at)))), ("ProductId", productIds[v]), ("ProductVariantId", variantIds[v]), ("BalanceAfter", stock[v]),
                    ("UnitCost", costs[v] * 100), ("ValueChange", -costs[v]), ("Colour", size["Colour"]), ("Size", size["Size"]), ("OccurredAtUtc", stamp), ("BusinessDate", date),
                    ("SourceDocumentId", key), ("SourceDocumentNumber", invoice), ("SourceLineId", lineId));
            }

            shiftCash += total;
            addSale.Add(("Id", key), ("Number", invoice), ("IdempotencyKey", Key(Guid.CreateVersion7())), ("BusinessDate", date), ("CashierShiftId", shiftId), ("AmountPaid", total),
                ("GrandTotal", total), ("Subtotal", total), ("CreatedAtUtc", stamp), ("PostedAtUtc", stamp), ("UpdatedAtUtc", stamp));
            addPayment.Add(("Id", Key(Guid.CreateVersion7(new DateTimeOffset(at)))), ("SaleId", key), ("Amount", total));
            var journal = Key(Guid.CreateVersion7(new DateTimeOffset(at)));
            addJournal.Add(("Id", journal), ("Number", $"JV-{journalNumber++:000000}"), ("SourceDocumentId", key), ("EntryDate", date), ("Description", $"{invoice}: sale to a walk-in customer"),
                ("TotalDebit", total + cost), ("TotalCredit", total + cost), ("CreatedAtUtc", stamp), ("PostedAtUtc", stamp), ("UpdatedAtUtc", stamp));
            for (var l = 0; l < t.JournalLines.Count; l++)
            {
                var (row, amount) = (t.JournalLines[l], l < 2 ? total : cost);
                addJournalLine.Add(("Id", Key(Guid.CreateVersion7(new DateTimeOffset(at)))), ("JournalEntryId", journal), ("AccountId", row["AccountId"]), ("LineNumber", l + 1),
                    ("Debit", (long)row["Debit"]! > 0 ? amount : 0L), ("Credit", (long)row["Credit"]! > 0 ? amount : 0L));
            }

            addReceipt.Add(("Id", Key(Guid.CreateVersion7())), ("DocumentId", key), ("CreatedAtUtc", stamp));
            foreach (var audit in t.Audits.Take(1))
            {
                addAudit.Add(("Id", audit["Id"] is long ? null : Key(Guid.CreateVersion7(new DateTimeOffset(at)))), ("EntityId", id.ToString()), ("OccurredAtUtc", stamp));
            }
        }

        CloseShift();
        Execute(connection, $"UPDATE DocumentSequences SET NextNumber={number} WHERE DocumentType='Sale'");

        void CloseShift()
        {
            if (day < 0)
            {
                return;
            }

            var opened = start.AddDays(day).AddHours(5);
            addShift.Add(("Id", shiftId), ("Number", $"SH-{shifts++:000000}"), ("BusinessDate", Day(opened)), ("OpenedAtUtc", Stamp(opened)), ("ClosedAtUtc", Stamp(opened.AddHours(10))),
                ("ExpectedCash", shiftCash), ("CountedCash", shiftCash));
        }
    }

    private static void AddJournal(SqliteConnection connection, Dictionary<string, object?> entry, List<Dictionary<string, object?>> lines, Guid source, string number, DateTime at,
        long[] amounts, string description)
    {
        using var addJournal = new Inserter(connection, "JournalEntries", entry);
        using var addLine = new Inserter(connection, "JournalEntryLines", lines[0]);
        var id = Key(Guid.CreateVersion7());
        addJournal.Add(("Id", id), ("Number", number), ("SourceDocumentId", Key(source)), ("EntryDate", Day(at)), ("Description", description), ("TotalDebit", amounts[0]),
            ("TotalCredit", amounts[0]), ("PostedAtUtc", Stamp(at)));
        for (var l = 0; l < lines.Count; l++)
        {
            addLine.Add(("Id", Key(Guid.CreateVersion7())), ("JournalEntryId", id), ("AccountId", lines[l]["AccountId"]), ("LineNumber", l + 1),
                ("Debit", (long)lines[l]["Debit"]! > 0 ? amounts[l] : 0L), ("Credit", (long)lines[l]["Credit"]! > 0 ? amounts[l] : 0L));
        }
    }

    private static string Stamp(DateTime at) => at.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);

    private static string Day(DateTime at) => at.AddHours(5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); // the shop's own day

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static Dictionary<string, object?> One(SqliteConnection connection, string table, string where) => Rows(connection, $"SELECT * FROM \"{table}\" WHERE {where}")[0];

    private static List<Dictionary<string, object?>> Rows(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i), StringComparer.Ordinal));
        }

        return rows;
    }

    /// <summary>Adds copies of one real row with some columns changed.</summary>
    private sealed class Inserter : IDisposable
    {
        private readonly SqliteCommand _command;
        private readonly Dictionary<string, SqliteParameter> _parameters = new(StringComparer.Ordinal);

        public Inserter(SqliteConnection connection, string table, Dictionary<string, object?> template)
        {
            _command = connection.CreateCommand();
            var names = template.Keys.ToList();
            _command.CommandText = $"INSERT INTO \"{table}\" ({string.Join(',', names.Select(n => $"\"{n}\""))}) VALUES ({string.Join(',', names.Select((_, i) => $"$p{i}"))})";
            for (var i = 0; i < names.Count; i++)
            {
                _parameters[names[i]] = _command.Parameters.AddWithValue($"$p{i}", template[names[i]] ?? DBNull.Value);
            }

            _command.Prepare();
        }

        public void Add(params (string Column, object? Value)[] changes)
        {
            foreach (var (column, value) in changes)
            {
                _parameters[column].Value = value ?? DBNull.Value;
            }

            _command.ExecuteNonQuery();
        }

        public void Dispose() => _command.Dispose();
    }
}

using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Domain.Finance;
using Microsoft.Data.Sqlite;

namespace Apex.SolePOS.Benchmark;

/// <summary>
/// The program is killed while it sells (as in a power cut) and the data is checked afterwards: every sale the till
/// confirmed is there, no sale is there in part, and stock, cash and the accounts agree.
/// </summary>
internal static class CrashTest
{
    public static async Task SellAsync(string folder)
    {
        await using var host = await BenchmarkHost.OpenAsync(folder);
        var sales = host.Get<SaleService>();
        var shifts = host.Get<ShiftService>();
        if ((await shifts.GetDeskAsync()).Shift is null)
        {
            var desk = await shifts.GetDeskAsync();
            await shifts.OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(desk.SuggestedOpening ?? 0m)));
        }

        var till = await sales.GetTillAsync();
        var cash = till.PaymentMethods.Single(m => m.Name == SystemPaymentMethods.Cash).Id;
        var random = new Random();
        while (true)
        {
            var article = (await sales.LookupAsync($"{10_000 + (random.Next(1, 3_000) * 3)}")).Article!;
            if (article.Variants.FirstOrDefault(v => v.Available > 0) is not { } variant)
            {
                continue;
            }

            var result = await sales.CompleteAsync(new CompleteSaleRequest(Guid.CreateVersion7(), [new SaleLineInput(variant.VariantId, 1, variant.RetailPrice, 0m)],
                [new SalePaymentInput(cash, variant.RetailPrice, null, null)]));
            Console.WriteLine($"SOLD {result.Number}"); // the till has shown "completed"
            await Console.Out.FlushAsync();
        }
    }

    public static async Task<bool> VerifyAsync(string folder)
    {
        await using var host = await BenchmarkHost.OpenAsync(folder);
        await using var connection = new SqliteConnection($"Data Source={host.DatabaseFile};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        var problems = new List<string>();
        async Task<object?> Ask(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteScalarAsync();
        }

        async Task NoneAsync(string what, string sql)
        {
            if (await Ask(sql) is long found && found > 0)
            {
                problems.Add($"{what}: {found}");
            }
        }

        if (await Ask("PRAGMA quick_check") as string != "ok")
        {
            problems.Add("the database file is damaged");
        }

        const string Source = "SourceDocumentType='Sale' AND SourceDocumentId=s.Id";
        await NoneAsync("sales without lines", "SELECT COUNT(*) FROM Sales s WHERE NOT EXISTS (SELECT 1 FROM SaleLines l WHERE l.SaleId=s.Id)");
        await NoneAsync("sales without a payment", "SELECT COUNT(*) FROM Sales s WHERE NOT EXISTS (SELECT 1 FROM SalePayments p WHERE p.SaleId=s.Id)");
        await NoneAsync("sales without accounts", $"SELECT COUNT(*) FROM Sales s WHERE NOT EXISTS (SELECT 1 FROM JournalEntries j WHERE {Source})");
        await NoneAsync("sales without stock movement", $"SELECT COUNT(*) FROM Sales s WHERE NOT EXISTS (SELECT 1 FROM InventoryTransactions t WHERE {Source})");
        await NoneAsync("sales that are not posted", "SELECT COUNT(*) FROM Sales WHERE Status<>'Posted'");
        await NoneAsync("negative stock", "SELECT COUNT(*) FROM InventoryBalances WHERE QuantityOnHand<0");
        problems.AddRange((await host.Get<PeriodService>().CheckAsync()).Where(c => !c.IsOk).Select(c => $"{c.Name}: {c.Detail}"));
        problems.AddRange((await host.Get<StockReportService>().ReconcileAsync()).Issues.Take(5).Select(i => $"stock {i.Check} {i.Item}: {i.Expected} vs {i.Actual}"));
        Console.WriteLine($"{await Ask("SELECT COUNT(*) FROM Sales")} sales, {await Ask("SELECT COUNT(*) FROM SaleLines")} lines, last {await Ask("SELECT MAX(Number) FROM Sales")}");
        problems.ForEach(p => Console.WriteLine($"PROBLEM {p}"));
        Console.WriteLine(problems.Count == 0 ? "OK: every sale is complete; stock, cash and accounts agree" : "NOT OK");
        return problems.Count == 0;
    }
}

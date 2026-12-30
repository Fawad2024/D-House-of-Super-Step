using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.AccountingTests;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Some figures are asked for in a special way so that they stay quick in a shop with a million sale lines (measured with
/// tools/Apex.SolePOS.Benchmark). These tests prove that the quick way gives the same figures as the plain one.
/// </summary>
public sealed class LargeShopTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Account_balances_leave_out_drafts_later_days_and_other_branches()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await till.Sales.CompleteAsync(Bill(new SaleLineInput(till.Variant("1056-BLK-36"), 1, Retail, 0m)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] }, Ct);

        Guid main, second;
        await using (var db = host.CreateDbContext())
        {
            var branch = await db.Branches.SingleAsync(Ct);
            var other = new Branch(branch.OrganizationId, "TWO", new Apex.SolePOS.Domain.Settings.BusinessDetails("D House of Super Steps", "Second Branch", "Quetta", InvoicePrefix: "TWO"), isDefault: false);
            db.Branches.Add(other);
            await db.SaveChangesAsync(Ct);
            (main, second) = (branch.Id, other.Id);
            var accounts = await db.Accounts.OrderBy(a => a.Code).Select(a => a.Id).Take(2).ToListAsync(Ct);

            // A draft, an entry of next week, one of the other branch and an older one, each with an amount of its own.
            JournalEntry Entry(Guid at, DateOnly day, decimal amount)
            {
                var entry = new JournalEntry(at, day, "Test entry");
                entry.Debit(accounts[0], amount);
                entry.Credit(accounts[1], amount);
                return entry;
            }

            db.JournalEntries.Add(Entry(main, Today, 10m));
            var posted = new[] { Entry(main, Today.AddDays(7), 200m), Entry(second, Today, 3_000m), Entry(main, Today.AddDays(-7), 40_000m) };
            db.JournalEntries.AddRange(posted);
            await db.SaveChangesAsync(Ct);
            for (var i = 0; i < posted.Length; i++)
            {
                posted[i].Post($"T-{i + 1}", host.Clock.GetUtcNow().UtcDateTime, userId: null);
            }

            await db.SaveChangesAsync(Ct);
        }

        await using var read = host.CreateDbContext();
        var lines = await (from l in read.JournalEntryLines.AsNoTracking() join j in read.JournalEntries.AsNoTracking() on l.JournalEntryId equals j.Id select new { Line = l, Entry = j }).ToListAsync(Ct);
        foreach (var to in new DateOnly?[] { null, Today, Today.AddDays(-1), Today.AddDays(30) })
        {
            foreach (var branches in new IReadOnlyList<Guid>?[] { null, [main], [second], [main, second] })
            {
                var plain = lines.Where(l => l.Entry.Status == DocumentStatus.Posted && (to is null || l.Entry.EntryDate <= to) && (branches is null || branches.Contains(l.Entry.BranchId)))
                    .GroupBy(l => l.Line.AccountId).ToDictionary(g => g.Key, g => g.Sum(l => l.Line.Debit - l.Line.Credit));
                var quick = await Ledger.BalancesAsync(read, to, branches, Ct);
                foreach (var account in plain.Keys.Union(quick.Keys))
                {
                    Assert.Equal(plain.GetValueOrDefault(account), quick.GetValueOrDefault(account));
                }
            }
        }
    }

    [Fact]
    public async Task Profit_by_article_and_the_cost_on_the_dashboard_equal_the_accounts_when_stock_also_moved_for_other_reasons()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host); // the opening stock is a movement of the same day which is not a sale
        var sold = await till.Sales.CompleteAsync(Bill(new SaleLineInput(till.Variant("1056-BLK-36"), 3, Retail, 0m)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 3 * Retail)] }, Ct);
        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(sold.SaleId, Ct)).Lines[0].SaleLineId;
        await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), sold.SaleId, [new Application.Sales.ReturnLineInput(line, 1, ReturnCondition.Resellable, "Too small")],
            till.Method(SystemPaymentMethods.Cash), null, null, null), Ct);

        var reports = host.Get<FinancialReportService>();
        var profit = await reports.GetProfitAsync(Today, Today, cancellationToken: Ct);
        Assert.True(profit.CostOfGoodsSold > 0);
        var table = await reports.RunAsync(FinancialReportKind.ProfitByArticle, Today, Today, cancellationToken: Ct);
        var row = Assert.Single(table.Rows);
        Assert.Contains(profit.CostOfGoodsSold, row.OfType<decimal>());
        Assert.Contains(profit.GrossProfit, row.OfType<decimal>());
    }

    [Fact]
    public async Task The_start_collects_what_sqlite_needs_to_choose_the_right_index()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        await host.Get<IDatabaseInitializer>().InitializeAsync(Ct);
        await using var connection = new SqliteConnection($"Data Source={host.DatabaseFile};Mode=ReadOnly");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_stat1 WHERE tbl IN ('InventoryTransactions', 'JournalEntryLines');";
        Assert.True((long)(await command.ExecuteScalarAsync(Ct))! > 0);
    }

    [Fact]
    public async Task A_backup_whose_database_copy_is_damaged_is_refused()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var backup = host.Get<IDatabaseBackup>();
        var copy = Path.Combine(host.Directory, "copy.db");
        await backup.BackupToAsync(copy, check: false, Ct);
        Assert.True((await host.Get<IDatabaseRestore>().CheckAsync(copy, Ct)).IsSound);

        // Overwrite some pages in the middle, as a failing disk would.
        await using (var file = File.OpenWrite(copy))
        {
            file.Position = 4096 * 20;
            await file.WriteAsync(new byte[4096 * 12], Ct);
        }

        Assert.False((await host.Get<IDatabaseRestore>().CheckAsync(copy, Ct)).IsSound);
    }
}

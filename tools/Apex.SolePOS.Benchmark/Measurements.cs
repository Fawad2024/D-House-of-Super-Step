using System.Diagnostics;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Dashboard;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Finance;

namespace Apex.SolePOS.Benchmark;

/// <summary>Times the daily work on the program's real services. Each line: the first time, then the middle and slowest of the repeats.</summary>
internal static class Measurements
{
    private static string s_only = string.Empty;

    /// <param name="only">Only the lines whose name contains this text; empty for all.</param>
    public static async Task RunAsync(string folder, string only)
    {
        s_only = only;
        var watch = Stopwatch.StartNew();
        await using var host = await BenchmarkHost.OpenAsync(folder);
        Console.WriteLine($"{"Open the data and sign in",-46}{watch.ElapsedMilliseconds,8} ms");
        var today = DateOnly.FromDateTime(host.Get<DisplayTimeZone>().ToLocal(DateTime.UtcNow));
        var yesterday = today.AddDays(-1);
        var sales = host.Get<SaleService>();
        var products = host.Get<ProductService>();

        await TimeAsync("Till: article by its number", 50, i => sales.LookupAsync($"{10_000 + (((i * 37) + 1) % 3_000 * 3)}"));
        await TimeAsync("Till: number with letters", 50, i => sales.LookupAsync($"AB-{10_001 + (i * 57 % 3_000 * 3)}"));
        await TimeAsync("Till: part of a name", 20, i => sales.LookupAsync($"chappal {i * 7}"));
        await TimeAsync("Products: first page", 10, _ => products.SearchAsync(new ProductQuery()));
        await TimeAsync("Products: search part of a name", 20, i => products.SearchAsync(new ProductQuery($"oxford {i}")));

        var shifts = host.Get<ShiftService>();
        var desk = await shifts.GetDeskAsync();
        if (desk.Shift is null)
        {
            await shifts.OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(desk.SuggestedOpening ?? 0m)));
        }

        await TimeAsync("Till: open the page", 10, _ => sales.GetTillAsync());
        var cash = (await sales.GetTillAsync()).PaymentMethods.Single(m => m.Name == SystemPaymentMethods.Cash).Id;
        var bills = new List<CompleteSaleRequest>();
        for (var i = 0; i < 100; i++)
        {
            var article = (await sales.LookupAsync($"{10_000 + (((i * 29) + 500) % 3_000 * 3)}")).Article!;
            var lines = article.Variants.Where(v => v.Available > 0).Take(3).Select(v => new SaleLineInput(v.VariantId, 1, v.RetailPrice, 0m)).ToList();
            if (lines.Count > 0)
            {
                bills.Add(new CompleteSaleRequest(Guid.CreateVersion7(), lines, [new SalePaymentInput(cash, lines.Sum(l => l.UnitPrice), null, null)]));
            }
        }

        await TimeAsync("Checkout: 3 items, everything posted", bills.Count, i => sales.CompleteAsync(bills[i]));
        await TimeAsync("Sales history: today", 5, _ => sales.GetSalesAsync(new SaleQuery(today, today)));

        var dashboard = host.Get<DashboardService>();
        var analysis = host.Get<DashboardAnalysisService>();
        await TimeAsync("Dashboard: cards", 5, _ => dashboard.GetOwnerFiguresAsync());
        await TimeAsync("Dashboard: alerts", 3, _ => dashboard.GetAlertsAsync());
        await TimeAsync("Dashboard: charts, today", 3, _ => analysis.GetAsync(new DashboardFilter(today, today)));
        await TimeAsync("Dashboard: charts, 30 days", 3, _ => analysis.GetAsync(new DashboardFilter(today.AddDays(-29), today)));
        await TimeAsync("Dashboard: charts, a year", 2, _ => analysis.GetAsync(new DashboardFilter(today.AddDays(-364), today)));

        // Every report of the catalogue for one month; the main ones for a year too.
        var reports = host.Get<ReportCenterService>();
        foreach (var report in reports.GetCatalog())
        {
            await ReportAsync(report, yesterday.AddDays(-29), "month");
        }

        foreach (var id in new[] { ReportId.MonthlySales, ReportId.ArticleSales, ReportId.ProfitAndLoss })
        {
            await ReportAsync(reports.GetCatalog().Single(r => r.Id == id), yesterday.AddDays(-364), "year");
        }

        await TimeAsync("Accounts: check of the books", 1, _ => host.Get<PeriodService>().CheckAsync());
        const string backupLine = "Backup, checked and compressed";
        if (backupLine.Contains(only, StringComparison.OrdinalIgnoreCase))
        {
            var backup = Stopwatch.StartNew();
            var path = await host.Get<BackupService>().CreateBackupAsync(Path.Combine(folder, "Backups"));
            Console.WriteLine($"{backupLine,-46}{backup.ElapsedMilliseconds,8} ms   {new FileInfo(path).Length / 1048576.0:N0} MB");
        }

        using var process = Process.GetCurrentProcess();
        Console.WriteLine($"Largest memory of this run: {process.PeakWorkingSet64 / 1048576.0:N0} MB");

        async Task ReportAsync(ReportDefinition definition, DateOnly from, string span)
        {
            var request = new ReportRequest(definition.Id, from, yesterday);
            if (definition.Has(ReportFilters.Customer) || definition.Has(ReportFilters.Account))
            {
                var parties = await reports.GetPartiesAsync(definition.Id);
                if (parties.Count == 0)
                {
                    return;
                }

                request = request with { ChoiceId = parties[0].Id };
            }

            try
            {
                await TimeAsync($"Report ({span}): {definition.Name}", 1, _ => reports.RunAsync(request));
            }
            catch (AppValidationException ex)
            {
                Console.WriteLine($"Report ({span}): {definition.Name}: {ex.Message}");
            }
        }
    }

    private static async Task TimeAsync(string name, int times, Func<int, Task> action)
    {
        if (!name.Contains(s_only, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var results = new List<double>();
        var allocated = GC.GetTotalAllocatedBytes();
        for (var i = 0; i < times; i++)
        {
            var watch = Stopwatch.StartNew();
            await action(i);
            results.Add(watch.Elapsed.TotalMilliseconds);
        }

        var rest = results.Skip(times > 1 ? 1 : 0).Order().ToList();
        var megabytes = (GC.GetTotalAllocatedBytes() - allocated) / 1048576.0 / times;
        Console.WriteLine($"{name,-46}{results[0],8:0} ms  middle {rest[rest.Count / 2],6:0}  slowest {rest[^1],6:0}   {megabytes,6:0.0} MB each");
    }
}

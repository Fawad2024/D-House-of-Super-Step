using System.Text;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.AccountingTests;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The Reports page: every report of the catalogue runs on a real database; the sales reports agree with the accounts;
/// the files carry exactly the totals on the screen; and the reports and files are protected by permission and logged.
/// </summary>
public sealed class ReportCenterTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time
    private const string Cash = SystemPaymentMethods.Cash;

    private static ReportCenterService Reports(TestHost host) => host.Get<ReportCenterService>();

    private static ReportRequest Request(ReportId id, DateOnly? from = null, DateOnly? to = null) => new(id, from ?? Today.AddDays(-30), to ?? Today);

    /// <summary>Two days of trading: sales with a discount and change, a return, expenses, a customer on account and an order.</summary>
    private static async Task<Till> TradeAsync(TestHost host)
    {
        var till = await TillAsync(host);
        var (_, boot) = await ArticleAsync(till, "3001", cost: 2_500m, retail: 4_000m, stock: 5);
        var first = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 3)) with { BillDiscount = 500m, Payments = [Pay(till, Cash, (3 * Retail) - 500m)] });
        await SpendAsync(host, "Electricity", 1_200m);
        host.Clock.Advance(TimeSpan.FromDays(1));
        await till.Sales.CompleteAsync(Bill(new SaleLineInput(boot, 2, 4_000m, 0m)) with { Payments = [Pay(till, Cash, 10_000m)] });
        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(first.SaleId)).Lines[0].SaleLineId;
        await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), first.SaleId, [new Application.Sales.ReturnLineInput(line, 1, Domain.Sales.ReturnCondition.Resellable, "Too small")],
            till.Method(Cash), null, null, null));
        await SpendAsync(host, "Tea and Refreshments", 300m);
        await host.Get<CustomerService>().SaveAsync(new SaveCustomerRequest(null, "Ayesha Khan", "0300-1234567", null, null, null, null, IsMember: true,
            Category: CustomerCategory.Regular, CreditLimit: 20_000m, Notes: null, AllowsMessages: false, OpeningBalance: 1_500m));
        var supplier = await host.Get<SupplierService>().CreateAsync(new SupplierInput("Stylo Traders", PaymentTermsDays: 30));
        await host.Get<PurchaseService>().CreateOrderAsync(new PurchaseOrderRequest(supplier, Today, null, [new OrderLineInput(till.Variant("1056-BLK-37"), 4, 2_000m)]),
            approve: true);
        return till;
    }

    [Fact]
    public async Task Every_report_in_the_catalogue_runs_for_the_owner_and_saves_to_every_kind_of_file()
    {
        await using var host = await TestHost.CreateAsync();
        await TradeAsync(host);
        var reports = Reports(host);
        var catalog = reports.GetCatalog();
        Assert.Equal(ReportCatalog.All.Count, catalog.Count); // the owner sees everything
        Assert.True(reports.CanExport);
        var choices = await reports.GetChoicesAsync();
        Assert.NotEmpty(choices.Categories);

        foreach (var definition in catalog)
        {
            var request = Request(definition.Id);
            if (definition.Has(ReportFilters.Customer) || definition.Has(ReportFilters.Account))
            {
                request = request with { ChoiceId = (await reports.GetPartiesAsync(definition.Id))[0].Id };
            }

            var report = await reports.RunAsync(request);
            Assert.Equal(definition.Name, report.Table.Title);
            Assert.All(report.Table.Rows, row => Assert.Equal(report.Table.Columns.Count, row.Length));
            if (report.Table.Totals is { } totals)
            {
                Assert.Equal(report.Table.Columns.Count, totals.Length);
            }

            Assert.False(string.IsNullOrWhiteSpace(report.PeriodText));
            using var csv = new MemoryStream();
            await reports.ExportAsync(report, report.Table, ReportFileFormat.Csv, csv, Branding);
            Assert.Contains(definition.Name, Encoding.UTF8.GetString(csv.ToArray()), StringComparison.Ordinal);
        }

        var daily = await reports.RunAsync(Request(ReportId.DailySales, Today, Today.AddDays(1)));
        using var excel = new MemoryStream();
        await reports.ExportAsync(daily, daily.Table, ReportFileFormat.Excel, excel, Branding);
        Assert.True(excel.Length > 1_000);
    }

    private static readonly ReportBranding Branding = new(ReportBranding.DefaultShopName, ReportBranding.DefaultShopAddress, ReportBranding.DeveloperLines);

    [Fact]
    public async Task Sales_reports_agree_with_the_accounts_whichever_way_they_are_cut()
    {
        await using var host = await TestHost.CreateAsync();
        await TradeAsync(host);
        var (from, to) = (Today, Today.AddDays(1));
        var books = await host.Get<FinancialReportService>().GetProfitAsync(from, to);
        var reports = Reports(host);

        var daily = await reports.RunAsync(Request(ReportId.DailySales, from, to));
        var net = daily.Table.Columns.ToList().FindIndex(c => c.Name == "Net sales");
        Assert.Equal(books.NetRevenue, (decimal)daily.Table.Totals![net]!);
        Assert.Equal(2, daily.Table.Rows.Count);

        foreach (var id in new[] { ReportId.WeeklySales, ReportId.MonthlySales, ReportId.AnnualSales, ReportId.ArticleSales, ReportId.ProductSales, ReportId.SizeSales,
                     ReportId.ColourSales, ReportId.CategorySales, ReportId.BrandSales, ReportId.CashierSales })
        {
            var table = (await reports.RunAsync(Request(id, from, to))).Table;
            var column = table.Columns.ToList().FindIndex(c => c.Name == "Net sales");
            Assert.True(column >= 0, $"{table.Title} has no net sales column");
            Assert.Equal(books.NetRevenue, (decimal)table.Totals![column]!);
        }

        // An article filter keeps only that article; its share of the sales is the whole.
        var boots = (await reports.RunAsync(Request(ReportId.ArticleSales, from, to) with { Article = " 3001 " })).Table;
        Assert.Equal("3001", Assert.Single(boots.Rows)[0]);
        Assert.Equal(8_000m, (decimal)boots.Totals![boots.Columns.ToList().FindIndex(c => c.Name == "Net sales")]!);

        var invoices = (await reports.RunAsync(Request(ReportId.InvoiceSales, from, to))).Table;
        Assert.Equal(2, invoices.Rows.Count);
        var gross = (await reports.RunAsync(Request(ReportId.DailyGrossProfit, from, to))).Table;
        Assert.Contains(gross.Totals!, v => v is decimal d && d == books.GrossProfit);
    }

    [Fact]
    public async Task A_search_changes_the_totals_and_the_file_carries_the_same_figures()
    {
        await using var host = await TestHost.CreateAsync();
        await TradeAsync(host);
        var reports = Reports(host);
        var report = await reports.RunAsync(Request(ReportId.ArticleSales, Today, Today.AddDays(1)));
        var shown = ReportShaping.Search(report.Table, "1056");
        var net = shown.Columns.ToList().FindIndex(c => c.Name == "Net sales");
        Assert.Equal(8_666.67m, (decimal)shown.Totals![net]!); // three sold for 13,000 after Rs 500 off the bill, one (4,333.33) back
        using var csv = new MemoryStream();
        await reports.ExportAsync(report, shown, ReportFileFormat.Csv, csv, Branding);
        var text = Encoding.UTF8.GetString(csv.ToArray());
        Assert.DoesNotContain("3001", text, StringComparison.Ordinal);
        Assert.Contains(((decimal)shown.Totals[net]!).ToString(System.Globalization.CultureInfo.InvariantCulture), text, StringComparison.Ordinal);
        Assert.Contains("Powered by Apex SolePOS", text, StringComparison.Ordinal);

        await using var db = host.CreateDbContext();
        var audit = await db.AuditLogs.Where(a => a.Action == AuditActions.ReportExported).ToListAsync();
        Assert.Contains(audit, a => a.Details!.Contains("Article-wise sales", StringComparison.Ordinal) && a.Details.Contains("CSV", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Reports_and_files_are_refused_without_the_permission_and_printing_is_logged()
    {
        await using var host = await TestHost.CreateAsync();
        await TradeAsync(host);
        var managerRole = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Manager);

        await SignInAsCashierAsync(host);
        var cashier = Reports(host);
        Assert.DoesNotContain(cashier.GetCatalog(), r => r.Category is ReportCategory.Sales or ReportCategory.Financial or ReportCategory.Purchases);
        Assert.False(cashier.CanExport);
        foreach (var id in new[] { ReportId.DailySales, ReportId.ProfitAndLoss, ReportId.StockValuation, ReportId.SupplierPayable, ReportId.AuditHistory })
        {
            await Assert.ThrowsAsync<PermissionDeniedException>(() => cashier.RunAsync(Request(id)));
        }

        // A manager may read the customer balances but not save them to a file; printing is allowed and logged.
        await SignInAsOwnerAsync(host);
        await host.CreateAndSignInAsync("manager", managerRole);
        var manager = Reports(host);
        var balances = await manager.RunAsync(Request(ReportId.CustomerBalances));
        Assert.False(manager.CanExport);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => manager.AuthorizeFileAsync(balances, ReportFileFormat.Pdf, balances.Table.Rows.Count));
        using (var stream = new MemoryStream())
        {
            await Assert.ThrowsAsync<PermissionDeniedException>(() => manager.ExportAsync(balances, balances.Table, ReportFileFormat.Excel, stream, Branding));
            Assert.Equal(0, stream.Length);
        }

        await manager.RecordPrintAsync(balances, balances.Table.Rows.Count);
        await using var db = host.CreateDbContext();
        Assert.Equal(0, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.ReportExported));
        var printed = await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.ReportPrinted);
        Assert.Equal("manager", printed.Username);
    }

    [Fact]
    public async Task The_branch_filter_keeps_only_that_branch()
    {
        await using var host = await TestHost.CreateAsync();
        await TradeAsync(host);
        Guid other;
        await using (var db = host.CreateDbContext())
        {
            var branch = new Branch((await db.Organizations.SingleAsync()).Id, "JIN",
                new Domain.Settings.BusinessDetails("D House of Super Steps", "Jinnah Road", "Jinnah Road, Quetta", InvoicePrefix: "JR-"), isDefault: false);
            db.Branches.Add(branch);
            await db.SaveChangesAsync();
            other = branch.Id;
        }

        var reports = Reports(host);
        Assert.Contains((await reports.GetChoicesAsync()).Branches, b => b.Id == other);
        var empty = await reports.RunAsync(Request(ReportId.DailySales, Today, Today.AddDays(1)) with { BranchId = other });
        Assert.All(empty.Table.Rows, row => Assert.Equal(0m, row[6]));
        Assert.Contains("Jinnah Road", empty.FilterText ?? string.Empty, StringComparison.Ordinal);
        var all = await reports.RunAsync(Request(ReportId.DailySales, Today, Today.AddDays(1)));
        Assert.NotEqual(0m, all.Table.Totals![6]);
    }

    [Fact]
    public async Task Long_ranges_and_missing_choices_are_explained()
    {
        await using var host = await TestHost.CreateAsync();
        await TradeAsync(host);
        var reports = Reports(host);
        await Assert.ThrowsAsync<AppValidationException>(() => reports.RunAsync(Request(ReportId.InvoiceSales, Today.AddYears(-2), Today)));
        await Assert.ThrowsAsync<AppValidationException>(() => reports.RunAsync(Request(ReportId.DailySales, Today, Today.AddDays(-3))));
        await Assert.ThrowsAsync<AppValidationException>(() => reports.RunAsync(Request(ReportId.CustomerLedger)));
        await Assert.ThrowsAsync<AppValidationException>(() => reports.RunAsync(Request(ReportId.GeneralLedger)));
        var years = await reports.RunAsync(Request(ReportId.AnnualSales, Today.AddYears(-5), Today));
        Assert.Equal(6, years.Table.Rows.Count);
    }
}

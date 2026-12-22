using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Application.Tax;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.Tax;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Pakistan sales tax end to end: no built-in rate, tax only for a business registered for sales tax, tax groups with
/// rates by date, prices with or without tax, exempt articles, the rounding and discount rules, returns giving back
/// the tax of the bill, the tax report, and the optional FBR module that cannot go live until every condition is met
/// and never makes up an FBR number.
/// </summary>
public sealed class TaxTests
{
    /// <summary>Registers the business for sales tax (NTN and STRN), as the accountant would in Business details.</summary>
    internal static async Task RegisterForSalesTaxAsync(TestHost host)
    {
        await using var db = host.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Organizations\" SET \"TaxStatus\" = 'SalesTax', \"TaxNumber\" = '1234567-8', \"SalesTaxNumber\" = '17-00-1234-567-89'");
    }

    private static async Task<Guid> GroupAsync(TestHost host, string name, decimal rate, bool included, bool exempt = false, Guid? product = null)
    {
        var taxes = host.Get<TaxService>();
        var id = await taxes.AddGroupAsync(new TaxGroupInput(name, rate, included, exempt));
        if (product is { } productId)
        {
            await using var db = host.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Products\" SET \"TaxCategoryId\" = {id} WHERE \"Id\" = {productId}");
        }

        return id;
    }

    private static Task<SaleResult> SellAsync(Till till, int quantity, decimal cash, decimal discount = 0) =>
        till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", quantity, discount: discount)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, cash)] });

    [Fact]
    public async Task Tax_is_charged_only_when_registered_and_each_sale_keeps_the_rate_of_its_day()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var taxes = host.Get<TaxService>();
        var overview = await taxes.GetOverviewAsync();
        Assert.Empty(overview.Groups); // no built-in tax group or rate
        Assert.False(overview.ChargesTax);

        // "Footwear 18%", tax added to the shelf price, for every article of the category.
        var group = await taxes.AddGroupAsync(new TaxGroupInput("Footwear", 18m, PricesIncludeTax: false, IsExempt: false));
        var category = (await host.Get<Application.Catalog.ProductService>().GetDetailsAsync(till.Shop.Heel)).CategoryId;
        Assert.Equal(1, await taxes.AssignCategoryAsync(category, group));

        // Not registered for sales tax: the article has a group but no tax is charged.
        var untaxed = await SellAsync(till, 1, 4_500m);
        Assert.Equal(4_500m, untaxed.Total);
        Assert.Equal(LineTax.None, (await till.Sales.LookupAsync("1056")).Article!.Tax);

        // Registered: 18% is added on top at the till and on the bill.
        await RegisterForSalesTaxAsync(host);
        var article = (await till.Sales.LookupAsync("1056")).Article!;
        Assert.Equal((18m, false, true), (article.Tax.Rate, article.Tax.PriceIncludesTax, article.TaxAddedOnTop));
        var taxed = await SellAsync(till, 1, 5_310m);
        Assert.Equal(5_310m, taxed.Total);
        var receipt = await till.Sales.GetReceiptAsync(taxed.SaleId, again: false);
        Assert.Equal((810m, 810m, 4_500m), (receipt.Tax, receipt.TaxAdded, receipt.Subtotal));
        Assert.Equal(-810m, await AccountAsync(host, SystemAccounts.SalesTax));
        Assert.Equal(-9_000m, await AccountAsync(host, SystemAccounts.Sales)); // both pairs are sales of 4,500; the tax is not revenue
        Assert.True(await till.Sales.GetTillAsync() is { ChargesTax: true, TaxPolicy: var policy } && policy == SaleTaxPolicy.Default);

        // A new rate from tomorrow; days already sold keep theirs, and the rate cannot start in the past or twice on a day.
        var today = DateOnly.FromDateTime(new DisplayTimeZone("Asia/Karachi").ToLocal(host.Clock.GetUtcNow().UtcDateTime));
        await taxes.AddRateAsync(group, 15m, today.AddDays(1));
        await Assert.ThrowsAsync<AppValidationException>(() => taxes.AddRateAsync(group, 16m, today.AddDays(-1)));
        await Assert.ThrowsAsync<AppValidationException>(() => taxes.AddRateAsync(group, 16m, today.AddDays(1)));
        var footwear = Assert.Single((await taxes.GetOverviewAsync()).Groups);
        Assert.Equal((18m, 15m, 2), (footwear.RateToday, footwear.NextChange!.RatePercent, footwear.Rates.Count));
        Assert.Equal(18m, (await till.Sales.LookupAsync("1056")).Article!.Tax.Rate);
        host.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(15m, (await till.Sales.LookupAsync("1056")).Article!.Tax.Rate);

        await using (var db = host.CreateDbContext())
        {
            var lines = await db.SaleLines.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
            Assert.Equal(new (decimal, Guid?)[] { (0m, null), (18m, group) }, lines.Select(l => (l.TaxRatePercent, l.TaxCategoryId)));
            Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.TaxGroupChanged));
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.TaxRateChanged));

            // The rate history is written once: it can be neither changed nor removed.
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"TaxCategoryRates\" SET \"RatePercent\" = 1"));
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"TaxCategoryRates\""));
        }
    }

    [Fact]
    public async Task Inclusive_prices_discount_rules_and_exempt_articles_work_out_the_right_tax()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await RegisterForSalesTaxAsync(host);
        var taxes = host.Get<TaxService>();
        var group = await GroupAsync(host, "Standard", 18m, included: true, product: till.Shop.Heel);

        // 4,500 with 500 off: the customer pays 4,000, which includes 4,000 × 18 / 118 = 610.17 of tax.
        var after = await SellAsync(till, 1, 4_000m, discount: 500m);
        Assert.Equal((4_000m, 610.17m), (after.Total, (await till.Sales.GetReceiptAsync(after.SaleId, again: false)).Tax));

        // Tax on the full price: 4,500 × 18 / 118 = 686.44, still inside the 4,000 paid.
        await taxes.SaveSettingsAsync(new TaxSettings(TaxRounding.PerLine, DiscountTaxTreatment.OnFullPrice));
        var full = await SellAsync(till, 1, 4_000m, discount: 500m);
        Assert.Equal((4_000m, 686.44m), (full.Total, (await till.Sales.GetReceiptAsync(full.SaleId, again: false)).Tax));

        // An exempt group carries no tax and the line says so.
        await taxes.ChangeGroupAsync(group, new TaxGroupInput("Standard", 0m, true, IsExempt: true));
        var exempt = await SellAsync(till, 1, 4_500m);
        Assert.Equal(0m, (await till.Sales.GetReceiptAsync(exempt.SaleId, again: false)).Tax);

        await using var db = host.CreateDbContext();
        var sales = await db.Sales.AsNoTracking().OrderBy(s => s.Id).ToListAsync();
        Assert.Equal([DiscountTaxTreatment.AfterDiscount, DiscountTaxTreatment.OnFullPrice, DiscountTaxTreatment.OnFullPrice], sales.Select(s => s.DiscountTax));
        var lastLine = await db.SaleLines.AsNoTracking().OrderBy(l => l.Id).LastAsync();
        Assert.Equal((true, 0m, group), (lastLine.TaxExempt, lastLine.TaxAmount, lastLine.TaxCategoryId!.Value));
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.TaxSettingsChanged));
    }

    [Fact]
    public async Task A_return_gives_back_the_tax_that_was_added_and_the_tax_report_shows_each_group()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await ReturnsTests.DeskAsync(host);
        await RegisterForSalesTaxAsync(host);
        await GroupAsync(host, "Footwear", 18m, included: false, product: till.Shop.Heel);
        var sale = await SellAsync(till, 2, 10_620m);
        Assert.Equal(10_620m, sale.Total);

        var back = await returns.ReturnAsync(ReturnsTests.Return(till, sale.SaleId, await ReturnsTests.LineIdAsync(returns, sale.SaleId), 1));
        Assert.Equal(5_310m, back.Value); // the price and the tax that was paid on it
        Assert.Equal(-810m, await AccountAsync(host, SystemAccounts.SalesTax));

        var report = await host.Get<ReportCenterService>().RunAsync(new ReportRequest(ReportId.Tax, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)));
        var row = Assert.Single(report.Table.Rows);
        Assert.Equal(new object?[] { "Footwear", "Taxable", 18m, 9_000m, 1_620m, 4_500m, 810m, 4_500m, 810m }, row);
    }

    [Fact]
    public async Task Only_people_allowed_can_see_or_change_tax()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var group = await host.Get<TaxService>().AddGroupAsync(new TaxGroupInput("Footwear", 18m, true, false));

        await SignInAsCashierAsync(host);
        var taxes = host.Get<TaxService>();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => taxes.GetOverviewAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<FbrService>().GetOverviewAsync());

        // A manager sees tax but cannot change it.
        await SignInAsOwnerAsync(host);
        await host.CreateAndSignInAsync("manager", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Manager));
        Assert.Single((await taxes.GetOverviewAsync()).Groups);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => taxes.AddRateAsync(group, 17m, new DateOnly(2027, 1, 1)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => taxes.SaveSettingsAsync(TaxSettings.Default));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<FbrService>().SaveAsync(FbrSettings.Default, null));

        // The accountant manages tax.
        await SignInAsOwnerAsync(host);
        await host.CreateAndSignInAsync("accountant", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Accountant));
        await taxes.AddRateAsync(group, 17m, new DateOnly(2027, 1, 1));
    }

    [Fact]
    public async Task Fbr_reporting_cannot_go_live_without_the_official_integration_and_billing_works_without_it()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await RegisterForSalesTaxAsync(host);
        var fbr = host.Get<FbrService>();

        var overview = await fbr.GetOverviewAsync();
        Assert.False(overview.ClientAvailable || overview.CanGoLive || overview.Settings.IsLive);
        Assert.Null(overview.Warning);

        // Everything ticked and entered, but the program has no official FBR connection: it stays off.
        var settings = new FbrSettings(FbrMode.Off, RequiredByLaw: true, RegistrationConfirmed: true, RequirementsVerified: true, "FBR POS integration v1",
            "123456", "https://fbr.example.test/api", false, null);
        await fbr.SaveAsync(settings, "the-token");
        overview = await fbr.GetOverviewAsync();
        Assert.True(overview.Settings.HasSecret);
        Assert.Equal([true, true, false, true, false], overview.Checklist.Select(c => c.Met));
        Assert.Equal(FbrNotice.NotReporting, overview.Warning);
        Assert.False((await fbr.TestConnectionAsync()).Passed);
        await Assert.ThrowsAsync<AppValidationException>(() => fbr.SaveAsync(settings with { Mode = FbrMode.Live }, null));
        await Assert.ThrowsAsync<AppValidationException>(() => fbr.SaveAsync(settings with { Endpoint = "http://fbr.example.test" }, null));

        // The credential is stored encrypted, never as typed.
        await using (var db = host.CreateDbContext())
        {
            var stored = await db.AppSettings.AsNoTracking().SingleAsync(s => s.Key == AppSettingKeys.FbrSecret);
            Assert.DoesNotContain("the-token", stored.Value, StringComparison.Ordinal);
        }

        // Local billing goes on; the till warns that its receipts are not FBR invoices, and nothing is queued.
        Assert.Equal(FbrNotice.NotReporting, (await till.Sales.GetTillAsync()).FbrNotice);
        var sale = await SellAsync(till, 1, 4_500m);
        Assert.Null((await till.Sales.GetReceiptAsync(sale.SaleId, again: false)).FbrInvoiceNumber);
        Assert.Empty(await fbr.GetQueueAsync(null));
        Assert.Equal(0, await fbr.SendDueAsync());
        var reconciliation = await fbr.ReconcileAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
        Assert.Equal((1, 1), (reconciliation.Rows.Count, reconciliation.NotReported));
    }

    private sealed class FakeFbr : IFbrInvoiceClient
    {
        public Queue<FbrClientResult> Answers { get; } = new();
        public List<FbrInvoice> Sent { get; } = [];
        public bool IsAvailable => true;
        public string UnavailableReason => string.Empty;

        public Task<FbrClientResult> TestAsync(FbrConnection connection, CancellationToken cancellationToken) =>
            Task.FromResult(new FbrClientResult(connection.Secret == "the-token" ? FbrResultKind.Accepted : FbrResultKind.Refused, "Connection works."));

        public Task<FbrClientResult> SubmitAsync(FbrConnection connection, FbrInvoice invoice, CancellationToken cancellationToken)
        {
            Sent.Add(invoice);
            return Task.FromResult(Answers.Dequeue());
        }
    }

    [Fact]
    public async Task A_live_fbr_queue_sends_each_document_once_retries_and_keeps_the_error_history()
    {
        await using var host = await TestHost.CreateAsync();
        var (till, returns) = await ReturnsTests.DeskAsync(host);
        await RegisterForSalesTaxAsync(host);
        var client = new FakeFbr();
        var fbr = new FbrService(host.Get<IAppDbContextFactory>(), host.Clock, host.Session, host.Get<ISecretProtector>(), client, NullLogger<FbrService>.Instance);
        var settings = new FbrSettings(FbrMode.Off, true, true, true, "FBR POS integration v1", "123456", "https://fbr.example.test/api", false, null);
        await fbr.SaveAsync(settings, "the-token");
        Assert.True((await fbr.TestConnectionAsync()).Passed);
        Assert.True((await fbr.GetOverviewAsync()).CanGoLive);
        await fbr.SaveAsync(settings with { Mode = FbrMode.Live }, null);
        Assert.Null((await till.Sales.GetTillAsync()).FbrNotice);

        // Changing the connection while live is refused (it must be tested again first).
        await Assert.ThrowsAsync<AppValidationException>(() => fbr.SaveAsync(settings with { Mode = FbrMode.Live, PosId = "999" }, null));

        // Each sale and return is queued in its own posting transaction, once.
        var first = await SellAsync(till, 1, 4_500m);
        var second = await SellAsync(till, 1, 4_500m);
        var back = await returns.ReturnAsync(ReturnsTests.Return(till, first.SaleId, await ReturnsTests.LineIdAsync(returns, first.SaleId), 1));
        Assert.Equal(3, (await fbr.GetQueueAsync(FbrSubmissionStatus.Waiting)).Count);
        await using (var db = host.CreateDbContext())
        {
            var queued = await db.FbrSubmissions.AsNoTracking().FirstAsync(s => s.DocumentId == first.SaleId);
            db.FbrSubmissions.Add(new FbrSubmission(queued.BranchId, FbrDocumentKind.Sale, first.SaleId, queued.DocumentNumber, 4_500m, 0m, host.Clock.GetUtcNow().UtcDateTime));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()); // never reported twice
        }

        // FBR accepts the first, is busy for the second, and refuses the return.
        client.Answers.Enqueue(new FbrClientResult(FbrResultKind.Accepted, "OK", "FBR-0001"));
        client.Answers.Enqueue(new FbrClientResult(FbrResultKind.TryLater, "Service busy"));
        client.Answers.Enqueue(new FbrClientResult(FbrResultKind.Refused, "Invalid POS ID"));
        Assert.Equal(3, await fbr.SendDueAsync());
        Assert.Equal("FBR-0001", (await till.Sales.GetReceiptAsync(first.SaleId, again: true)).FbrInvoiceNumber);
        Assert.Null((await till.Sales.GetReceiptAsync(second.SaleId, again: true)).FbrInvoiceNumber);
        var queue = await fbr.GetQueueAsync(null);
        var busy = queue.Single(q => q.DocumentNumber == second.Number);
        var refused = queue.Single(q => q.DocumentNumber == back.Number);
        Assert.Equal((FbrSubmissionStatus.Waiting, 1, "Service busy"), (busy.Status, busy.Attempts, busy.LastMessage));
        Assert.Equal(FbrSubmissionStatus.Rejected, refused.Status);

        // Nothing is tried again before its time; an "accepted" answer without FBR's number is not taken as accepted.
        Assert.Equal(0, await fbr.SendDueAsync());
        host.Clock.Advance(FbrService.RetryDelay(1));
        client.Answers.Enqueue(new FbrClientResult(FbrResultKind.Accepted, "OK", null));
        Assert.Equal(1, await fbr.SendDueAsync());
        Assert.Equal(FbrSubmissionStatus.Waiting, (await fbr.GetQueueAsync(null)).Single(q => q.DocumentNumber == second.Number).Status);

        // The refused return is sent again by hand once fixed; the error history keeps every attempt.
        await fbr.SendAgainAsync(refused.Id);
        host.Clock.Advance(TimeSpan.FromHours(1));
        client.Answers.Enqueue(new FbrClientResult(FbrResultKind.Accepted, "OK", "FBR-0002"));
        client.Answers.Enqueue(new FbrClientResult(FbrResultKind.Accepted, "OK", "FBR-0003"));
        Assert.Equal(2, await fbr.SendDueAsync());
        var history = await fbr.GetAttemptsAsync(refused.Id);
        Assert.Equal([FbrAttemptOutcome.Rejected, FbrAttemptOutcome.Accepted], history.Select(a => a.Outcome));
        Assert.Equal(6, client.Sent.Count);

        var reconciliation = await fbr.ReconcileAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
        Assert.Equal((3, 3, 0, 0), (reconciliation.Rows.Count, reconciliation.Accepted, reconciliation.NotReported, reconciliation.Differences));

        await using (var db = host.CreateDbContext())
        {
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"FbrSubmissionAttempts\" SET \"Message\" = 'x'"));
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.FbrDocumentSentAgain));
        }
    }
}

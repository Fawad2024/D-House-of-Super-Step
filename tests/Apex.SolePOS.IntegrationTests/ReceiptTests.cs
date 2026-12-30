using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using ReturnLineInput = Apex.SolePOS.Application.Sales.ReturnLineInput;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Branded receipts end to end: the shop's details of the day of each sale, return, customer payment and supplier
/// payment are kept, so a receipt printed again later looks the same; credit sales show what is still owed; and the
/// receipt settings are checked and need the settings permission.
/// </summary>
public sealed class ReceiptTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time

    private static Func<DateTime, string> Time => utc => utc.ToString("u", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task RenameShopAsync(TestHost host, string name, string footer)
    {
        var profiles = host.Get<BusinessProfileService>();
        var details = (await profiles.GetAsync())!.Details;
        await profiles.UpdateAsync(details with { BusinessName = name, Phone = "081 9999999", ReceiptFooter = footer, ExchangePolicy = "No exchanges after 3 days." });
    }

    [Fact]
    public async Task A_receipt_printed_again_shows_the_shop_details_of_the_day_of_the_sale()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await RenameShopAsync(host, "D House of Super Steps", "Visit again");
        var sale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, 5_000m)] });

        var first = ReceiptComposer.Sale(await till.Sales.GetReceiptAsync(sale.SaleId, again: false), Time);
        await RenameShopAsync(host, "New Name Shoes", "Something else");
        var again = ReceiptComposer.Sale(await till.Sales.GetReceiptAsync(sale.SaleId, again: true), Time);

        Assert.Equal("D HOUSE OF SUPER STEPS", first.Shop.Name);
        Assert.Equal(first.Shop, again.Shop);
        Assert.Equal(first.ClosingLines, again.ClosingLines);
        Assert.Equal(["Visit again", ReceiptBranding.Thanks], again.ClosingLines);
        Assert.True(again.IsReprint);
        Assert.Equal("SALE RECEIPT — REPRINT", again.Heading);

        // The new details are used from the next sale on.
        var next = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] });
        Assert.Equal("NEW NAME SHOES", ReceiptComposer.Sale(await till.Sales.GetReceiptAsync(next.SaleId, again: false), Time).Shop.Name);

        // Item details on every line: article, size and colour separately.
        var item = Assert.Single(Assert.Single(first.Groups).Items);
        Assert.Equal(("1056", "36", "Black"), (item.ArticleNumber, item.Size, item.Colour));
        Assert.Contains(first.Totals, t => t is { Label: "Amount received", Value: "5,000.00" });
        Assert.Contains(first.Totals, t => t is { Label: "Change", Value: "500.00" });

        // One snapshot per document, and it can never be changed or removed.
        await using var db = host.CreateDbContext();
        Assert.Equal(2, await db.ReceiptSnapshots.CountAsync(s => s.Kind == ReceiptDocumentKind.Sale));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"ReceiptSnapshots\" SET \"ShopName\" = 'Changed';"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"ReceiptSnapshots\";"));
    }

    [Fact]
    public async Task A_credit_sale_and_the_customer_payment_receipt_show_the_outstanding_balance()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0300-7654321", 50_000m));
        var sale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 2)) with
        {
            CustomerId = bilal.Id,
            Payments = [Pay(till, SystemPaymentMethods.Cash, 3_000m), Pay(till, SystemPaymentMethods.CustomerCredit, 6_000m)],
        });

        var receipt = await till.Sales.GetReceiptAsync(sale.SaleId, again: false);
        Assert.Equal(6_000m, receipt.CustomerBalance);
        var printed = ReceiptComposer.Sale(receipt, Time);
        Assert.Contains(printed.Totals, t => t is { Label: "Outstanding balance", Value: "Rs 6,000.00" });
        Assert.Contains(printed.Details, d => d.Label == "Customer" && d.Value.StartsWith("Bilal Ahmed", StringComparison.Ordinal));

        var accounts = host.Get<CustomerAccountService>();
        host.Clock.Advance(TimeSpan.FromMinutes(20));
        var paid = await accounts.ReceivePaymentAsync(new CustomerPaymentRequest(Guid.CreateVersion7(), bilal.Id, till.Method(SystemPaymentMethods.Cash), 2_500m, Today, null));
        var payment = await accounts.GetPaymentReceiptAsync(paid.Id, again: false);
        Assert.Equal((6_000m, 2_500m, 3_500m, false), (payment.BalanceBefore, payment.Amount, payment.BalanceAfter, payment.IsReprint));
        Assert.Equal(paid.Number, payment.Number);
        Assert.NotNull(payment.Business);

        // Later sales on credit do not change what the old receipts say.
        host.Clock.Advance(TimeSpan.FromMinutes(20));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { CustomerId = bilal.Id, Payments = [Pay(till, SystemPaymentMethods.CustomerCredit, Retail)] });
        Assert.Equal(6_000m, (await till.Sales.GetReceiptAsync(sale.SaleId, again: true)).CustomerBalance);
        var reprint = await accounts.GetPaymentReceiptAsync(paid.Id, again: true);
        Assert.Equal((6_000m, 3_500m, true), (reprint.BalanceBefore, reprint.BalanceAfter, reprint.IsReprint));
        var composed = ReceiptComposer.CustomerPayment(reprint, Time);
        Assert.Contains(composed.Totals, t => t is { Label: "Outstanding balance", Value: "Rs 3,500.00" });
        Assert.Contains(ReceiptBranding.SupportLine, ReceiptBranding.FooterLines);

        await using var db = host.CreateDbContext();
        Assert.Equal(1, await db.ReceiptSnapshots.CountAsync(s => s.Kind == ReceiptDocumentKind.CustomerPayment && s.DocumentId == paid.Id));
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.ReceiptPrinted && a.EntityId == paid.Id.ToString()).ToListAsync());
    }

    [Fact]
    public async Task Returns_exchanges_and_supplier_payments_keep_their_own_snapshot()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var sold = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 1), Line(till, "1056-BLK-36", 1)) with
        {
            Payments = [Pay(till, SystemPaymentMethods.Cash, Retail * 2)],
        });
        var returns = host.Get<ReturnService>();
        var lines = (await returns.GetSaleAsync(sold.SaleId)).Lines;
        var exchange = await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), sold.SaleId,
            [new ReturnLineInput(lines[0].SaleLineId, 1, ReturnCondition.Resellable, "Size")], Bill(Line(till, "1056-BLK-36", 1)), null, null, null));
        var refund = await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), sold.SaleId,
            [new ReturnLineInput(lines[1].SaleLineId, 1, ReturnCondition.Resellable, "Changed mind")], till.Method(SystemPaymentMethods.Cash), null, null, null));

        var suppliers = host.Get<SupplierService>();
        var supplier = await suppliers.CreateAsync(new SupplierInput("Stylo Traders"));
        await host.Get<PurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, till.Shop.Warehouse, Today, "INV-1",
            [new PurchaseLineInput(till.Variant("1056-BLK-38"), 4, 2_500m, null)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()));
        var cash = (await suppliers.GetPaymentMethodsAsync()).Single(m => m.Name == SystemPaymentMethods.Cash).Id;
        var paid = await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 6_000m, Today, cash, null, Guid.CreateVersion7()));

        await RenameShopAsync(host, "Renamed Later", "Later footer");

        var exchanged = ReceiptComposer.Return(await returns.GetReceiptAsync(exchange.ReturnId, again: true), Time);
        Assert.Equal((ReceiptKind.Exchange, "EXCHANGE RECEIPT"), (exchanged.Kind, exchanged.Title));
        Assert.NotEqual("RENAMED LATER", exchanged.Shop.Name);
        Assert.Equal(2, exchanged.Groups.Count);
        Assert.Equal("1056", exchanged.Groups[1].Items[0].ArticleNumber);
        Assert.Equal(["Customer signature"], exchanged.Signatures);

        var returned = ReceiptComposer.Return(await returns.GetReceiptAsync(refund.ReturnId, again: true), Time);
        Assert.Equal((ReceiptKind.Return, "36", "Black"), (returned.Kind, returned.Groups[0].Items[0].Size, returned.Groups[0].Items[0].Colour));
        Assert.Contains(returned.Totals, t => t.Label.StartsWith("Paid back", StringComparison.Ordinal) && t.Style == ReceiptLineStyle.Grand);

        var voucher = await suppliers.GetVoucherAsync(paid.Id);
        Assert.NotNull(voucher.Business);
        Assert.NotEqual("Renamed Later", voucher.Business!.BusinessName);
        var printed = ReceiptComposer.SupplierPayment(voucher, Time, isReprint: true);
        Assert.Contains(printed.Totals, t => t is { Label: "AMOUNT PAID", Value: "Rs 6,000.00" });
        Assert.Contains(printed.Totals, t => t is { Label: "Still owed to the supplier", Value: "Rs 4,000.00" });
        Assert.Contains(printed.Notes, n => n.StartsWith("Amount in words:", StringComparison.Ordinal));

        await using var db = host.CreateDbContext();
        var kinds = await db.ReceiptSnapshots.GroupBy(s => s.Kind).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        Assert.Equal(2, kinds[ReceiptDocumentKind.Sale]); // the sale and the new sale of the exchange
        Assert.Equal(2, kinds[ReceiptDocumentKind.Return]);
        Assert.Equal(1, kinds[ReceiptDocumentKind.SupplierPayment]);
    }

    [Fact]
    public async Task Receipt_settings_are_saved_audited_checked_and_need_settings_permission()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var settings = host.Get<SystemSettingsService>();
        Assert.Equal(ReceiptSettings.Default, await settings.GetReceiptsAsync());

        var a4 = new ReceiptSettings(ReceiptPaper.A4, 10.5m, 3m, 15m, 2, ReceiptCode.QrCode, "HP LaserJet");
        await settings.SaveReceiptsAsync(a4);
        Assert.Equal(a4, await settings.GetReceiptsAsync());
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveReceiptsAsync(a4 with { Copies = 9 }));
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveReceiptsAsync(a4 with { FontSize = 3m }));

        var cashier = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Cashier);
        await host.CreateAndSignInAsync("cashier1", cashier);
        Assert.Equal(a4, await settings.GetReceiptsAsync()); // everyone who prints receipts reads them
        await Assert.ThrowsAsync<PermissionDeniedException>(() => settings.SaveReceiptsAsync(ReceiptSettings.Default));

        host.Session.SignOut();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => settings.GetReceiptsAsync());

        await using var db = host.CreateDbContext();
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.SettingsChanged && a.Details!.StartsWith("Receipts: A4 invoice")).ToListAsync());
    }

    [Fact]
    public async Task Payment_receipts_need_the_receive_payments_permission()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var bilal = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0300-7654321", 50_000m));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { CustomerId = bilal.Id, Payments = [Pay(till, SystemPaymentMethods.CustomerCredit, Retail)] });
        var paid = await host.Get<CustomerAccountService>().ReceivePaymentAsync(
            new CustomerPaymentRequest(Guid.CreateVersion7(), bilal.Id, till.Method(SystemPaymentMethods.Cash), 1_000m, Today, null));

        var cashier = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Cashier);
        var accountant = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Accountant);
        await host.CreateAndSignInAsync("cashier1", cashier);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<CustomerAccountService>().GetPaymentReceiptAsync(paid.Id, again: false));

        await SignInAsOwnerAsync(host);
        await host.CreateAndSignInAsync("accountant1", accountant);
        Assert.Equal(1_000m, (await host.Get<CustomerAccountService>().GetPaymentReceiptAsync(paid.Id, again: false)).Amount);

        host.Session.SignOut();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<CustomerAccountService>().GetPaymentReceiptAsync(paid.Id, again: false));
    }
}

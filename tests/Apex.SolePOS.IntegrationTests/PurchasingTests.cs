using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Purchasing;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Purchasing end to end: direct purchases with landed cost, the purchase order workflow with partial receiving and
/// the supplier's bill, returns, payments and advances, supplier balances and ageing, and the accounts. Stock comes in
/// only once, whichever workflow is used.
/// </summary>
public sealed class PurchasingTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time

    private static async Task<(InventoryManagementTests.Shop Shop, Guid Supplier)> ShopAsync(TestHost host, int terms = 0, decimal? creditLimit = null)
    {
        var shop = await InventoryManagementTests.ShopAsync(host);
        var supplier = await host.Get<SupplierService>().CreateAsync(new SupplierInput("Stylo Traders", CompanyName: "Stylo (Pvt.) Ltd.", Phone: "0300-1234567",
            WhatsApp: "0300-1234567", PaymentTermsDays: terms, CreditLimit: creditLimit, TaxNumber: "1234567-8"));
        return (shop, supplier);
    }

    private static async Task<Guid> MethodAsync(TestHost host, string name) =>
        (await host.Get<SupplierService>().GetPaymentMethodsAsync()).Single(m => m.Name == name).Id;

    private static async Task<decimal> AccountAsync(TestHost host, string code)
    {
        await using var db = host.CreateDbContext();
        var account = await db.Accounts.SingleAsync(a => a.Code == code);
        var lines = await db.JournalEntryLines.Where(l => l.AccountId == account.Id).Select(l => new { l.Debit, l.Credit }).ToListAsync();
        return lines.Sum(l => l.Debit - l.Credit);
    }

    private static async Task AssertBooksAgreeAsync(TestHost host)
    {
        var stock = await host.Get<StockReportService>().ReconcileAsync();
        Assert.True(stock.IsBalanced, string.Join("; ", stock.Issues.Select(i => $"{i.Check} {i.Item}: {i.Expected} vs {i.Actual}")));
        var (ledgers, account) = await host.Get<SupplierService>().ReconcileAsync();
        Assert.Equal(ledgers, account);
    }

    private static PurchaseLineInput Line(InventoryManagementTests.Shop shop, string sku, int quantity, decimal cost, decimal? retail = null) =>
        new(shop.Variants[sku], quantity, cost, retail);

    [Fact]
    public async Task A_direct_purchase_receives_the_stock_at_landed_cost_records_the_bill_and_the_payment_together()
    {
        await using var host = await TestHost.CreateAsync();
        var (shop, supplier) = await ShopAsync(host);
        var purchases = host.Get<PurchaseService>();
        var cash = await MethodAsync(host, SystemPaymentMethods.Cash);

        // Article 1056 Black: size 36 = 5, 37 = 10, 38 = 15 pairs, entered once as a size matrix.
        var result = await purchases.PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, shop.Warehouse, Today, "INV-77",
            [Line(shop, "1056-BLK-36", 5, 2_000m, retail: 5_000m), Line(shop, "1056-BLK-37", 10, 2_000m), Line(shop, "1056-BLK-38", 15, 2_000m)],
            Discount: 1_000m, Freight: 1_500m, Tax: 0m, AmountPaid: 20_000m, cash, null, Guid.CreateVersion7()));

        Assert.Equal(("PI-000001", "GRN-000001", "SP-000001"), (result.InvoiceNumber, result.ReceiptNumber, result.PaymentNumber));
        Assert.Equal((30, 60_500m, 20_000m, 40_500m, 40_500m), (result.Pieces, result.Total, result.Paid, result.Outstanding, result.SupplierBalance));
        Assert.Null(result.Warning);

        // Landed cost: discount and freight spread by value, exactly (the parts add up to the totals).
        var b36 = await InventoryManagementTests.BalanceAsync(shop, "1056-BLK-36");
        var b37 = await InventoryManagementTests.BalanceAsync(shop, "1056-BLK-37");
        var b38 = await InventoryManagementTests.BalanceAsync(shop, "1056-BLK-38");
        Assert.Equal((5, 10_083.33m), (b36.QuantityOnHand, b36.StockValue));
        Assert.Equal((10, 20_166.67m), (b37.QuantityOnHand, b37.StockValue));
        Assert.Equal((15, 30_250m), (b38.QuantityOnHand, b38.StockValue));
        Assert.Equal(2_016.6660m, b36.AverageUnitCost);

        // Accounts: Inventory up by the landed total, the supplier owed the rest after the cash paid.
        Assert.Equal(60_500m, await AccountAsync(host, SystemAccounts.Inventory));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.GoodsReceivedNotBilled));
        Assert.Equal(-40_500m, await AccountAsync(host, SystemAccounts.Suppliers));
        Assert.Equal(-20_000m, await AccountAsync(host, SystemAccounts.CashInShop));
        await AssertBooksAgreeAsync(host);

        await using (var db = host.CreateDbContext())
        {
            // The bill moved no stock: only the receipt's three rows are in the stock ledger.
            var rows = await db.InventoryTransactions.Where(t => t.Type == InventoryTransactionType.GoodsReceipt).ToListAsync();
            Assert.Equal(3, rows.Count);
            Assert.All(rows, r => Assert.Equal("GRN-000001", r.SourceDocumentNumber));
            Assert.Equal(0, await db.InventoryTransactions.CountAsync(t => t.SourceDocumentType == DocumentType.PurchaseInvoice));
            Assert.Single(await db.PurchaseInvoiceReceipts.ToListAsync());

            // The new retail price and the latest purchase cost are saved with a price history.
            var v36 = await db.ProductVariants.SingleAsync(v => v.Id == shop.Variants["1056-BLK-36"]);
            Assert.Equal((5_000m, 2_000m), (v36.SalePrice, v36.CostPrice));
            Assert.Equal(2, await db.PriceHistories.CountAsync(h => h.ProductVariantId == v36.Id && h.Reason == "Purchase PI-000001"));
        }

        var details = await purchases.GetPurchaseAsync(result.InvoiceId);
        Assert.Equal(("INV-77", "GRN-000001", 40_500m), (details.Summary.SupplierInvoiceNumber, details.Summary.Receipts, details.Summary.Outstanding));
        Assert.Equal(2_016.6660m, details.Lines.Single(l => l.Item == "Black / 36").LandedUnitCost);
        Assert.Equal((60_000m, 1_000m, 1_500m), (details.Subtotal, details.Discount, details.Freight));
        Assert.Equal(20_000m, Assert.Single(details.Payments).Amount);

        var supplierInfo = await host.Get<SupplierService>().GetAsync(supplier);
        Assert.Equal((60_500m, 20_000m, 40_500m, 0m), (supplierInfo.Totals!.Purchases, supplierInfo.Totals.Payments, supplierInfo.Totals.Payable, supplierInfo.Totals.Advance));
        var unpaid = Assert.Single(await purchases.GetPurchasesAsync(PurchaseListFilter.Unpaid));
        Assert.Equal(20_000m, unpaid.Paid);
    }

    [Fact]
    public async Task The_same_supplier_bill_cannot_be_entered_twice_and_a_failed_purchase_changes_nothing()
    {
        await using var host = await TestHost.CreateAsync();
        var (shop, supplier) = await ShopAsync(host);
        var purchases = host.Get<PurchaseService>();
        DirectPurchaseRequest Request(string number, decimal? retail = null, decimal paid = 0, Guid? method = null, string? reference = null) =>
            new(supplier, shop.Warehouse, Today, number, [Line(shop, "1056-BLK-36", 4, 2_000m, retail)], 0m, 0m, 0m, paid, method, reference, Guid.CreateVersion7());

        await purchases.PostDirectPurchaseAsync(Request("inv-0042"));
        var duplicate = await Assert.ThrowsAsync<AppValidationException>(() => purchases.PostDirectPurchaseAsync(Request("INV 0042")));
        Assert.Contains("already entered", duplicate.Message, StringComparison.Ordinal);

        // Bank transfers need a reference; more than the total cannot be paid with the purchase.
        var bank = await MethodAsync(host, SystemPaymentMethods.BankTransfer);
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.PostDirectPurchaseAsync(Request("INV-43", paid: 1_000m, method: bank)));
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.PostDirectPurchaseAsync(Request("INV-43", paid: 9_000m, method: bank, reference: "TX1")));
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.PostDirectPurchaseAsync(Request("INV-43") with { PurchaseDate = Today.AddDays(1) }));

        // A purchase officer may buy but not change retail prices: the purchase fails at the end and nothing stays.
        var officer = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.PurchaseOfficer);
        await host.CreateAndSignInAsync("buyer", officer);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => purchases.PostDirectPurchaseAsync(Request("INV-44", retail: 9_999m)));
        Assert.Equal(4, (await InventoryManagementTests.BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand);
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal(1, await db.GoodsReceipts.CountAsync());
            Assert.Equal(1, await db.PurchaseInvoices.CountAsync());
            Assert.Equal(1, await db.SupplierLedgerEntries.CountAsync());
        }

        // ...and may not pay suppliers.
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            purchases.PostDirectPurchaseAsync(Request("INV-45", paid: 100m, method: bank, reference: "TX2")));
        var credit = await purchases.PostDirectPurchaseAsync(Request("INV-45"));
        Assert.Equal("PI-000002", credit.InvoiceNumber);
        await ProductCatalogTests.SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        await AssertBooksAgreeAsync(host);
    }

    [Fact]
    public async Task A_purchase_order_is_received_in_parts_then_billed_once_without_adding_stock_again()
    {
        await using var host = await TestHost.CreateAsync();
        var (shop, supplier) = await ShopAsync(host, terms: 30);
        var purchases = host.Get<PurchaseService>();
        var (orderId, orderNumber) = await purchases.CreateOrderAsync(new PurchaseOrderRequest(supplier, Today, Today.AddDays(7),
            [new OrderLineInput(shop.Variants["1056-BLK-36"], 10, 2_000m), new OrderLineInput(shop.Variants["1056-BEI-37"], 6, 2_200m)], "Eid stock"), approve: true);
        Assert.Equal("PO-000001", orderNumber);
        var order = await purchases.GetOrderAsync(orderId);
        Assert.Equal((OrderStage.Approved, 16, 0, 33_200m), (order.Summary.Stage, order.Summary.Ordered, order.Summary.Received, order.Summary.Total));
        var black = order.Lines.Single(l => l.Item == "Black / 36").LineId;
        var beige = order.Lines.Single(l => l.Item == "Beige / 37").LineId;

        // First delivery: 4 of 10 black and all 6 beige, with Rs 600 freight spread by value.
        var first = await purchases.ReceiveAsync(new GoodsReceiptRequest(orderId, shop.Warehouse, Today, [new ReceiveLineInput(black, 4), new ReceiveLineInput(beige, 6)],
            Freight: 600m, DeliveryNote: "DN-1"));
        Assert.Equal(("GRN-000001", 10, 21_800m, false), (first.Number, first.Pieces, first.Value, first.OrderComplete));
        Assert.Equal(OrderStage.PartlyReceived, (await purchases.GetOrderAsync(orderId)).Summary.Stage);
        Assert.Equal((4, 8_226.42m), ((await InventoryManagementTests.BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand, (await InventoryManagementTests.BalanceAsync(shop, "1056-BLK-36")).StockValue));
        Assert.Equal(13_573.58m, (await InventoryManagementTests.BalanceAsync(shop, "1056-BEI-37")).StockValue);

        // No more than is still expected can arrive.
        var tooMany = await Assert.ThrowsAsync<AppValidationException>(() =>
            purchases.ReceiveAsync(new GoodsReceiptRequest(orderId, shop.Warehouse, Today, [new ReceiveLineInput(black, 7)])));
        Assert.Contains("6 pieces still expected", tooMany.Message, StringComparison.Ordinal);
        var second = await purchases.ReceiveAsync(new GoodsReceiptRequest(orderId, shop.Warehouse, Today, [new ReceiveLineInput(black, 6)]));
        Assert.True(second.OrderComplete);
        Assert.Equal(OrderStage.Received, (await purchases.GetOrderAsync(orderId)).Summary.Stage);
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.ReceiveAsync(new GoodsReceiptRequest(orderId, shop.Warehouse, Today, [new ReceiveLineInput(black, 1)])));
        Assert.Equal(33_800m, await AccountAsync(host, SystemAccounts.Inventory));
        Assert.Equal(-33_800m, await AccountAsync(host, SystemAccounts.GoodsReceivedNotBilled));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.Suppliers)); // nothing owed before the bill

        // The supplier's bill for both deliveries: Rs 300 discount on the bill. No stock moves.
        var receipts = await purchases.GetUnbilledReceiptsAsync(supplier);
        Assert.Equal(2, receipts.Count);
        int ledgerRows;
        await using (var db = host.CreateDbContext())
        {
            ledgerRows = await db.InventoryTransactions.CountAsync();
        }

        var bill = await purchases.EnterBillAsync(new SupplierBillRequest(supplier, "B-9001", Today, null, [.. receipts.Select(r => r.Id)], Discount: 300m, Freight: 600m,
            Tax: 0m, AmountPaid: 0m, null, null, Guid.CreateVersion7()));
        Assert.Equal(("PI-000001", 16, 33_500m, 33_500m), (bill.InvoiceNumber, bill.Pieces, bill.Total, bill.SupplierBalance));
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal(ledgerRows, await db.InventoryTransactions.CountAsync());
            var posted = await db.PurchaseInvoices.SingleAsync();
            Assert.Equal(Today.AddDays(30), posted.DueDate);
        }

        Assert.Equal(10, (await InventoryManagementTests.BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand);
        Assert.Equal(33_800m, await AccountAsync(host, SystemAccounts.Inventory));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.GoodsReceivedNotBilled));
        Assert.Equal(-33_500m, await AccountAsync(host, SystemAccounts.Suppliers));
        Assert.Equal(-300m, await AccountAsync(host, SystemAccounts.PurchasePriceDifferences));
        Assert.Empty(await purchases.GetUnbilledReceiptsAsync(supplier));
        var again = await Assert.ThrowsAsync<AppValidationException>(() => purchases.EnterBillAsync(new SupplierBillRequest(supplier, "B-9002", Today, null,
            [first.Id], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7())));
        Assert.Contains("already has a bill", again.Message, StringComparison.Ordinal);
        Assert.All((await purchases.GetOrderAsync(orderId)).Receipts, r => Assert.Equal("PI-000001", r.BillNumber));

        // An order that will not be delivered in full is closed; a draft order is cancelled; an approved one cannot be.
        var (rest, _) = await purchases.CreateOrderAsync(new PurchaseOrderRequest(supplier, Today, null, [new OrderLineInput(shop.Variants["1056-BLK-38"], 5, 2_000m)]),
            approve: true);
        var restLine = (await purchases.GetOrderAsync(rest)).Lines.Single().LineId;
        await purchases.ReceiveAsync(new GoodsReceiptRequest(rest, shop.Warehouse, Today, [new ReceiveLineInput(restLine, 2)]));
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.CancelOrderAsync(rest));
        await purchases.CloseOrderAsync(rest, "Supplier out of stock");
        var closed = await purchases.GetOrderAsync(rest);
        Assert.Equal((OrderStage.Closed, 0, "Supplier out of stock"), (closed.Summary.Stage, closed.Summary.Outstanding, closed.ClosedReason));
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.ReceiveAsync(new GoodsReceiptRequest(rest, shop.Warehouse, Today, [new ReceiveLineInput(restLine, 1)])));
        var (draft, draftNumber) = await purchases.CreateOrderAsync(new PurchaseOrderRequest(supplier, Today, null, [new OrderLineInput(shop.Variants["1056-BLK-38"], 1, 2_000m)]));
        Assert.Null(draftNumber);
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.ReceiveAsync(new GoodsReceiptRequest(draft, shop.Warehouse, Today, [])));
        await purchases.CancelOrderAsync(draft);
        Assert.Equal(OrderStage.Cancelled, (await purchases.GetOrderAsync(draft)).Summary.Stage);
        Assert.Equal(2, (await purchases.GetOrdersAsync(openOnly: false)).Count(o => o.Stage is OrderStage.Received or OrderStage.Closed));
        await AssertBooksAgreeAsync(host);
    }

    [Fact]
    public async Task Supplier_balances_follow_bills_payments_returns_and_advances_and_age_by_due_date()
    {
        await using var host = await TestHost.CreateAsync();
        var (shop, supplier) = await ShopAsync(host, terms: 30, creditLimit: 50_000m);
        var suppliers = host.Get<SupplierService>();
        var purchases = host.Get<PurchaseService>();

        // Owed Rs 10,000 from before the system, due 1 November: 42 days late today.
        await suppliers.SetOpeningBalanceAsync(supplier, 10_000m, new DateOnly(2026, 11, 1));
        await Assert.ThrowsAsync<AppValidationException>(() => suppliers.SetOpeningBalanceAsync(supplier, 5_000m, Today));
        var ageing = Assert.Single(await suppliers.GetAgeingAsync());
        Assert.Equal((10_000m, 10_000m, 0m), (ageing.Days31To60, ageing.Overdue, ageing.NotDue));
        Assert.Equal(-10_000m, await AccountAsync(host, SystemAccounts.Suppliers));
        Assert.Equal(10_000m, await AccountAsync(host, SystemAccounts.OpeningBalanceEquity));

        host.Clock.Advance(TimeSpan.FromMinutes(1)); // entries of one day keep the order they were made in
        // A credit purchase of Rs 50,000 due in 30 days goes over the credit limit (a warning, the goods are here).
        var purchase = await purchases.PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, shop.Warehouse, Today, "S-501",
            [Line(shop, "1056-BLK-36", 20, 2_500m)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()));
        Assert.Equal(60_000m, purchase.SupplierBalance);
        Assert.Contains("credit limit", purchase.Warning, StringComparison.Ordinal);
        Assert.True(Assert.Single(await suppliers.GetListAsync()).IsOverLimit);

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        // A payment on account pays the oldest first; sending the same payment twice records it once.
        var bank = await MethodAsync(host, SystemPaymentMethods.BankTransfer);
        var key = Guid.CreateVersion7();
        await Assert.ThrowsAsync<AppValidationException>(() => suppliers.PayAsync(new SupplierPaymentRequest(supplier, 15_000m, Today, bank, null, key)));
        var paid = await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 15_000m, Today, bank, "HBL-778", key));
        var repeat = await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 15_000m, Today, bank, "HBL-778", key));
        Assert.Equal(("SP-000001", 45_000m, false), (paid.Number, paid.BalanceAfter, paid.AlreadyRecorded));
        Assert.True(repeat.AlreadyRecorded);
        Assert.Equal(paid.Id, repeat.Id);
        ageing = Assert.Single(await suppliers.GetAgeingAsync());
        Assert.Equal((0m, 45_000m), (ageing.Overdue, ageing.NotDue));
        var open = Assert.Single(await suppliers.GetOpenBillsAsync(supplier));
        Assert.Equal(("S-501", 50_000m, 45_000m, Today.AddDays(30), 0), (open.SupplierInvoiceNumber, open.Amount, open.Open, open.DueDate, open.DaysOverdue));
        var voucher = await suppliers.GetVoucherAsync(paid.Id);
        Assert.Equal((60_000m, 45_000m, "Bank transfer", "HBL-778"), (voucher.BalanceBefore, voucher.BalanceAfter, voucher.Payment.Method, voucher.Payment.Reference));
        Assert.Equal(-15_000m, await AccountAsync(host, SystemAccounts.Bank));

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        // Two pairs go back against the bill: the supplier credits the price paid, the stock leaves at average cost.
        var returned = await purchases.ReturnAsync(new PurchaseReturnRequest(supplier, shop.Warehouse, Today, [new ReturnLineInput(shop.Variants["1056-BLK-36"], 2)],
            "Heel broken", purchase.InvoiceId));
        Assert.Equal(("PR-000001", 5_000m, 5_000m, 40_000m), (returned.Number, returned.Credit, returned.StockValue, returned.SupplierBalance));
        Assert.Equal(18, (await InventoryManagementTests.BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand);
        Assert.Equal(40_000m, Assert.Single(await suppliers.GetOpenBillsAsync(supplier)).Open);
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.ReturnAsync(new PurchaseReturnRequest(supplier, shop.Warehouse, Today,
            [new ReturnLineInput(shop.Variants["1056-BLK-37"], 1)], "Wrong size")));

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        // Paying more than is owed leaves an advance.
        var cash = await MethodAsync(host, SystemPaymentMethods.Cash);
        await suppliers.PayAsync(new SupplierPaymentRequest(supplier, 50_000m, Today, cash, null, Guid.CreateVersion7(), Notes: "Advance for the next order"));
        var details = await suppliers.GetAsync(supplier);
        Assert.Equal((10_000m, 50_000m, 65_000m, 5_000m, -10_000m, 10_000m),
            (details.Totals!.OpeningBalance, details.Totals.Purchases, details.Totals.Payments, details.Totals.Returns, details.Totals.Balance, details.Totals.Advance));
        ageing = Assert.Single(await suppliers.GetAgeingAsync());
        Assert.Equal((0m, 10_000m), (ageing.Payable, ageing.Advance));
        Assert.Empty(await suppliers.GetOpenBillsAsync(supplier));

        // The statement: every entry with its running balance; a start date brings the earlier ones forward.
        var statement = await suppliers.GetStatementAsync(supplier);
        Assert.Equal([10_000m, 60_000m, 45_000m, 40_000m, -10_000m], statement.Lines.Select(l => l.Balance));
        Assert.Equal(-10_000m, statement.ClosingBalance);
        var recent = await suppliers.GetStatementAsync(supplier, from: Today);
        Assert.Equal((10_000m, 4), (recent.BroughtForward, recent.Lines.Count));
        Assert.Equal(2, (await suppliers.GetPaymentsAsync(supplier)).Count);
        Assert.Equal(10_000m, await AccountAsync(host, SystemAccounts.Suppliers)); // a debit balance: the advance
        await AssertBooksAgreeAsync(host);

        // Supplier ledger rows are append-only.
        await using (var db = host.CreateDbContext())
        {
            db.SupplierLedgerEntries.Remove(await db.SupplierLedgerEntries.FirstAsync());
            await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Suppliers_and_ways_of_paying_are_ready_and_staff_without_the_permissions_are_refused()
    {
        await using var host = await TestHost.CreateAsync();
        var (shop, supplier) = await ShopAsync(host);
        var suppliers = host.Get<SupplierService>();
        var purchases = host.Get<PurchaseService>();

        // Reference data: five ways of paying, each linked to its account; supplier codes and duplicate names.
        // Cards, gift cards and customer credit are for the till only.
        Assert.Equal(["Cash", "Bank transfer", "Easypaisa", "JazzCash", "Raast", "Cheque"], (await suppliers.GetPaymentMethodsAsync()).Select(m => m.Name));
        await using (var db = host.CreateDbContext())
        {
            Assert.All(await db.PaymentMethods.ToListAsync(), m => Assert.NotNull(m.AccountId));
        }

        var second = await suppliers.CreateAsync(new SupplierInput("Bata Distributors", PaymentTermsDays: 15));
        Assert.Equal(["S0001", "S0002"], (await suppliers.GetListAsync()).OrderBy(s => s.Code).Select(s => s.Code));
        await Assert.ThrowsAsync<AppValidationException>(() => suppliers.CreateAsync(new SupplierInput("  stylo   traders ")));
        await suppliers.UpdateAsync(second, new SupplierInput("Bata Distributors", Notes: "Sends stock on Mondays", IsActive: false));
        Assert.False((await suppliers.GetAsync(second)).IsActive);
        await Assert.ThrowsAsync<AppValidationException>(() => purchases.PostDirectPurchaseAsync(new DirectPurchaseRequest(second, shop.Warehouse, Today, "X1",
            [Line(shop, "1056-BLK-36", 1, 2_000m)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7())));

        // A role that may only look at purchases sees no supplier figures and can change nothing.
        var roles = host.Get<RoleManagementService>();
        var viewer = await roles.CreateRoleAsync("Purchase viewer", "Looks at purchases");
        await roles.SetPermissionsAsync(viewer, [Permissions.PurchasingView, Permissions.InventoryViewStock]);
        await host.CreateAndSignInAsync("viewer", viewer);
        var list = await suppliers.GetListAsync();
        Assert.All(list, s => Assert.Null(s.Balance));
        Assert.Null((await suppliers.GetAsync(supplier)).Totals);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => suppliers.CreateAsync(new SupplierInput("New supplier")));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => suppliers.SetOpeningBalanceAsync(supplier, 1_000m, Today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => suppliers.GetStatementAsync(supplier));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => suppliers.GetAgeingAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => suppliers.PayAsync(new SupplierPaymentRequest(supplier, 100m, Today, Guid.CreateVersion7(), null,
            Guid.CreateVersion7())));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => purchases.PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, shop.Warehouse, Today, "X2",
            [Line(shop, "1056-BLK-36", 1, 2_000m)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7())));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => purchases.CreateOrderAsync(new PurchaseOrderRequest(supplier, Today, null,
            [new OrderLineInput(shop.Variants["1056-BLK-36"], 1, 1m)])));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => purchases.ReturnAsync(new PurchaseReturnRequest(supplier, shop.Warehouse, Today,
            [new ReturnLineInput(shop.Variants["1056-BLK-36"], 1)], "Damaged")));

        // An Inventory Manager receives goods but cannot approve orders; a cashier cannot open purchasing at all.
        await ProductCatalogTests.SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        var (order, _) = await purchases.CreateOrderAsync(new PurchaseOrderRequest(supplier, Today, null, [new OrderLineInput(shop.Variants["1056-BLK-36"], 3, 2_000m)]));
        await host.CreateAndSignInAsync("stock", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.InventoryManager));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => purchases.ApproveOrderAsync(order));
        await ProductCatalogTests.SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        await purchases.ApproveOrderAsync(order);
        await ProductCatalogTests.SignInAgainAsync(host, "stock", ProductCatalogTests.StaffPassword);
        var line = (await purchases.GetOrderAsync(order)).Lines.Single();
        Assert.Null(line.UnitCost); // no supplier prices for the store keeper
        await purchases.ReceiveAsync(new GoodsReceiptRequest(order, shop.Warehouse, Today, [new ReceiveLineInput(line.LineId, 3)]));
        await ProductCatalogTests.SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        await host.CreateAndSignInAsync("till", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Cashier));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => suppliers.GetListAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => purchases.GetPurchasesAsync());
    }
}

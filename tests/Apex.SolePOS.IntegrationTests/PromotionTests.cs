using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Offers end to end: set up by the owner, found by the till, recorded on the sale lines, given back with returns and
/// exchanges, limited, reported, and kept from selling below the lowest price without a manager.
/// </summary>
public sealed class PromotionTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time
    private const string Cash = SystemPaymentMethods.Cash;

    private static PromotionService Offers(Till till) => till.Host.Get<PromotionService>();

    private static PromotionTerms Terms(PromotionType type, decimal value, DiscountType unit = DiscountType.Percentage) => new(type, unit, value, Today, Today.AddDays(9));

    private static Task<Guid> SaveAsync(Till till, string name, PromotionTerms terms, params (PromotionTargetKind, Guid)[] targets) =>
        Offers(till).SaveAsync(new SavePromotionRequest(null, name, null, terms, targets));

    private static async Task<SaleResult> SellAsync(Till till, decimal cash, params SaleLineInput[] lines) =>
        await till.Sales.CompleteAsync(Bill(lines) with { Payments = [Pay(till, Cash, cash)] });

    private static async Task BooksAgreeAsync(TestHost host)
    {
        var checks = await host.Get<PeriodService>().CheckAsync();
        Assert.True(checks.All(c => c.IsOk), string.Join("; ", checks.Where(c => !c.IsOk).Select(c => $"{c.Name}: {c.Detail}")));
        await AssertStockAgreesAsync(host);
    }

    /// <summary>Article 1057 "Ladies Pump" (cost 3,000, retail 6,000), five pieces of Red 37.</summary>
    private static async Task<(Guid Product, Guid Variant)> PumpAsync(Till till, decimal? minimum = null, string? collection = null)
    {
        var products = till.Host.Get<ProductService>();
        var category = (await products.GetDetailsAsync(till.Shop.Heel)).CategoryId;
        var id = await products.CreateAsync(new ProductInput("1057", "Ladies Pump", category, 3_000m, 6_000m, Collection: collection, MinimumSalePrice: minimum),
            new VariantPlan(SizeSystem.EU, ["Red"], ["37"]));
        var variant = Assert.Single((await products.GetDetailsAsync(id)).Variants).Id;
        await till.Host.Get<StockService>().PostOpeningStockAsync(new OpeningStockRequest(id, till.Shop.Warehouse, [new OpeningStockLine(variant, 5)]));
        return (id, variant);
    }

    private static async Task OpenShiftIfNeededAsync(TestHost host)
    {
        if ((await host.Get<ShiftService>().GetDeskAsync()).Shift is null)
        {
            await OpenShiftAsync(host);
        }
    }

    private static object? Cell(ReportTable table, object?[] row, string column) => row[table.Columns.Select(c => c.Name).ToList().IndexOf(column)];

    // ------------------------------------------------------------------ the sale

    [Fact]
    public async Task An_offer_is_found_by_itself_and_recorded_on_the_lines_the_receipt_and_the_accounts()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (pump, pumpVariant) = await PumpAsync(till);
        var offer = await SaveAsync(till, "Eid Sale", Terms(PromotionType.Article, 20), (PromotionTargetKind.Article, till.Shop.Heel));
        await SaveAsync(till, "Next month", Terms(PromotionType.Percentage, 50) with { StartsOn = Today.AddDays(1) });
        Assert.Equal("Eid Sale", Assert.Single((await till.Sales.GetTillAsync()).Offers).Name); // tomorrow's offer is not for today's till

        var sale = await SellAsync(till, 13_200m, Line(till, "1056-BLK-36", 2), new SaleLineInput(pumpVariant, 1, 6_000m, 0));

        Assert.Equal((13_200m, 0m), (sale.Total, sale.Change)); // 9,000 - 1,800 + 6,000
        await using (var db = host.CreateDbContext())
        {
            var saved = await db.Sales.Include(s => s.Lines).SingleAsync();
            Assert.Equal((15_000m, 1_800m, 0m, 13_200m), (saved.Subtotal, saved.PromotionDiscount, saved.GivenDiscount, saved.GrandTotal));
            Assert.Equal([(1_800m, 7_200m), (0m, 6_000m)], saved.Lines.OrderBy(l => l.LineNumber).Select(l => (l.PromotionAmount, l.NetAmount)));
            var row = await db.SalePromotions.SingleAsync();
            Assert.Equal((offer, "Eid Sale", 2, 1_800m), (row.PromotionId, row.Name, row.Pieces, row.Amount));
        }

        var receipt = await till.Sales.GetReceiptAsync(sale.SaleId, again: false);
        Assert.Equal([("Eid Sale", 1_800m)], receipt.Offers.Select(o => (o.Name, o.Amount)));
        Assert.Equal((1_800m, 13_200m), (receipt.OfferDiscount, receipt.Total));
        Assert.Equal([("Eid Sale", 1_800m)], receipt.Lines.SelectMany(l => l.Offers).Select(o => (o.Name, o.Amount)));
        Assert.Equal(13_200m, await AccountAsync(host, SystemAccounts.CashInShop));
        await BooksAgreeAsync(host);
        Assert.NotEqual(pump, till.Shop.Heel);
    }

    [Fact]
    public async Task The_recorded_offers_of_a_posted_sale_can_never_change()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SaveAsync(till, "Sale", Terms(PromotionType.Percentage, 10));
        await SellAsync(till, 4_050m, Line(till, "1056-BLK-36", 1));

        await using var db = host.CreateDbContext();
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE SalePromotions SET Amount = 1"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM SalePromotions"));
    }

    [Fact]
    public async Task Overlapping_offers_the_cashiers_discount_and_membership_count_in_a_fixed_order()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (_, pump) = await PumpAsync(till);
        await host.Get<LoyaltyService>().SaveLevelAsync(new SaveLevelRequest(null, "Silver", 0, 10m, 1m));
        var member = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", "0300-1234567", JoinMembership: true));
        await SaveAsync(till, "Everything 10%", Terms(PromotionType.Percentage, 10));
        await SaveAsync(till, "Heel 20%", Terms(PromotionType.Article, 20) with { Priority = 1, WithMembership = true }, (PromotionTargetKind.Article, till.Shop.Heel));

        // Heel: 4,500 - 900 (its own offer, not also the 10%) = 3,600, member 10% = 360. Pump: 6,000 - 600; no membership on top.
        var sale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1), new SaleLineInput(pump, 1, 6_000m, 0)) with
        {
            CustomerId = member.Id,
            Payments = [Pay(till, Cash, 8_640m)],
            ExpectedTotal = 8_640m,
        });

        Assert.Equal(8_640m, sale.Total);
        var receipt = await till.Sales.GetReceiptAsync(sale.SaleId, again: false);
        Assert.Equal([("Everything 10%", 600m), ("Heel 20%", 900m)], receipt.Offers.Select(o => (o.Name, o.Amount)).OrderBy(o => o.Name));
        Assert.Equal(360m, receipt.MembershipDiscount);
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task The_sale_is_refused_when_the_total_differs_from_what_the_customer_was_told()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var offer = await SaveAsync(till, "Sale", Terms(PromotionType.Percentage, 10));
        var request = Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, Cash, 4_500m)], ExpectedTotal = 4_050m };
        await Offers(till).SwitchAsync(offer, active: false); // while the customer looks for the money

        await Assert.ThrowsAsync<BillChangedException>(() => till.Sales.CompleteAsync(request));
        Assert.Equal(10, await OnHandAsync(till, "1056-BLK-36"));
        Assert.Equal(4_500m, (await till.Sales.CompleteAsync(request with { ExpectedTotal = 4_500m })).Total);
    }

    [Fact]
    public async Task An_offer_can_be_left_out_and_a_held_bill_remembers_it()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var offer = await SaveAsync(till, "Sale", Terms(PromotionType.Percentage, 10));
        var held = await till.Sales.HoldAsync(new HoldRequest([new HeldLine(till.Variant("1056-BLK-36"), 1, Retail, 0)], 0, null, SalePriceLevel.Retail, "Later") { LeftOutOffers = [offer] });
        Assert.Equal(4_500m, Assert.Single(await till.Sales.GetHeldAsync()).Total);
        Assert.Equal([offer], (await till.Sales.ResumeAsync(held)).LeftOutOffers);

        Assert.Equal(4_500m, (await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { LeftOutOffers = [offer], Payments = [Pay(till, Cash, 4_500m)] })).Total);
        await using var db = host.CreateDbContext();
        Assert.Contains("Sale", (await db.AuditLogs.Where(a => a.Action == AuditActions.SaleCompleted).Select(a => a.Details).SingleAsync())!, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ lowest price

    [Fact]
    public async Task An_offer_below_the_lowest_price_needs_a_manager_unless_one_approved_the_offer()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var (product, pump) = await PumpAsync(till, minimum: 5_000m);
        var terms = Terms(PromotionType.Article, 25);
        var offer = await SaveAsync(till, "Pump 25%", terms, (PromotionTargetKind.Article, product));
        var below = Assert.Single((await Offers(till).GetOfferAsync(offer)).Coverage.BelowMinimum);
        Assert.Equal(("1057", 4_500m, 5_000m), (below.ArticleNumber, below.OfferPrice, below.MinimumPrice)); // the owner is warned when saving

        await SignInAsCashierAsync(host);
        await OpenShiftIfNeededAsync(host);
        var request = Bill(new SaleLineInput(pump, 1, 6_000m, 0)) with { Payments = [Pay(till, Cash, 4_500m)] };
        var ask = await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => till.Sales.CompleteAsync(request));
        Assert.Equal(Permissions.SalesDiscountOverride, ask.Permission);
        Assert.Contains("lowest price", ask.Message, StringComparison.Ordinal);
        Assert.Equal(4_500m, (await till.Sales.CompleteAsync(request with { DiscountApproval = OwnerApproval() })).Total);

        // Approved once on the offer itself: the cashier needs nobody, but a discount of their own on top still does.
        await SignInAsOwnerAsync(host);
        await Offers(till).SaveAsync(new SavePromotionRequest(offer, "Pump 25%", null, terms with { BelowMinimumApproved = true }, [(PromotionTargetKind.Article, product)]));
        await ProductCatalogTests.SignInAgainAsync(host, "cashier", "Staff12345");
        Assert.Equal(4_500m, (await till.Sales.CompleteAsync(request with { IdempotencyKey = Guid.CreateVersion7() })).Total);
        await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() =>
            till.Sales.CompleteAsync(Bill(new SaleLineInput(pump, 1, 6_000m, 10m)) with { Payments = [Pay(till, Cash, 4_490m)] }));
    }

    // ------------------------------------------------------------------ coupons and limits

    [Fact]
    public async Task Coupons_open_their_offer_until_they_are_used_up()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var offer = await SaveAsync(till, "Welcome", Terms(PromotionType.Coupon, 500, DiscountType.FixedAmount) with { MinimumAmount = 4_000 });
        await Offers(till).AddCouponAsync(offer, "welcome 500", 1);
        await Assert.ThrowsAsync<AppValidationException>(() => Offers(till).AddCouponAsync(offer, "WELCOME500", null)); // the same code
        var made = await Offers(till).MakeCouponsAsync(offer, 20, 1);
        Assert.Equal(20, made.Distinct().Count());
        Assert.All(made, c => Assert.Equal(8, c.Length));
        Assert.True((await till.Sales.GetTillAsync()).HasCoupons);

        Assert.Equal(4_500m, (await SellAsync(till, 4_500m, Line(till, "1056-BLK-36", 1))).Total); // no code, no discount
        Assert.Equal("Welcome", (await till.Sales.CheckCouponAsync("welcome500")).Offer.Name);
        var withCode = Bill(Line(till, "1056-BLK-36", 1)) with { CouponCode = "Welcome500", Payments = [Pay(till, Cash, 4_000m)] };
        Assert.Equal(4_000m, (await till.Sales.CompleteAsync(withCode)).Total);

        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CheckCouponAsync("WELCOME500")); // used up
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(withCode with { IdempotencyKey = Guid.CreateVersion7() }));
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CheckCouponAsync("NOSUCHCODE"));
        Assert.True((await till.Sales.CompleteAsync(withCode)).AlreadyRecorded); // pressing twice neither sells nor counts twice
        var coupon = (await Offers(till).GetOfferAsync(offer)).Coupons.Single(c => c.MaxUses == 1 && c.Bills == 1);
        Assert.True(coupon.IsUsedUp);

        var unused = (await Offers(till).GetOfferAsync(offer)).Coupons.First(c => c.Bills == 0);
        await Offers(till).SwitchCouponAsync(unused.Id, active: false);
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CheckCouponAsync(unused.Code));
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Limits_count_bills_in_all_and_for_each_customer()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var first = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", "0300-1234567"));
        var second = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Bilal Ahmed", "0300-7654321"));
        var offer = await SaveAsync(till, "First bill", Terms(PromotionType.Percentage, 10) with { MaxUses = 2, MaxUsesPerCustomer = 1 });
        async Task<decimal> BuyAsync(Guid? customer)
        {
            var bill = Bill(Line(till, "1056-BLK-36", 1)) with { CustomerId = customer };
            var total = customer is null || !await OpenAsync(customer.Value) ? 4_500m : 4_050m;
            return (await till.Sales.CompleteAsync(bill with { Payments = [Pay(till, Cash, total)] })).Total;
        }

        async Task<bool> OpenAsync(Guid customer) =>
            (await till.Sales.GetOffersAsync()) is [var rule, ..] && (await till.Sales.GetCustomerAsync(customer))!.OfferUses.GetValueOrDefault(rule.Id) == 0;

        Assert.Equal(4_500m, await BuyAsync(null)); // a walk-in customer cannot be counted
        Assert.Equal(4_050m, await BuyAsync(first.Id));
        Assert.Equal(4_500m, await BuyAsync(first.Id));
        Assert.Equal(4_050m, await BuyAsync(second.Id));
        Assert.Equal(PromotionState.UsedUp, (await Offers(till).GetOfferAsync(offer)).State);
        Assert.Empty(await till.Sales.GetOffersAsync());

        // A limit added later counts the bills there already were.
        var open = await SaveAsync(till, "Open", Terms(PromotionType.Percentage, 10));
        await SellAsync(till, 4_050m, Line(till, "1056-BLK-37", 1));
        await SellAsync(till, 4_050m, Line(till, "1056-BLK-37", 1));
        await Offers(till).SaveAsync(new SavePromotionRequest(open, "Open", null, Terms(PromotionType.Percentage, 10) with { MaxUses = 3 }, []));
        await SellAsync(till, 4_050m, Line(till, "1056-BLK-37", 1));
        Assert.Equal(PromotionState.UsedUp, (await Offers(till).GetOfferAsync(open)).State);
    }

    [Fact]
    public async Task Two_tills_cannot_use_the_same_coupon_for_one_bill()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var offer = await SaveAsync(till, "Once", Terms(PromotionType.Coupon, 10));
        await Offers(till).AddCouponAsync(offer, "ONCE", 1);

        var sales = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { CouponCode = "ONCE", Payments = [Pay(till, Cash, 4_050m)] });
                return true;
            }
            catch (Exception ex) when (ex is AppValidationException or DbUpdateException or Microsoft.Data.Sqlite.SqliteException)
            {
                return false;
            }
        }));

        Assert.Equal(1, sales.Count(done => done));
        Assert.Equal(9, await OnHandAsync(till, "1056-BLK-36"));
        Assert.Equal(1, (await Offers(till).GetOfferAsync(offer)).Bills);
        await BooksAgreeAsync(host);
    }

    // ------------------------------------------------------------------ returns and exchanges

    [Fact]
    public async Task Returned_pieces_of_buy_one_get_one_are_worth_what_was_paid_whichever_comes_back()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var returns = host.Get<ReturnService>();
        var (_, pump) = await PumpAsync(till);
        await SaveAsync(till, "Buy 1 get 1", Terms(PromotionType.BuyOneGetOne, 100));
        var sale = await SellAsync(till, 6_000m, new SaleLineInput(pump, 1, 6_000m, 0), Line(till, "1056-BLK-36", 1));
        Assert.Equal(6_000m, sale.Total); // the 4,500 heel is the cheaper one

        // 4,500 off is shared 6,000 : 4,500, so each piece is worth its part of the 6,000 paid.
        var lines = (await returns.GetSaleAsync(sale.SaleId)).Lines;
        var worth = lines.ToDictionary(l => l.ArticleNumber, l => l.ValueOf(1));
        Assert.Equal(6_000m, worth.Values.Sum());
        Assert.InRange(worth["1057"], 3_428m, 3_429m);
        foreach (var line in lines)
        {
            var back = await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), sale.SaleId,
                [new ReturnLineInput(line.SaleLineId, 1, ReturnCondition.Resellable, "Changed mind")], till.Method(Cash), null, null, null));
            Assert.Equal(worth[line.ArticleNumber], back.Value);
        }

        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.CashInShop)); // exactly what was paid went back
        Assert.Equal(10, await OnHandAsync(till, "1056-BLK-36"));
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task A_return_after_the_offer_ended_gives_back_what_was_paid_not_the_full_price()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var returns = host.Get<ReturnService>();
        var offer = await SaveAsync(till, "Sale", Terms(PromotionType.Percentage, 33));
        var sale = await SellAsync(till, 9_045m, Line(till, "1056-BLK-36", 3)); // 1,485 off each piece
        await Offers(till).SwitchAsync(offer, active: false);

        var line = Assert.Single((await returns.GetSaleAsync(sale.SaleId)).Lines);
        Assert.Equal([3_015m, 3_015m, 3_015m], line.PiecesOf(3));
        var back = await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), sale.SaleId, [new ReturnLineInput(line.SaleLineId, 1, ReturnCondition.Resellable, "Too small")],
            till.Method(Cash), null, null, null));
        Assert.Equal(3_015m, back.Value);

        var report = await host.Get<PromotionReportService>().RunAsync(PromotionReportKind.Effectiveness, Today, Today);
        var row = Assert.Single(report.Rows);
        Assert.Equal((4_455m, 9_045m, 3_015m, 6_030m, 1_030m),
            (Cell(report, row, "Discount"), Cell(report, row, "Sold for"), Cell(report, row, "Came back"), Cell(report, row, "Sales kept"), Cell(report, row, "Gross profit")));
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task An_exchange_for_another_size_costs_nothing_and_other_articles_get_todays_offers()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var returns = host.Get<ReturnService>();
        var (product, pump) = await PumpAsync(till);
        var ended = await SaveAsync(till, "Heel sale", Terms(PromotionType.Article, 20), (PromotionTargetKind.Article, till.Shop.Heel));
        var first = await SellAsync(till, 3_600m, Line(till, "1056-BLK-36", 1));
        var second = await SellAsync(till, 3_600m, Line(till, "1056-BLK-36", 1));
        await Offers(till).SwitchAsync(ended, active: false);
        await SaveAsync(till, "Pump sale", Terms(PromotionType.Article, 10), (PromotionTargetKind.Article, product));

        async Task<ReturnResult> ExchangeAsync(Guid sale, SaleLineInput taken, params SalePaymentInput[] payments) => await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), sale,
            [new ReturnLineInput((await returns.GetSaleAsync(sale)).Lines[0].SaleLineId, 1, ReturnCondition.Resellable, "Too small")],
            new CompleteSaleRequest(Guid.Empty, [taken], payments), null, null, null));

        var size = await ExchangeAsync(first.SaleId, Line(till, "1056-BLK-37", 1)); // the heel is 4,500 again today
        Assert.Equal((3_600m, 3_600m, 0m, 0m), (size.NewSaleTotal, size.ExchangeCredit, size.CustomerPaid, size.RefundPaid));

        var other = await ExchangeAsync(second.SaleId, new SaleLineInput(pump, 1, 6_000m, 0), Pay(till, Cash, 1_800m));
        Assert.Equal((5_400m, 3_600m, 1_800m), (other.NewSaleTotal, other.ExchangeCredit, other.CustomerPaid));
        await BooksAgreeAsync(host);
    }

    // ------------------------------------------------------------------ setting up

    [Fact]
    public async Task An_offer_that_was_used_keeps_what_it_gave_and_can_be_copied()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var terms = Terms(PromotionType.Percentage, 10);
        var id = await SaveAsync(till, "Sale", terms);
        Task ChangeAsync(PromotionTerms to, string name = "Sale") => Offers(till).SaveAsync(new SavePromotionRequest(id, name, null, to, []));
        await ChangeAsync(terms with { Value = 15 }); // not used yet
        await SellAsync(till, 3_825m, Line(till, "1056-BLK-36", 1));

        Assert.Contains("already used", (await Assert.ThrowsAsync<AppValidationException>(() => ChangeAsync(terms with { Value = 20 }))).Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() => Offers(till).SaveAsync(
            new SavePromotionRequest(id, "Sale", null, terms with { Value = 15 }, [(PromotionTargetKind.Article, till.Shop.Heel)])));
        await ChangeAsync(terms with { Value = 15, EndsOn = Today.AddDays(30), Priority = 5 }, "Winter Sale");

        var now = await Offers(till).GetOfferAsync(id);
        Assert.Equal(("Winter Sale", Today.AddDays(30), 5, true, 1, 675m), (now.Name, now.Terms.EndsOn, now.Terms.Priority, now.IsUsed, now.Bills, now.Discount));
        Assert.Equal(3, now.History.Count); // added, 15%, renamed and longer
        Assert.Contains("15%", now.History[1].What, StringComparison.Ordinal);
        await using var db = host.CreateDbContext();
        Assert.Equal("Sale", (await db.SalePromotions.SingleAsync()).Name); // the receipt of that day stays the same
        await Assert.ThrowsAsync<AppValidationException>(() => SaveAsync(till, "Winter Sale", terms)); // two offers of one name at the same time
    }

    [Fact]
    public async Task Collections_come_ready_take_own_names_and_bring_their_articles_into_an_offer()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var offers = Offers(till);
        var ready = await offers.GetCollectionsAsync();
        Assert.Equal(["Back to School", "Bridal Collection", "Clearance Sale", "Eid Collection", "New Arrivals", "Summer Collection", "Winter Collection"], ready.Select(c => c.Name));
        var (_, pump) = await PumpAsync(till, collection: "Eid Collection");
        var eid = ready.Single(c => c.Name == "Eid Collection").Id;

        Assert.Equal(1, await offers.AddArticlesAsync(eid, "1056, 1057")); // 1057 has it in its details already
        Assert.Equal(0, await offers.AddArticlesAsync(eid, "1056"));
        Assert.Contains("9999", (await Assert.ThrowsAsync<AppValidationException>(() => offers.AddArticlesAsync(eid, "1056 9999"))).Message, StringComparison.Ordinal);
        var own = await offers.SaveCollectionAsync(null, "Wedding Season", active: true);
        await Assert.ThrowsAsync<AppValidationException>(() => offers.SaveCollectionAsync(null, "wedding season", active: true));
        Assert.Equal(1, await offers.AddArticlesAsync(own, "1056")); // an article may be in several

        await SaveAsync(till, "Eid offer", Terms(PromotionType.Percentage, 10), (PromotionTargetKind.Collection, eid));
        Assert.Equal((2, "Eid offer"), (await offers.GetCollectionsAsync()).Where(c => c.Id == eid).Select(c => (c.Articles, c.Offers!)).Single());
        Assert.Equal(9_450m, (await SellAsync(till, 9_450m, Line(till, "1056-BLK-36", 1), new SaleLineInput(pump, 1, 6_000m, 0))).Total);

        var articles = await offers.GetCollectionArticlesAsync(eid);
        Assert.Equal([("1056", false), ("1057", true)], articles.Select(a => (a.ArticleNumber, a.FromDetails)));
        await Assert.ThrowsAsync<AppValidationException>(() => offers.RemoveArticleAsync(eid, articles[1].ProductId));
        await offers.RemoveArticleAsync(eid, articles[0].ProductId);
        Assert.Equal(4_500m, (await SellAsync(till, 4_500m, Line(till, "1056-BLK-36", 1))).Total);
    }

    [Fact]
    public async Task Only_people_with_the_permission_see_and_change_offers()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var offer = await SaveAsync(till, "Sale", Terms(PromotionType.Percentage, 10));
        var offers = Offers(till);

        await SignInAsCashierAsync(host);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => offers.GetOffersAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<PromotionReportService>().RunAsync(PromotionReportKind.Bills, Today, Today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => SaveAsync(till, "Mine", Terms(PromotionType.Percentage, 90)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => offers.SwitchAsync(offer, active: false));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => offers.AddCouponAsync(offer, "MINE", null));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => offers.SaveCollectionAsync(null, "Mine", active: true));
        Assert.Single(await till.Sales.GetOffersAsync()); // the till still uses them

        await SignInAsOwnerAsync(host);
        await host.CreateAndSignInAsync("accountant", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Accountant));
        Assert.Single(await offers.GetOffersAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => offers.SwitchAsync(offer, active: false));
        var collection = (await offers.GetCollectionsAsync())[0].Id;
        await Assert.ThrowsAsync<PermissionDeniedException>(() => offers.AddArticlesAsync(collection, "1056"));
    }

    // ------------------------------------------------------------------ reports

    [Fact]
    public async Task Reports_tell_what_the_offers_sold_and_go_to_excel()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var heel = await SaveAsync(till, "Heel 20%", Terms(PromotionType.Article, 20), (PromotionTargetKind.Article, till.Shop.Heel));
        var code = await SaveAsync(till, "Code", Terms(PromotionType.Coupon, 10) with { Priority = 1 });
        await Offers(till).AddCouponAsync(code, "TEN", null);
        await SellAsync(till, 7_200m, Line(till, "1056-BLK-36", 2));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 1)) with { CouponCode = "TEN", Payments = [Pay(till, Cash, 4_050m)] });
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 1)) with { LeftOutOffers = [heel], Payments = [Pay(till, Cash, 4_500m)] });

        var reports = host.Get<PromotionReportService>();
        var effect = await reports.RunAsync(PromotionReportKind.Effectiveness, Today, Today);
        var row = effect.Rows.Single(r => Equals(r[0], "Heel 20%"));
        Assert.Equal((1, 2, 1_800m, 7_200m, 2_200m, 7_200m),
            (Cell(effect, row, "Bills"), Cell(effect, row, "Pieces"), Cell(effect, row, "Discount"), Cell(effect, row, "Sold for"), Cell(effect, row, "Gross profit"), Cell(effect, row, "Average bill")));
        Assert.Contains("1 bill in these days had no offer; on average Rs 4,500", effect.Note!, StringComparison.Ordinal);
        Assert.Equal(2, (await reports.RunAsync(PromotionReportKind.Bills, Today, Today)).Rows.Count);
        Assert.Equal("TEN", Assert.Single((await reports.RunAsync(PromotionReportKind.Bills, Today, Today, code)).Rows)[3]);
        Assert.Equal(2, (await reports.RunAsync(PromotionReportKind.Articles, Today, Today)).Rows.Count);
        var coupon = Assert.Single((await reports.RunAsync(PromotionReportKind.Coupons, Today, Today)).Rows);
        Assert.Equal(("TEN", "Running", 1, 450m), (coupon[0], coupon[2], coupon[4], coupon[5]));
        Assert.Equal(7, (await reports.RunAsync(PromotionReportKind.Collections, Today, Today)).Rows.Count);
        foreach (var info in PromotionReportService.Catalog)
        {
            var table = await reports.RunAsync(info.Kind, Today, Today);
            Assert.All(table.Rows, r => Assert.Equal(table.Columns.Count, r.Length));
            Assert.True(table.Totals is null || table.Totals.Length == table.Columns.Count, info.Name);
            using var file = new MemoryStream();
            await reports.ExportAsync(info.Kind, Today, Today, null, file);
            Assert.True(file.Length > 1_000);
        }

        // A manager sees the offers but not the profit.
        var withoutProfit = await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Manager);
        await host.CreateAndSignInAsync("manager", withoutProfit);
        var seesProfit = host.Session.HasPermission(Permissions.AccountsViewProfit) || host.Session.HasPermission(Permissions.DashboardGrossProfit);
        Assert.Equal(seesProfit, (await reports.RunAsync(PromotionReportKind.Effectiveness, Today, Today)).Columns.Any(c => c.Name == "Gross profit"));
    }
}

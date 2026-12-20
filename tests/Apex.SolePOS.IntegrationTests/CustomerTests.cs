using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Customers and loyalty end to end: profiles and history, membership discounts, points earned, used, expired and
/// taken back with returns, reminders and receipts that need the customer's consent, the mail account, the reports and
/// who may do what. The value of all points always equals the Loyalty points account.
/// </summary>
public sealed class CustomerTests
{
    private static readonly DateOnly Today = new(2026, 12, 13); // TestHost clock, Pakistan time
    private static readonly DateOnly MonthStart = new(2026, 12, 1);

    /// <summary>1 point for Rs 100, worth Rs 2.</summary>
    private static readonly LoyaltySettings Rules = new(true, 100m, 2m, 10, null, 0m);

    private static async Task<Till> LoyalTillAsync(TestHost host, LoyaltySettings? rules = null)
    {
        var till = await TillAsync(host);
        await host.Get<LoyaltyService>().SaveSettingsAsync(rules ?? Rules);
        return till with { Info = await till.Sales.GetTillAsync() };
    }

    private static Task<TillCustomer> MemberAsync(Till till, string name = "Ayesha Khan", string? phone = "0300-1234567") =>
        till.Sales.AddCustomerAsync(new NewCustomerRequest(name, phone, JoinMembership: true));

    private static Task<SaleResult> BuyAsync(Till till, Guid customer, int pieces = 1, decimal points = 0, decimal total = Retail, string sku = "1056-BLK-36") =>
        till.Sales.CompleteAsync(Bill(Line(till, sku, pieces)) with
        {
            CustomerId = customer,
            Payments = points == 0
                ? [Pay(till, SystemPaymentMethods.Cash, total * pieces)]
                : [Pay(till, SystemPaymentMethods.LoyaltyPoints, points), Pay(till, SystemPaymentMethods.Cash, (total * pieces) - points)],
        });

    private static async Task<int> PointsAsync(TestHost host, Guid customer)
    {
        await using var db = host.CreateDbContext();
        var balance = await db.Customers.Where(c => c.Id == customer).Select(c => c.PointsBalance).SingleAsync();
        Assert.Equal(balance, await db.LoyaltyTransactions.Where(t => t.CustomerId == customer).SumAsync(t => t.Points));
        return balance;
    }

    private static async Task BooksAgreeAsync(TestHost host)
    {
        var checks = await host.Get<PeriodService>().CheckAsync();
        Assert.True(checks.All(c => c.IsOk), string.Join("; ", checks.Where(c => !c.IsOk).Select(c => $"{c.Name}: {c.Detail}")));
        Assert.Contains(checks, c => c.Name == "Loyalty points");
    }

    private static async Task<SaleReturnResult> ReturnAsync(Till till, Guid sale, int quantity, string? method = SystemPaymentMethods.Cash)
    {
        var returns = till.Host.Get<ReturnService>();
        var found = await returns.GetSaleAsync(sale);
        var value = found.Lines.Single().ValueOf(quantity);
        var result = await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), sale, [new(found.Lines.Single().SaleLineId, quantity, ReturnCondition.Resellable, "Changed mind")],
            method is null ? null : till.Method(method), null, null, null));

        // What the screen shows beforehand is what is posted.
        Assert.Equal(found.Points.Back(value), (result.PointsBack, result.PointsBackValue));
        Assert.Equal(found.Points.TakenBack(value), result.PointsTakenBack);
        return new SaleReturnResult(result, await returns.GetReceiptAsync(result.ReturnId, again: false));
    }

    private sealed record SaleReturnResult(ReturnResult Result, ReturnReceiptData Receipt);

    // ------------------------------------------------------------------ profiles

    [Fact]
    public async Task A_customer_is_found_by_phone_however_it_is_written_and_registered_once()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var customers = host.Get<CustomerService>();
        var id = await customers.SaveAsync(new SaveCustomerRequest(null, " Ayesha Khan ", "0300-1234567", "+92 321 7654321", "ayesha@example.com", "Jinnah Town", "38", IsMember: true,
            Category: CustomerCategory.Vip, CreditLimit: 20_000m, Notes: "Prefers black", AllowsMessages: true, OpeningBalance: 1_500m));

        foreach (var text in new[] { "0300 1234567", "+92 300 1234567", "00923001234567", "3001234", "ayesha", "C0001", "m0001" })
        {
            Assert.Equal(id, Assert.Single(await customers.GetListAsync(text)).Id);
            Assert.Equal(id, Assert.Single(await till.Sales.SearchCustomersAsync(text)).Id);
        }

        var profile = await customers.GetProfileAsync(id);
        Assert.Equal(("C0001", "Ayesha Khan", "M0001", 1_500m, true), (profile.Code, profile.Details.Name, profile.Details.MembershipNumber, profile.Balance, profile.HasOpeningBalance));
        Assert.Equal((18_500m, Today), (profile.AvailableCredit, profile.MemberSince));
        Assert.Equal(1_500m, await AccountAsync(host, SystemAccounts.Customers));

        // The same phone number in another form is the same customer; so is a membership number.
        await Assert.ThrowsAsync<AppValidationException>(() => customers.SaveAsync(new SaveCustomerRequest(null, "Someone Else", "+923001234567")));
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.AddCustomerAsync(new NewCustomerRequest("Someone Else", "00923001234567")));
        await Assert.ThrowsAsync<AppValidationException>(() => customers.SaveAsync(new SaveCustomerRequest(null, "Someone Else", null, IsMember: true, MembershipNumber: "m0001")));
        foreach (var wrong in new SaveCustomerRequest[]
                 {
                     new(null, " ", null), new(null, "A", "123"), new(null, "A", null, WhatsAppNumber: "0300123"), new(null, "A", null, Email: "not an address"),
                     new(null, "A", null, CreditLimit: -1m),
                 })
        {
            await Assert.ThrowsAsync<AppValidationException>(() => customers.SaveAsync(wrong));
        }

        // Nothing was half saved, and changes keep what was not touched.
        Assert.Single(await customers.GetListAsync());
        await customers.SaveAsync(profile.Details with { Name = "Ayesha Bibi", Category = CustomerCategory.Regular });
        Assert.Equal(("Ayesha Bibi", "M0001", true), await ShortAsync());
        await Assert.ThrowsAsync<AppValidationException>(() => customers.SaveAsync(profile.Details with { OpeningBalance = 5m }));

        await customers.SetActiveAsync(id, false);
        Assert.Empty(await till.Sales.SearchCustomersAsync("ayesha"));
        Assert.Empty(await customers.GetListAsync());
        Assert.Single(await customers.GetListAsync(null, CustomerFilter.SwitchedOff));
        await using var db = host.CreateDbContext();
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.CustomerCreated));
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.CustomerUpdated));

        async Task<(string?, string?, bool)> ShortAsync()
        {
            var now = (await customers.GetProfileAsync(id)).Details;
            return (now.Name, now.MembershipNumber, now.AllowsMessages);
        }
    }

    [Fact]
    public async Task The_profile_shows_purchases_returns_and_what_the_customer_likes()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var ayesha = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Ayesha Khan", null, 20_000m));
        var first = await BuyAsync(till, ayesha.Id, 3);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-37", 1)) with
        {
            CustomerId = ayesha.Id,
            Payments = [Pay(till, SystemPaymentMethods.Cash, 1_000m), Pay(till, SystemPaymentMethods.CustomerCredit, 3_500m)], // partial payment
        });
        await ReturnAsync(till, first.SaleId, 1);

        var profile = await host.Get<CustomerService>().GetProfileAsync(ayesha.Id);
        Assert.Equal((2, 18_000m, 4_500m, 13_500m, 3_500m), (profile.PurchaseCount, profile.Bought, profile.Returned, profile.NetSpent, profile.Balance));
        Assert.Equal(["DH-000002", "DH-000001"], profile.Purchases.Select(p => p.Number));
        Assert.Equal((3_500m, "1056 Black / 37"), (profile.Purchases[0].OnCredit, profile.Purchases[0].Items));
        Assert.Equal("1056 Black / 36 × 3", profile.Purchases[1].Items);
        Assert.Equal((1, 4_500m, "DH-000001"), (Assert.Single(profile.Returns).Pieces, profile.Returns[0].Value, profile.Returns[0].SaleNumber));
        Assert.Equal(("1056", 3, "36, 37"), (Assert.Single(profile.Favourites).ArticleNumber, profile.Favourites[0].Pieces, profile.Favourites[0].Sizes));
        Assert.Equal("36", profile.UsualSize);
        Assert.Equal(ayesha.Id, Assert.Single(await host.Get<CustomerService>().GetListAsync(null, CustomerFilter.Owing)).Id);
        Assert.Empty(await host.Get<CustomerService>().GetListAsync(null, CustomerFilter.OverLimit));

        // The reports tell the same.
        var reports = host.Get<CustomerReportService>();
        var ledger = await reports.RunAsync(CustomerReportKind.Ledger, MonthStart, Today, ayesha.Id);
        Assert.Equal(3_500m, ledger.Totals![^1]);
        Assert.Equal(3_500m, (await reports.RunAsync(CustomerReportKind.Outstanding, Today, Today)).Totals![7]);
        var purchases = await reports.RunAsync(CustomerReportKind.Purchases, MonthStart, Today);
        Assert.Equal((18_000m, 4_500m, 13_500m), (purchases.Totals![6], purchases.Totals[7], purchases.Totals[8]));
        await Assert.ThrowsAsync<AppValidationException>(() => reports.RunAsync(CustomerReportKind.Ledger, MonthStart, Today));
        using var file = new MemoryStream();
        await reports.ExportAsync(CustomerReportKind.Ledger, MonthStart, Today, ayesha.Id, file);
        Assert.True(file.Length > 1_000);
    }

    // ------------------------------------------------------------------ points

    [Fact]
    public async Task Nothing_changes_at_the_till_until_the_owner_switches_points_on()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        Assert.DoesNotContain(till.Info.PaymentMethods, m => m.Kind == PaymentKind.LoyaltyPoints);
        var member = await MemberAsync(till);
        await BuyAsync(till, member.Id);
        Assert.Equal(0, await PointsAsync(host, member.Id));

        Guid method;
        await using (var db = host.CreateDbContext())
        {
            method = (await db.PaymentMethods.SingleAsync(m => m.Kind == PaymentKind.LoyaltyPoints)).Id;
        }

        var ex = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            CustomerId = member.Id,
            Payments = [new SalePaymentInput(method, Retail)],
        }));
        Assert.Contains("switched off", ex.Message, StringComparison.Ordinal);
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Points_are_earned_by_members_and_pay_for_later_purchases_once()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        var other = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Not A Member", null));
        await BuyAsync(till, other.Id);
        await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.Cash, Retail)] });
        Assert.Equal(0, await PointsAsync(host, other.Id));

        var first = Bill(Line(till, "1056-BLK-36", 2)) with { CustomerId = member.Id, Payments = [Pay(till, SystemPaymentMethods.Cash, 9_000m)] };
        await till.Sales.CompleteAsync(first);
        Assert.True((await till.Sales.CompleteAsync(first)).AlreadyRecorded); // pressed twice: one sale, one set of points
        Assert.Equal(90, await PointsAsync(host, member.Id));
        Assert.Equal((-180m, 180m), (await AccountAsync(host, SystemAccounts.LoyaltyPoints), await AccountAsync(host, SystemAccounts.LoyaltyCost)));
        Assert.Equal(90, Assert.Single(await till.Sales.SearchCustomersAsync("ayesha")).Points);

        // The rules of using them: enough points, whole points, the minimum, one line, and a customer.
        async Task RefusedAsync(string expected, Guid? customer, params decimal[] amounts)
        {
            var ex = await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
            {
                CustomerId = customer,
                Payments = [.. amounts.Select(a => Pay(till, SystemPaymentMethods.LoyaltyPoints, a)), Pay(till, SystemPaymentMethods.Cash, Retail - amounts.Sum())],
            }));
            Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        }

        await RefusedAsync("has only 90 points, worth Rs 180", member.Id, 182m);
        await RefusedAsync("whole number of points", member.Id, 101m);
        await RefusedAsync("At least 10 points", member.Id, 18m);
        await RefusedAsync("used once on a bill", member.Id, 50m, 50m);
        await RefusedAsync("Choose the customer", null, 100m);
        await RefusedAsync("has only 0 points", other.Id, 100m);
        Assert.Equal(90, await PointsAsync(host, member.Id));

        // Rs 100 with 50 points; only the Rs 4,400 paid in cash earns new ones.
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        var second = await BuyAsync(till, member.Id, points: 100m);
        Assert.Equal(90 - 50 + 44, await PointsAsync(host, member.Id));
        var receipt = await till.Sales.GetReceiptAsync(second.SaleId, again: false);
        Assert.Equal((50, 44, 84), (receipt.PointsUsed, receipt.PointsEarned, receipt.PointsBalance));
        Assert.Contains(receipt.Payments, p => p is { Method: SystemPaymentMethods.LoyaltyPoints, Amount: 100m });
        Assert.Equal(-84m * 2, await AccountAsync(host, SystemAccounts.LoyaltyPoints));

        var history = await host.Get<LoyaltyService>().GetHistoryAsync(member.Id);
        Assert.Equal([(LoyaltyTransactionType.Earned, 84), (LoyaltyTransactionType.Redeemed, 40), (LoyaltyTransactionType.Earned, 90)], history.Select(h => (h.Type, h.BalanceAfter)));
        Assert.Equal("DH-000004", history[0].Document);
        await BooksAgreeAsync(host);

        // The ledger of points can never be changed.
        await using var db = host.CreateDbContext();
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"LoyaltyTransactions\" SET \"Points\" = 1000"));
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"LoyaltyTransactions\""));
    }

    [Fact]
    public async Task Two_tills_cannot_use_the_same_points()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        await BuyAsync(till, member.Id, 2); // 90 points

        var sales = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                await BuyAsync(till, member.Id, points: 180m);
                return true;
            }
            catch (Exception ex) when (ex is AppValidationException or DbUpdateException or Microsoft.Data.Sqlite.SqliteException)
            {
                return false;
            }
        }));

        Assert.Single(sales, s => s);
        Assert.Equal(43, await PointsAsync(host, member.Id)); // 90 used, Rs 4,320 in cash earned 43
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Returned_items_take_their_points_back_and_return_the_points_that_paid_for_them()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        await host.Get<LoyaltyService>().AdjustAsync(member.Id, 450, "Old paper card", Guid.CreateVersion7());

        // Two pairs for Rs 9,000: 450 points (Rs 900) and Rs 8,100 in cash, which earns 81 points.
        var sale = await BuyAsync(till, member.Id, 2, points: 900m);
        Assert.Equal(81, await PointsAsync(host, member.Id));

        // One pair back: half of the points back, half of the earned ones taken, the rest in cash.
        var one = await ReturnAsync(till, sale.SaleId, 1);
        Assert.Equal((225, 450m, 40, 4_050m), (one.Result.PointsBack, one.Result.PointsBackValue, one.Result.PointsTakenBack, one.Result.RefundPaid));
        Assert.Equal((225, 450m, 40, 81 + 225 - 40), (one.Receipt.PointsBack, one.Receipt.PointsBackValue, one.Receipt.PointsTakenBack, one.Receipt.PointsBalance));
        var two = await ReturnAsync(till, sale.SaleId, 1);
        Assert.Equal((225, 41, 4_050m), (two.Result.PointsBack, two.Result.PointsTakenBack, two.Result.RefundPaid));
        Assert.Equal(450, await PointsAsync(host, member.Id)); // as before the purchase
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.CashInShop));
        Assert.Equal((-900m, 900m), (await AccountAsync(host, SystemAccounts.LoyaltyPoints), await AccountAsync(host, SystemAccounts.LoyaltyCost)));
        await BooksAgreeAsync(host);
        await using var db = host.CreateDbContext();
        Assert.Equal(0, (await db.Customers.SingleAsync()).PointsEarned);
    }

    [Fact]
    public async Task A_purchase_paid_only_with_points_gives_back_only_points()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        await host.Get<LoyaltyService>().AdjustAsync(member.Id, 2_250, "Prize", Guid.CreateVersion7());
        var sale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            CustomerId = member.Id,
            Payments = [Pay(till, SystemPaymentMethods.LoyaltyPoints, Retail)],
        });
        Assert.Equal(0, await PointsAsync(host, member.Id));

        // A point is worth less now: the same number of points comes back.
        await host.Get<LoyaltyService>().SaveSettingsAsync(Rules with { PointValue = 1m });
        var back = await ReturnAsync(till, sale.SaleId, 1, method: null);
        Assert.Equal((2_250, Retail, 0m, null), (back.Result.PointsBack, back.Result.PointsBackValue, back.Result.RefundPaid, back.Result.RefundMethod));
        Assert.Equal(2_250, await PointsAsync(host, member.Id));
        Assert.Equal(-2_250m, await AccountAsync(host, SystemAccounts.LoyaltyPoints));
        Assert.Equal("Loyalty points", Assert.Single((await host.Get<ReturnService>().GetReturnsAsync(new ReturnQuery())).Returns).How);
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Points_never_turn_into_cash_through_an_exchange()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        await host.Get<LoyaltyService>().AdjustAsync(member.Id, 1_000, "Prize", Guid.CreateVersion7());
        var sale = await BuyAsync(till, member.Id, points: 2_000m); // and Rs 2,500 in cash: 25 points
        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(sale.SaleId)).Lines.Single().SaleLineId;
        var exchange = await returns.ExchangeAsync(new ExchangeRequest(Guid.CreateVersion7(), sale.SaleId, [new(line, 1, ReturnCondition.Resellable, "Size does not fit")],
            Bill(Line(till, "1056-BLK-37", 1)), null, null, null));
        Assert.Equal((0, 25), (exchange.PointsBack, exchange.PointsTakenBack));
        Assert.Equal(45, await PointsAsync(host, member.Id)); // the new items earn on their full price

        var found = await returns.GetSaleAsync(exchange.NewSaleId!.Value);
        Assert.Equal(2_500m, found.MoneyRefundable);
        await Assert.ThrowsAsync<AppValidationException>(() => ReturnAsync(till, exchange.NewSaleId.Value, 1));
        await ReturnAsync(till, exchange.NewSaleId.Value, 1, SystemPaymentMethods.CustomerCredit);
        Assert.Equal(0, await PointsAsync(host, member.Id));
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Spent_points_of_returned_items_are_owed_and_settled_by_the_next_purchase()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        var first = await BuyAsync(till, member.Id, 2); // 90 points
        await BuyAsync(till, member.Id, points: 180m); // all used, 43 earned
        await ReturnAsync(till, first.SaleId, 2);
        Assert.Equal(43 - 90, await PointsAsync(host, member.Id));
        Assert.Equal(0, Assert.Single(await till.Sales.SearchCustomersAsync("ayesha")).Points);
        await BooksAgreeAsync(host);
        await BuyAsync(till, member.Id, 2);
        Assert.Equal(43, await PointsAsync(host, member.Id));
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Points_expire_after_their_last_day_oldest_first_and_only_once()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host, Rules with { ExpiryMonths = 1 });
        var loyalty = host.Get<LoyaltyService>();
        var member = await MemberAsync(till);
        var first = await BuyAsync(till, member.Id, 2); // 90 points until 13 January
        host.Clock.Advance(TimeSpan.FromDays(10));
        await BuyAsync(till, member.Id, points: 60m); // 30 of them used; 44 more until 23 January
        Assert.Equal(104, await PointsAsync(host, member.Id));
        Assert.Equal(60, (await loyalty.GetOverviewAsync()).ExpiringSoon);

        host.Clock.Advance(TimeSpan.FromDays(21)); // 13 January: the last day
        Assert.Equal((0, 0), await loyalty.ExpireDueAsync());
        host.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(44, Assert.Single(await till.Sales.SearchCustomersAsync("ayesha")).Points); // already, before anything is posted
        var overview = await loyalty.GetOverviewAsync();
        Assert.Equal((104, 60), (overview.Points, overview.PointsToExpire));

        // The next start of the application takes them off, once.
        await host.Get<Application.Abstractions.IDatabaseInitializer>().InitializeAsync();
        await host.Get<Application.Abstractions.IDatabaseInitializer>().InitializeAsync();
        Assert.Equal(44, await PointsAsync(host, member.Id));
        Assert.Equal(-88m, await AccountAsync(host, SystemAccounts.LoyaltyPoints));

        // Expired points are not taken a second time when the items come back.
        Assert.Equal(0, (await ReturnAsync(till, first.SaleId, 1)).Result.PointsTakenBack);
        Assert.Equal(44, await PointsAsync(host, member.Id));
        var row = (await loyalty.GetHistoryAsync(member.Id))[0];
        Assert.Equal((LoyaltyTransactionType.Expired, -60), (row.Type, row.Points));
        await BooksAgreeAsync(host);

        // Expired points are refused even before they are taken off, and a purchase takes them off first.
        host.Clock.Advance(TimeSpan.FromDays(30));
        await Assert.ThrowsAsync<AppValidationException>(() => BuyAsync(till, member.Id, points: 60m));
        await BuyAsync(till, member.Id);
        Assert.Equal(45, await PointsAsync(host, member.Id));
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Changing_what_a_point_is_worth_posts_the_difference()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        await BuyAsync(till, member.Id, 2); // 90 points × Rs 2
        var loyalty = host.Get<LoyaltyService>();
        await loyalty.SaveSettingsAsync(Rules with { PointValue = 2.5m });
        Assert.Equal((-225m, 225m), (await AccountAsync(host, SystemAccounts.LoyaltyPoints), await AccountAsync(host, SystemAccounts.LoyaltyCost)));
        await loyalty.SaveSettingsAsync(Rules with { PointValue = 0.5m, PointsEnabled = false });
        Assert.Equal((-45m, 45m), (await AccountAsync(host, SystemAccounts.LoyaltyPoints), await AccountAsync(host, SystemAccounts.LoyaltyCost)));
        await BooksAgreeAsync(host);

        foreach (var wrong in new[]
                 {
                     Rules with { RupeesPerPoint = 0m }, Rules with { PointValue = 0m }, Rules with { PointValue = 0.001m }, Rules with { PointValue = 100m },
                     Rules with { MinimumRedeem = 0 }, Rules with { ExpiryMonths = 0 }, Rules with { VipDiscountPercent = 101m },
                 })
        {
            await Assert.ThrowsAsync<AppValidationException>(() => loyalty.SaveSettingsAsync(wrong));
        }
    }

    [Fact]
    public async Task Points_corrected_by_hand_need_a_reason_and_are_recorded_once()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var loyalty = host.Get<LoyaltyService>();
        var member = await MemberAsync(till);
        var key = Guid.CreateVersion7();
        Assert.Equal(100, await loyalty.AdjustAsync(member.Id, 100, "Old paper card", key));
        Assert.Equal(100, await loyalty.AdjustAsync(member.Id, 100, "Old paper card", key));
        await Assert.ThrowsAsync<AppValidationException>(() => loyalty.AdjustAsync(member.Id, 5, " ", Guid.CreateVersion7()));
        await Assert.ThrowsAsync<AppValidationException>(() => loyalty.AdjustAsync(member.Id, 0, "x", Guid.CreateVersion7()));
        await Assert.ThrowsAsync<AppValidationException>(() => loyalty.AdjustAsync(member.Id, -101, "Too many", Guid.CreateVersion7()));
        Assert.Equal(70, await loyalty.AdjustAsync(member.Id, -30, "Counted twice", Guid.CreateVersion7()));
        var other = await till.Sales.AddCustomerAsync(new NewCustomerRequest("Not A Member", null));
        await Assert.ThrowsAsync<AppValidationException>(() => loyalty.AdjustAsync(other.Id, 5, "Gift", Guid.CreateVersion7()));
        Assert.Equal(70, await PointsAsync(host, member.Id));
        await BooksAgreeAsync(host);
    }

    // ------------------------------------------------------------------ levels and discounts

    [Fact]
    public async Task Levels_are_reached_by_buying_and_give_their_discount_and_extra_points()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var loyalty = host.Get<LoyaltyService>();
        await loyalty.SaveLevelAsync(new SaveLevelRequest(null, "Silver", 0, 0m, 1m));
        await loyalty.SaveLevelAsync(new SaveLevelRequest(null, "Gold", 80, 10m, 2m));
        await Assert.ThrowsAsync<AppValidationException>(() => loyalty.SaveLevelAsync(new SaveLevelRequest(null, "gold", 500, 10m, 2m)));
        await Assert.ThrowsAsync<AppValidationException>(() => loyalty.SaveLevelAsync(new SaveLevelRequest(null, "Platinum", 80, 10m, 2m)));
        await Assert.ThrowsAsync<AppValidationException>(() => loyalty.SaveLevelAsync(new SaveLevelRequest(null, "Platinum", 500, 101m, 2m)));

        var member = await MemberAsync(till);
        Assert.Equal(("Silver", 0m), (member.Benefit.Level, member.Benefit.DiscountPercent));
        await loyalty.AdjustAsync(member.Id, 1_000, "Points given by hand do not raise the level", Guid.CreateVersion7());
        Assert.Equal("Silver", Assert.Single(await till.Sales.SearchCustomersAsync("ayesha")).Benefit.Level);
        Assert.Equal("80 points more to reach Gold", (await host.Get<CustomerService>().GetProfileAsync(member.Id)).NextLevel);
        await BuyAsync(till, member.Id, 2); // 90 earned

        var gold = Assert.Single(await till.Sales.SearchCustomersAsync("ayesha"));
        Assert.Equal(("Gold", 10m, "Gold 10%", 450m), (gold.Benefit.Level, gold.Benefit.DiscountPercent, gold.Benefit.DiscountName, LoyaltyMath.Discount(Retail, gold.Benefit.DiscountPercent)));
        Assert.Equal(1, (await loyalty.GetLevelsAsync()).Single(l => l.Name == "Gold").Members);

        // A cashier gives Rs 100 off; 10% comes off the rest by itself and needs no manager.
        await SignInAsCashierAsync(host);
        await OpenShiftIfNeededAsync(host);
        var sale = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            CustomerId = member.Id,
            BillDiscount = 0m,
            Payments = [Pay(till, SystemPaymentMethods.Cash, 4_050m)],
        });
        var receipt = await till.Sales.GetReceiptAsync(sale.SaleId, again: false);
        Assert.Equal((4_050m, 450m, "Gold 10%", 450m, 81), (receipt.Total, receipt.MembershipDiscount, receipt.MembershipName, receipt.BillDiscount, receipt.PointsEarned));

        // Wholesale prices are already reduced.
        var wholesale = await till.Sales.GetArticleAsync(till.Shop.Heel);
        var price = wholesale.Variants.Single(v => v.Sku == "1056-BLK-36").WholesalePrice;
        var bulk = await till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1, price)) with
        {
            CustomerId = member.Id,
            PriceLevel = SalePriceLevel.Wholesale,
            Payments = [Pay(till, SystemPaymentMethods.Cash, price)],
        });
        Assert.Equal(0m, (await till.Sales.GetReceiptAsync(bulk.SaleId, again: false)).MembershipDiscount);
        await SignInAsOwnerAsync(host);
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task Vip_customers_get_the_better_of_both_discounts_and_returns_give_back_what_was_paid()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host, Rules with { VipDiscountPercent = 20m });
        await host.Get<LoyaltyService>().SaveLevelAsync(new SaveLevelRequest(null, "Member", 0, 5m, 1m));
        var customers = host.Get<CustomerService>();
        var vip = await customers.SaveAsync(new SaveCustomerRequest(null, "Very Important", null, IsMember: true, Category: CustomerCategory.Vip));
        Assert.Equal(("Member", "VIP 20%"), ((await customers.GetProfileAsync(vip)).Benefit.Level, (await customers.GetProfileAsync(vip)).Benefit.DiscountName));
        var sale = await BuyAsync(till, vip, 2, total: 3_600m);
        Assert.Equal(7_200m, sale.Total);
        var back = await ReturnAsync(till, sale.SaleId, 1);
        Assert.Equal((3_600m, 36), (back.Result.RefundPaid, back.Result.PointsTakenBack));
        await BooksAgreeAsync(host);

        // A bill put aside shows the discounted total.
        await till.Sales.HoldAsync(new HoldRequest([new HeldLine(till.Variant("1056-BLK-36"), 1, Retail, 0m)], 0m, vip, SalePriceLevel.Retail, null));
        var held = Assert.Single(await till.Sales.GetHeldAsync());
        Assert.Equal(3_600m, held.Total);
        Assert.Equal("VIP 20%", (await till.Sales.ResumeAsync(held.Id)).Customer!.Benefit.DiscountName);
    }

    // ------------------------------------------------------------------ messages

    [Fact]
    public async Task Reminders_need_a_debt_and_the_customers_consent_and_nothing_is_sent()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var customers = host.Get<CustomerService>();
        var id = await customers.SaveAsync(new SaveCustomerRequest(null, "Bilal Ahmed", "0333-4445556", CreditLimit: 10_000m, OpeningBalance: 2_500m));
        Assert.Contains("not agreed", (await Assert.ThrowsAsync<AppValidationException>(() => customers.PrepareReminderAsync(id))).Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() => customers.RecordReminderAsync(id));

        await customers.SaveAsync((await customers.GetProfileAsync(id)).Details with { AllowsMessages = true });
        var message = await customers.PrepareReminderAsync(id);
        Assert.Equal("923334445556", message.Number);
        Assert.Contains("Rs 2,500", message.Text, StringComparison.Ordinal);
        Assert.Null((await customers.GetProfileAsync(id)).LastReminderAtUtc); // only looking at it records nothing
        await customers.RecordReminderAsync(id);
        Assert.Equal(host.Clock.Now.UtcDateTime, (await customers.GetProfileAsync(id)).LastReminderAtUtc);

        await host.Get<CustomerAccountService>().ReceivePaymentAsync(new CustomerPaymentRequest(Guid.CreateVersion7(), id, till.Method(SystemPaymentMethods.Cash), 2_500m, Today, null));
        Assert.Contains("owes nothing", (await Assert.ThrowsAsync<AppValidationException>(() => customers.PrepareReminderAsync(id))).Message, StringComparison.Ordinal);
        Assert.Empty(host.Mail.Sent);
    }

    [Fact]
    public async Task A_receipt_is_shared_only_when_the_customer_wants_it_and_never_claimed_as_delivered()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var id = await host.Get<CustomerService>().SaveAsync(new SaveCustomerRequest(null, "Ayesha Khan", "0300-1234567", Email: "ayesha@example.com"));
        var sale = await BuyAsync(till, id);
        var sharing = host.Get<ReceiptSharingService>();
        var share = await sharing.PrepareAsync(sale.SaleId);
        Assert.Equal(("923001234567", "ayesha@example.com", false, "Receipt DH-000001.pdf", false), (share.Number, share.Email, share.CustomerAgreed, share.FileName, share.EmailReady));

        await Assert.ThrowsAsync<AppValidationException>(() => sharing.OpenWhatsAppAsync(sale.SaleId, share.Number, share.Text, customerAsked: false));
        await Assert.ThrowsAsync<AppValidationException>(() => sharing.OpenWhatsAppAsync(sale.SaleId, "12345", share.Text, customerAsked: true));
        var link = await sharing.OpenWhatsAppAsync(sale.SaleId, "0300 1234567", "Salam & thanks", customerAsked: true);
        Assert.Equal("https://wa.me/923001234567?text=Salam%20%26%20thanks", link.AbsoluteUri);

        // E-mail: only with a mail account, and only when somebody presses Send.
        byte[] pdf = [1, 2, 3];
        await Assert.ThrowsAsync<AppValidationException>(() => sharing.SendEmailAsync(sale.SaleId, share.Email, share.Text, pdf, customerAsked: true));
        var mail = host.Get<EmailSettingsService>();
        await mail.SaveAsync(new EmailSettings("smtp.example.com", 587, "shop", "shop@example.com", false), "mail-test-value");
        await Assert.ThrowsAsync<AppValidationException>(() => sharing.SendEmailAsync(sale.SaleId, share.Email, share.Text, pdf, customerAsked: false));
        Assert.Empty(host.Mail.Sent);
        await sharing.SendEmailAsync(sale.SaleId, share.Email, share.Text, pdf, customerAsked: true);
        var sent = Assert.Single(host.Mail.Sent);
        Assert.Equal(("smtp.example.com", "mail-test-value", "ayesha@example.com", "Receipt DH-000001.pdf"), (sent.Account.Server, sent.Account.Password, sent.Message.To, sent.Message.AttachmentName));
        host.Mail.Refuse = "The mail server could not be reached.";
        await Assert.ThrowsAsync<AppValidationException>(() => sharing.SendEmailAsync(sale.SaleId, share.Email, share.Text, pdf, customerAsked: true));

        await using var db = host.CreateDbContext();
        var log = await db.AuditLogs.Where(a => a.Action == AuditActions.MessagePrepared || a.Action == AuditActions.EmailSent || a.Action == AuditActions.EmailFailed).OrderBy(a => a.Id)
            .Select(a => new { a.Action, a.Details }).ToListAsync();
        Assert.Equal([AuditActions.MessagePrepared, AuditActions.EmailSent, AuditActions.EmailFailed], log.Select(l => l.Action));
        Assert.DoesNotContain(log, l => l.Details!.Contains("delivered", StringComparison.OrdinalIgnoreCase) || l.Details.Contains("1234567", StringComparison.Ordinal)
            || l.Details.Contains("ayesha@", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_mail_password_is_encrypted_never_shown_and_never_sent_to_another_server()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var mail = host.Get<EmailSettingsService>();
        var settings = new EmailSettings("smtp.example.com", 587, "shop", "shop@example.com", false);
        await Assert.ThrowsAsync<AppValidationException>(() => mail.SaveAsync(settings, null));
        await Assert.ThrowsAsync<AppValidationException>(() => mail.SaveAsync(settings with { Port = 465 }, "mail-test-value"));
        await Assert.ThrowsAsync<AppValidationException>(() => mail.SaveAsync(settings with { Server = "https://smtp.example.com/" }, "mail-test-value"));
        await mail.SaveAsync(settings, "mail-test-value");
        Assert.True((await mail.GetAsync()).HasPassword);
        await mail.SaveAsync(settings with { From = "receipts@example.com" }, null); // kept
        await Assert.ThrowsAsync<AppValidationException>(() => mail.SaveAsync(settings with { Server = "smtp.other.example" }, null));

        await using (var db = host.CreateDbContext())
        {
            var secret = (await db.AppSettings.SingleAsync(s => s.Key == AppSettingKeys.EmailSecret)).Value;
            Assert.DoesNotContain("mail-test", secret, StringComparison.Ordinal);
            Assert.Equal("mail-test-value", new Infrastructure.Security.WindowsSecretProtector().Unprotect(secret));
            Assert.Null(new Infrastructure.Security.WindowsSecretProtector().Unprotect("AAAA"));
            Assert.DoesNotContain(await db.AuditLogs.Select(a => a.Details).ToListAsync(), d => d?.Contains("mail-test", StringComparison.Ordinal) == true);
        }

        await mail.SaveAsync(EmailSettings.None, null);
        Assert.Equal((false, false), ((await mail.GetAsync()).IsConfigured, (await mail.GetAsync()).HasPassword));
    }

    // ------------------------------------------------------------------ gift cards, reports, access

    [Fact]
    public async Task A_gift_card_is_used_in_parts_and_remembers_every_one()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var cards = host.Get<GiftCardService>();
        var card = await cards.SellAsync(new SellGiftCardRequest(Guid.CreateVersion7(), null, 6_000m, till.Method(SystemPaymentMethods.Cash), null, Today, null));

        // Just after midnight in Quetta it is still the day before in UTC: the card is used until its last local day.
        var bill = Bill(Line(till, "1056-BLK-36", 1)) with { Payments = [Pay(till, SystemPaymentMethods.GiftCard, Retail, giftCard: card.CardNumber)] };
        await till.Sales.CompleteAsync(bill);
        Assert.True((await till.Sales.CompleteAsync(bill)).AlreadyRecorded);
        var history = await cards.GetHistoryAsync(card.CardId);
        Assert.Equal([("Used for a purchase", -4_500m, 1_500m, "DH-000001"), ("Sold", 6_000m, 6_000m, null)], history.Select(h => (h.What, h.Change, h.BalanceAfter, h.Sale)));

        host.Clock.Advance(TimeSpan.FromHours(14.5)); // 00:30 on 14 December in Pakistan, 19:30 on 13 December UTC
        await Assert.ThrowsAsync<AppValidationException>(() => till.Sales.CompleteAsync(Bill(Line(till, "1056-BLK-36", 1)) with
        {
            Payments = [Pay(till, SystemPaymentMethods.GiftCard, 1_500m, giftCard: card.CardNumber), Pay(till, SystemPaymentMethods.Cash, 3_000m)],
        }));
        await BooksAgreeAsync(host);
    }

    [Fact]
    public async Task The_loyalty_reports_add_up()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        var sale = await BuyAsync(till, member.Id, 2);
        await BuyAsync(till, member.Id, points: 100m);
        await ReturnAsync(till, sale.SaleId, 1);
        var reports = host.Get<CustomerReportService>();
        var summary = await reports.RunAsync(CustomerReportKind.LoyaltySummary, MonthStart, Today);
        var left = await PointsAsync(host, member.Id);
        Assert.Equal([0, 90 + 44, -45, -50, 0, 0, left, left * 2m], Assert.Single(summary.Rows)[3..]);
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 0m], Assert.Single((await reports.RunAsync(CustomerReportKind.LoyaltySummary, MonthStart, Today.AddDays(-1))).Rows)[3..]);
        var rows = await reports.RunAsync(CustomerReportKind.LoyaltyTransactions, MonthStart, Today, member.Id);
        Assert.Equal((4, left), (rows.Rows.Count, rows.Totals![4]));
    }

    [Fact]
    public async Task Cashiers_register_customers_at_the_till_but_do_not_open_profiles_or_change_rules()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await LoyalTillAsync(host);
        var member = await MemberAsync(till);
        await host.CreateAndSignInAsync("auditor", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Auditor));
        var (customers, loyalty) = (host.Get<CustomerService>(), host.Get<LoyaltyService>());
        Assert.NotEmpty(await customers.GetListAsync()); // may look, not change
        await Assert.ThrowsAsync<PermissionDeniedException>(() => customers.SaveAsync(new SaveCustomerRequest(null, "X", null)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => customers.PrepareReminderAsync(member.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<EmailSettingsService>().SaveAsync(EmailSettings.None, null));

        await SignInAsOwnerAsync(host);
        await host.CreateAndSignInAsync("manager", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Manager));
        await customers.SaveAsync(new SaveCustomerRequest(null, "New", null));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => loyalty.SaveSettingsAsync(Rules));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => loyalty.SaveLevelAsync(new SaveLevelRequest(null, "Gold", 5, 5m, 1m)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => loyalty.AdjustAsync(member.Id, 5, "x", Guid.CreateVersion7()));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => loyalty.ExpireDueAsync());

        await SignInAsOwnerAsync(host);
        await SignInAsCashierAsync(host);
        Assert.NotNull((await MemberAsync(till, "Walk Up", "0345-0000001")).MembershipNumber);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => till.Sales.AddCustomerAsync(new NewCustomerRequest("Credit", null, 100m)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => customers.GetListAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => customers.GetProfileAsync(member.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => loyalty.GetHistoryAsync(member.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<CustomerReportService>().RunAsync(CustomerReportKind.Outstanding, Today, Today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<CustomerAccountService>().GetStatementAsync(member.Id, MonthStart, Today));
    }

    private static async Task OpenShiftIfNeededAsync(TestHost host)
    {
        if ((await host.Get<ShiftService>().GetDeskAsync()).Shift is null)
        {
            await OpenShiftAsync(host);
        }
    }
}

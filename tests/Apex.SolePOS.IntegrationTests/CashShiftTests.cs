using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using static Apex.SolePOS.IntegrationTests.SalesTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Cashier shifts and manual cash handling end to end: opening with counted cash, sales and refunds going into the
/// expected cash, cash in and out with approvals and journals, closing with a shortage, hand-over, permissions and the
/// cash reports. No cash drawer hardware is involved anywhere.
/// </summary>
public sealed class CashShiftTests
{
    private const string Cash = SystemPaymentMethods.Cash;
    private const string Owner = "Shop Owner (admin)";

    private static Task<SaleResult> SellAsync(Till till, string sku, params SalePaymentInput[] payments) =>
        till.Sales.CompleteAsync(Bill(Line(till, sku, 1)) with { Payments = payments });

    private static async Task<ReturnResult> RefundInCashAsync(TestHost host, Till till, Guid saleId)
    {
        var returns = host.Get<ReturnService>();
        var line = (await returns.GetSaleAsync(saleId)).Lines[0].SaleLineId;
        return await returns.ReturnAsync(new ReturnRequest(Guid.CreateVersion7(), saleId, [new ReturnLineInput(line, 1, ReturnCondition.Resellable, "Size")],
            till.Method(Cash), null, null, null));
    }

    private static CashMovementRequest Movement(CashMovementType type, decimal amount, string? reason = null, string? reference = null) =>
        new(Guid.CreateVersion7(), type, amount, reason, reference);

    private static async Task<int> CashJournalsAsync(TestHost host)
    {
        await using var db = host.CreateDbContext();
        return await db.JournalEntries.CountAsync(j => j.SourceDocumentType == DocumentType.CashierShift);
    }

    [Fact]
    public async Task A_shift_opens_with_counted_cash_and_its_sales_and_refunds_make_the_expected_cash()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host, openShift: false);
        var shifts = host.Get<ShiftService>();

        var desk = await shifts.GetDeskAsync();
        Assert.Equal(("Counter 1", true, true, (decimal?)null), (desk.CounterName, desk.CanOpenShift, desk.Policy.ShiftRequired, desk.SuggestedOpening));
        Assert.Null(desk.Shift);
        Assert.Equal([5000m, 1000m, 500m, 100m, 50m, 20m, 10m], desk.Policy.Denominations);
        Assert.True(till.Info.ShiftRequired);
        Assert.Null(till.Info.ShiftNumber);

        // Without an open shift the till does not sell.
        var error = await Assert.ThrowsAsync<AppValidationException>(() => SellAsync(till, "1056-BLK-36", Pay(till, Cash, 4_500m)));
        Assert.Contains("Open a shift", error.Message, StringComparison.Ordinal);

        // 5 × 1,000 + 4 × 500 + 10 × 100 + 250 in coins.
        var opened = await shifts.OpenShiftAsync(new OpenShiftRequest(new CashCountInput([new(1000m, 5), new(500m, 4), new(100m, 10), new(50m, 0)], 250m)));
        Assert.Equal(("SH-000001", 8_250m, ShiftStatus.Open, "Shop Owner"), (opened.Number, opened.Totals.Opening, opened.Status, opened.Cashier));
        Assert.Null(opened.OpeningDifference);
        Assert.Equal(opened.Id, (await shifts.OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(8_250m)))).Id);
        Assert.Equal("SH-000001", (await till.Sales.GetTillAsync()).ShiftNumber);

        var cashSale = await SellAsync(till, "1056-BLK-36", Pay(till, Cash, 5_000m));
        Assert.Equal(500m, cashSale.Change);
        await SellAsync(till, "1056-BLK-37", Pay(till, SystemPaymentMethods.DebitCard, 4_500m));
        await SellAsync(till, "1056-BLK-36", Pay(till, Cash, 2_000m), Pay(till, SystemPaymentMethods.Easypaisa, 2_500m, "TX-881"));
        await RefundInCashAsync(host, till, cashSale.SaleId);

        var report = (await shifts.GetDeskAsync()).Shift!;
        var totals = report.Shift.Totals;
        Assert.Equal((8_250m, 6_500m, 4_500m, 10_250m), (totals.Opening, totals.CashSales, totals.CashRefunds, totals.Expected));
        Assert.Equal((3, 3, 13_500m, 1, 4_500m), (report.Sales, report.Pieces, report.SalesTotal, report.Returns, report.ReturnsValue));
        Assert.Equal(
            [("Cash", 2, 6_500m, 4_500m), ("Debit card", 1, 4_500m, 0m), ("Easypaisa", 1, 2_500m, 0m)],
            report.Payments.Select(p => (p.Method, p.Payments, p.Received, p.Refunded)));
        var count = Assert.IsType<CashCountView>(report.OpeningCount);
        Assert.Equal([(1000m, 5), (500m, 4), (100m, 10)], count.Notes.Select(n => (n.Denomination, n.Quantity)));
        Assert.Equal((250m, 8_250m), (count.OtherAmount, count.Total));

        await using var db = host.CreateDbContext();
        Assert.True(await db.Sales.AllAsync(s => s.CashierShiftId == opened.Id));
        Assert.True(await db.SaleReturns.AllAsync(r => r.CashierShiftId == opened.Id));
        Assert.Equal(1, await db.CashCounts.CountAsync());
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"CashCountLines\" SET \"Quantity\" = 9;"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"CashCounts\";"));
    }

    [Fact]
    public async Task The_shop_can_sell_without_shifts_and_sets_its_own_note_values()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host, openShift: false);
        var settings = host.Get<SystemSettingsService>();

        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveCashPolicyAsync(CashPolicy.Default with { Denominations = [1000m, 0m] }));
        await Assert.ThrowsAsync<AppValidationException>(() => settings.SaveCashPolicyAsync(CashPolicy.Default with { DifferenceLimit = -1m }));
        await settings.SaveCashPolicyAsync(new CashPolicy(false, [10m, 5000m, 75m, 1000m, 500m, 100m, 50m, 20m], 100m, 1_000m));

        var policy = await settings.GetCashPolicyAsync();
        Assert.Equal((false, 100m, 1_000m), (policy.ShiftRequired, policy.DifferenceLimit, policy.ExpenseApprovalLimit));
        Assert.Equal([5000m, 1000m, 500m, 100m, 75m, 50m, 20m, 10m], policy.Denominations);
        Assert.False((await till.Sales.GetTillAsync()).ShiftRequired);

        var sale = await SellAsync(till, "1056-BLK-36", Pay(till, Cash, 4_500m));
        await using var db = host.CreateDbContext();
        Assert.Null((await db.Sales.SingleAsync(s => s.Id == sale.SaleId)).CashierShiftId);
        Assert.Contains("selling allowed without a shift", (await db.AuditLogs.OrderBy(a => a.OccurredAtUtc).LastAsync(a => a.Action == "settings.changed")).Details,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cash_in_and_out_posts_one_journal_each_and_needs_a_manager_where_the_rules_say()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        await SignInAsCashierAsync(host);
        var shifts = host.Get<ShiftService>();

        // Every expense needs approval by default (limit 0); a wrong password approves nothing.
        var tea = Movement(CashMovementType.Expense, 300m, "Tea for customers", "Ahmed tea stall");
        var needed = await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => shifts.RecordMovementAsync(tea));
        Assert.Equal(Permissions.SalesApproveCash, needed.Permission);
        await Assert.ThrowsAsync<AppValidationException>(() => shifts.RecordMovementAsync(tea with { Approval = OwnerApproval("Wrong12345") }));
        var paid = await shifts.RecordMovementAsync(tea with { Approval = OwnerApproval() });
        Assert.Equal(("Expense paid", -300m, Owner, "Ahmed tea stall"), (paid.TypeText, paid.DrawerEffect, paid.ApprovedBy, paid.Reference));

        // The same entry sent twice (double click) is recorded once.
        Assert.Equal(paid.Id, (await shifts.RecordMovementAsync(tea with { Approval = OwnerApproval() })).Id);

        // Other cash received needs no approval but must say what it was; an expense too.
        var cartons = await shifts.RecordMovementAsync(Movement(CashMovementType.Receipt, 200m, "Empty cartons sold"));
        await Assert.ThrowsAsync<AppValidationException>(() => shifts.RecordMovementAsync(Movement(CashMovementType.Expense, 100m, "  ") with { Approval = OwnerApproval() }));
        await Assert.ThrowsAsync<AppValidationException>(() => shifts.RecordMovementAsync(Movement(CashMovementType.Receipt, 0m, "Nothing")));

        // Cash put in or taken out, petty cash and bank deposits always need a manager.
        foreach (var type in new[] { CashMovementType.Deposit, CashMovementType.Withdrawal, CashMovementType.PettyCash, CashMovementType.BankDeposit })
        {
            await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => shifts.RecordMovementAsync(Movement(type, 100m)));
        }

        // The drawer should hold 10,000 − 300 + 200 = 9,900: more cannot be taken out.
        var tooMuch = await Assert.ThrowsAsync<AppValidationException>(() =>
            shifts.RecordMovementAsync(Movement(CashMovementType.BankDeposit, 9_901m, reference: "Slip 77") with { Approval = OwnerApproval() }));
        Assert.Contains("Rs 9,900", tooMuch.Message, StringComparison.Ordinal);

        await shifts.RecordMovementAsync(Movement(CashMovementType.Deposit, 1_000m, "Change for the evening") with { Approval = OwnerApproval() });
        await shifts.RecordMovementAsync(Movement(CashMovementType.Withdrawal, 500m) with { Approval = OwnerApproval() });
        await shifts.RecordMovementAsync(Movement(CashMovementType.PettyCash, 400m) with { Approval = OwnerApproval() });
        var bank = await shifts.RecordMovementAsync(Movement(CashMovementType.BankDeposit, 5_000m, reference: "Slip 77") with { Approval = OwnerApproval() });
        Assert.Equal("Taken to the bank", bank.Reason);

        var report = (await shifts.GetDeskAsync()).Shift!;
        var t = report.Shift.Totals;
        Assert.Equal((200m, 1_000m, 300m, 400m, 500m, 5_000m, 5_000m), (t.Receipts, t.Deposits, t.Expenses, t.PettyCash, t.Withdrawals, t.BankDeposits, t.Expected));
        Assert.Equal(6, report.Movements.Count);

        // Each entry posted one journal entry to its own account.
        Assert.Equal(6, await CashJournalsAsync(host));
        Assert.Equal(-5_000m, await AccountAsync(host, SystemAccounts.CashInShop));
        Assert.Equal(300m, await AccountAsync(host, SystemAccounts.CashExpenses));
        Assert.Equal(400m, await AccountAsync(host, SystemAccounts.PettyCash));
        Assert.Equal(5_000m, await AccountAsync(host, SystemAccounts.Bank));
        Assert.Equal(-1_000m, await AccountAsync(host, SystemAccounts.OwnersCapital));
        Assert.Equal(500m, await AccountAsync(host, SystemAccounts.OwnersDrawings));
        Assert.Equal(-200m, await AccountAsync(host, SystemAccounts.OtherIncome));

        // A mistake is corrected by a reversing entry (with approval), once; the first entry stays.
        await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => shifts.ReverseMovementAsync(new(Guid.CreateVersion7(), cartons.Id, "Typed twice")));
        var corrected = await shifts.ReverseMovementAsync(new(Guid.CreateVersion7(), cartons.Id, "Typed twice") { Approval = OwnerApproval() });
        Assert.Equal((true, -200m, "Other cash received (correction)"), (corrected.IsReversal, corrected.DrawerEffect, corrected.TypeText));
        await Assert.ThrowsAsync<AppValidationException>(() => shifts.ReverseMovementAsync(new(Guid.CreateVersion7(), cartons.Id, "Again") { Approval = OwnerApproval() }));
        await Assert.ThrowsAsync<AppValidationException>(() => shifts.ReverseMovementAsync(new(Guid.CreateVersion7(), corrected.Id, "Undo") { Approval = OwnerApproval() }));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.OtherIncome));
        var after = (await shifts.GetDeskAsync()).Shift!;
        Assert.Equal((0m, 4_800m), (after.Shift.Totals.Receipts, after.Shift.Expected));
        Assert.True(after.Movements.Single(m => m.Id == cartons.Id).IsReversed);

        await using var db = host.CreateDbContext();
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"CashMovements\" SET \"Amount\" = 1;"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"CashMovements\";"));
    }

    [Fact]
    public async Task Closing_compares_the_count_with_the_expected_cash_and_a_shortage_needs_a_note_and_a_manager()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host, openShift: false);
        await SignInAsCashierAsync(host);
        var shifts = host.Get<ShiftService>();
        var shift = await OpenShiftAsync(host, 5_000m);
        Assert.Equal("cashier", shift.Cashier);
        await SellAsync(till, "1056-BLK-36", Pay(till, Cash, 4_500m));

        // 9,500 expected; 9,300 counted note by note.
        var counted = new CashCountInput([new(5000m, 1), new(1000m, 4), new(100m, 3)], 0m);
        var noNote = await Assert.ThrowsAsync<AppValidationException>(() => shifts.CloseShiftAsync(new CloseShiftRequest(shift.Id, counted)));
        Assert.Contains("Rs 200 short", noNote.Message, StringComparison.Ordinal);
        var close = new CloseShiftRequest(shift.Id, counted, "Gave wrong change once");
        await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => shifts.CloseShiftAsync(close));
        var report = await shifts.CloseShiftAsync(close with { Approval = OwnerApproval() });

        var closed = report.Shift;
        Assert.Equal((ShiftStatus.Closed, 9_500m, (decimal?)9_300m, (decimal?)-200m, Owner, "cashier"),
            (closed.Status, closed.Expected, closed.CountedCash, closed.Difference, closed.ApprovedBy, closed.ClosedBy));
        Assert.Equal(9_300m, report.ClosingCount!.Total);
        Assert.Equal(200m, await AccountAsync(host, SystemAccounts.CashShortages));
        Assert.Equal(4_300m, await AccountAsync(host, SystemAccounts.CashInShop));

        // Closing again (double click) changes nothing; the till no longer sells.
        Assert.Equal(ShiftStatus.Closed, (await shifts.CloseShiftAsync(close with { Approval = OwnerApproval() })).Shift.Status);
        await Assert.ThrowsAsync<AppValidationException>(() => SellAsync(till, "1056-BLK-36", Pay(till, Cash, 4_500m)));
        await Assert.ThrowsAsync<AppValidationException>(() => shifts.RecordMovementAsync(Movement(CashMovementType.Receipt, 10m, "Late")));

        // The next shift starts from the cash left in the drawer; a different count needs a note and is posted.
        var desk = await shifts.GetDeskAsync();
        Assert.Equal((9_300m, "SH-000001"), (desk.SuggestedOpening, desk.LastShiftNumber));
        await Assert.ThrowsAsync<AppValidationException>(() => OpenShiftAsync(host, 9_000m));
        var next = await shifts.OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(9_000m), "Owner took 300 for change"));
        Assert.Equal(("SH-000002", (decimal?)-300m), (next.Number, next.OpeningDifference));
        Assert.Equal(500m, await AccountAsync(host, SystemAccounts.CashShortages));
        Assert.Equal(4_000m, await AccountAsync(host, SystemAccounts.CashInShop));

        // An exact count needs no note and no manager.
        var exact = await shifts.CloseShiftAsync(new CloseShiftRequest(next.Id, CashCountInput.Total(9_000m)));
        Assert.Equal((decimal?)0m, exact.Shift.Difference);
        Assert.Null(exact.Shift.ApprovedBy);
        Assert.Equal(3, await CashJournalsAsync(host) + 1);

        await using var db = host.CreateDbContext();
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"CashierShifts\" SET \"CountedCash\" = 950000;"));
    }

    [Fact]
    public async Task A_shift_is_handed_over_with_one_count_and_the_incoming_cashier_confirms_with_their_password()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host, openShift: false);
        await SignInAsCashierAsync(host, "sara");
        await SignInAsOwnerAsync(host);
        await SignInAsCashierAsync(host, "ali");
        var shifts = host.Get<ShiftService>();
        var morning = await OpenShiftAsync(host, 2_000m);
        await SellAsync(till, "1056-BLK-36", Pay(till, Cash, 4_500m));

        // Sara cannot open her own shift while Ali's is open.
        await ProductCatalogTests.SignInAgainAsync(host, "sara", "Staff12345");
        await Assert.ThrowsAsync<AppValidationException>(() => OpenShiftAsync(host, 6_500m));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shifts.CloseShiftAsync(new CloseShiftRequest(morning.Id, CashCountInput.Total(6_500m))));

        await ProductCatalogTests.SignInAgainAsync(host, "ali", "Staff12345");
        var count = CashCountInput.Total(6_500m);
        await Assert.ThrowsAsync<AppValidationException>(() => shifts.HandOverAsync(new HandOverShiftRequest(morning.Id, count, "sara", "Wrong12345")));
        await Assert.ThrowsAsync<AppValidationException>(() => shifts.HandOverAsync(new HandOverShiftRequest(morning.Id, count, "ali", "Staff12345")));
        var result = await shifts.HandOverAsync(new HandOverShiftRequest(morning.Id, count, "sara", "Staff12345"));

        Assert.Equal((ShiftStatus.Closed, (decimal?)0m, "SH-000002"), (result.Closed.Shift.Status, result.Closed.Shift.Difference, result.Closed.Shift.NextShift));
        Assert.Equal(("sara", 6_500m, "SH-000001", (decimal?)0m, ShiftStatus.Open),
            (result.Opened.Cashier, result.Opened.Totals.Opening, result.Opened.PreviousShift, result.Opened.OpeningDifference, result.Opened.Status));

        // Sara's sales go into her shift; Ali can no longer close it.
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shifts.CloseShiftAsync(new CloseShiftRequest(result.Opened.Id, count)));
        await ProductCatalogTests.SignInAgainAsync(host, "sara", "Staff12345");
        var sale = await SellAsync(till, "1056-BLK-36", Pay(till, Cash, 4_500m));
        var desk = await shifts.GetDeskAsync();
        Assert.Equal((result.Opened.Id, 11_000m, true), (desk.Shift!.Shift.Id, desk.Shift.Shift.Expected, desk.CanCloseShift));
        await using var db = host.CreateDbContext();
        Assert.Equal(result.Opened.Id, (await db.Sales.SingleAsync(s => s.Id == sale.SaleId)).CashierShiftId);
        Assert.Equal(0, await CashJournalsAsync(host));
    }

    [Fact]
    public async Task Cash_reports_give_the_daily_collection_payment_methods_cashier_performance_and_differences()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var shifts = host.Get<ShiftService>();
        var day1 = DateOnly.FromDateTime(host.Get<DisplayTimeZone>().ToLocal(host.Clock.GetUtcNow().UtcDateTime));

        await SellAsync(till, "1056-BLK-36", Pay(till, Cash, 4_500m));
        await SellAsync(till, "1056-BLK-37", Pay(till, SystemPaymentMethods.DebitCard, 4_500m));
        var first = (await shifts.GetDeskAsync()).Shift!.Shift;
        await shifts.CloseShiftAsync(new CloseShiftRequest(first.Id, CashCountInput.Total(14_400m), "A note was torn"));

        host.Clock.Advance(TimeSpan.FromDays(1));
        await OpenShiftAsync(host, 14_400m);
        var sale = await SellAsync(till, "1056-BLK-36", Pay(till, Cash, 5_000m));
        await shifts.RecordMovementAsync(Movement(CashMovementType.Expense, 200m, "Tea"));
        await RefundInCashAsync(host, till, sale.SaleId);
        var second = (await shifts.GetDeskAsync()).Shift!.Shift;
        Assert.Equal(14_200m, second.Expected);
        await shifts.CloseShiftAsync(new CloseShiftRequest(second.Id, CashCountInput.Total(14_500m), "Customer left change"));

        var reports = host.Get<CashReportService>();
        var report = await reports.GetReportAsync(day1, day1.AddDays(1));
        Assert.Equal(["SH-000001", "SH-000002"], report.Shifts.Select(s => s.Number));
        Assert.Equal(
            [(day1, 10_000m, 4_500m, 0m, 0m, 14_500m, 14_400m, -100m), (day1.AddDays(1), 14_400m, 4_500m, 4_500m, 200m, 14_200m, 14_500m, 300m)],
            report.Daily.Select(d => (d.Date, d.Opening, d.CashSales, d.CashRefunds, d.OtherCashOut, d.Expected, d.Counted, d.Difference)));
        Assert.Equal([("Cash", 2, 9_000m, 4_500m), ("Debit card", 1, 4_500m, 0m)], report.Payments.Select(p => (p.Method, p.Payments, p.Received, p.Refunded)));
        var cashier = Assert.Single(report.Cashiers);
        Assert.Equal(("Shop Owner", 2, 3, 3, 13_500m, 4_500m, 1, 4_500m, -100m, 300m),
            (cashier.Cashier, cashier.Shifts, cashier.Sales, cashier.Pieces, cashier.SalesTotal, cashier.AverageBill, cashier.Returns, cashier.ReturnsValue,
                cashier.Shortages, cashier.Excesses));
        Assert.Equal([("SH-000001", -100m, "A note was torn"), ("SH-000002", 300m, "Customer left change")],
            report.Discrepancies.Select(d => (d.Shift, d.Difference, d.Notes)));
        Assert.Equal((-100m, 300m), (report.TotalShortage, report.TotalExcess));

        // Only the first day.
        Assert.Single((await reports.GetReportAsync(day1, day1)).Shifts);
        await Assert.ThrowsAsync<AppValidationException>(() => reports.GetReportAsync(day1, day1.AddDays(-1)));
        await Assert.ThrowsAsync<AppValidationException>(() => reports.GetReportAsync(day1, day1.AddDays(CashReportService.MaxDays)));
    }

    [Fact]
    public async Task A_new_or_renamed_computer_is_made_the_counter_by_someone_who_may_change_settings()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var shifts = host.Get<ShiftService>();
        Assert.Null((await shifts.GetDeskAsync()).CounterToUse);

        // The shop's data moves to another computer: the counter (and its open shift) still belongs to the old one.
        await using (var db = host.CreateDbContext())
        {
            var old = await db.Terminals.SingleAsync();
            var counterId = old.CounterId;
            old.AssignCounter(null);
            db.Terminals.Add(new Domain.Organizations.Terminal(old.BranchId, "OLD-PC", "OLD-PC", counterId));
            await db.SaveChangesAsync();
        }

        var desk = await shifts.GetDeskAsync();
        Assert.Equal((null, "Counter 1", false), (desk.CounterName, desk.CounterToUse, desk.CanOpenShift));
        await SignInAsCashierAsync(host);
        Assert.Null((await shifts.GetDeskAsync()).CounterToUse);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shifts.UseThisComputerAsCounterAsync());

        await SignInAsOwnerAsync(host);
        Assert.Equal("Counter 1", await shifts.UseThisComputerAsCounterAsync());
        desk = await shifts.GetDeskAsync();
        Assert.Equal(("Counter 1", true), (desk.CounterName, desk.CanOpenShift));
        Assert.NotNull(desk.Shift); // the open shift goes on here
        await using (var db = host.CreateDbContext())
        {
            Assert.Null((await db.Terminals.SingleAsync(t => t.MachineName == "OLD-PC")).CounterId);
        }
    }

    [Fact]
    public async Task Cash_pages_and_reports_need_their_permissions()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host);
        var shifts = host.Get<ShiftService>();
        var reports = host.Get<CashReportService>();
        var today = DateOnly.FromDateTime(host.Get<DisplayTimeZone>().ToLocal(host.Clock.GetUtcNow().UtcDateTime));
        var shiftId = (await shifts.GetDeskAsync()).Shift!.Shift.Id;

        // A cashier works the drawer but sees no cash reports and cannot close another person's shift.
        await SignInAsCashierAsync(host);
        var desk = await shifts.GetDeskAsync();
        Assert.Equal((true, false, false, false), (desk.CanOpenShift, desk.CanApprove, desk.CanSeeReports, desk.CanCloseShift));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => reports.GetReportAsync(today, today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shifts.GetShiftReportAsync(shiftId));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shifts.CloseShiftAsync(new CloseShiftRequest(shiftId, CashCountInput.Total(10_000m))));

        // An auditor reads the reports but handles no cash.
        await SignInAsOwnerAsync(host);
        await host.CreateAndSignInAsync("auditor", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.Auditor));
        Assert.Single((await reports.GetReportAsync(today, today)).Shifts);
        Assert.Equal(10_000m, (await shifts.GetShiftReportAsync(shiftId)).Shift.Expected);
        Assert.False((await shifts.GetDeskAsync()).CanOpenShift);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shifts.RecordMovementAsync(Movement(CashMovementType.Receipt, 10m, "Cartons")));

        // Staff without any cash permission cannot open the page at all.
        await SignInAsOwnerAsync(host);
        await host.CreateAndSignInAsync("stock", await ProductCatalogTests.RoleIdAsync(host, SystemRoles.InventoryManager));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shifts.GetDeskAsync());
        Assert.NotNull(till);
    }

    [Fact]
    public async Task A_cash_refund_cannot_pay_out_more_than_the_drawer_holds()
    {
        await using var host = await TestHost.CreateAsync();
        var till = await TillAsync(host, openShift: false);
        await OpenShiftAsync(host, 0m);
        var card = await SellAsync(till, "1056-BLK-36", Pay(till, SystemPaymentMethods.DebitCard, 4_500m));

        var error = await Assert.ThrowsAsync<AppValidationException>(() => RefundInCashAsync(host, till, card.SaleId));
        Assert.Contains("Only Rs 0 should be in the drawer", error.Message, StringComparison.Ordinal);
        await AssertStockAgreesAsync(host);
    }
}

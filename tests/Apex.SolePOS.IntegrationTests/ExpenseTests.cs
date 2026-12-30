using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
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
/// Expenses end to end: entering, approving, paying and reversing with their journals, cash from the drawer, regular
/// expenses without duplicates, budgets, private categories, the owner's money and the reports.
/// </summary>
public sealed class ExpenseTests
{
    private static readonly DateOnly Today = new(2026, 12, 13);

    private sealed record Shop(ExpenseService Expenses, ExpenseDesk Desk)
    {
        public Guid Category(string name) => Desk.Categories.Single(c => c.Name == name).Id;

        public ExpensePaymentOption By(string name) => Desk.PaymentOptions.Single(o => o.Name == name);

        /// <summary>An expense of today, paid by bank unless another way (null = not paid yet) is given.</summary>
        public NewExpense New(string category, decimal amount, string? paidBy = SystemPaymentMethods.BankTransfer, string? description = null)
        {
            var request = new NewExpense(Desk.BranchId, Today, Category(category), description, amount, Guid.CreateVersion7()) { IsPaid = paidBy is not null };
            return paidBy is null
                ? request
                : request with { PaymentMethodId = By(paidBy).MethodId, CashSource = By(paidBy).CashSource, Reference = By(paidBy).RequiresReference ? "TT-1" : null };
        }
    }

    private static async Task<Shop> ShopAsync(TestHost host)
    {
        if (host.Session.CurrentUser is null)
        {
            await host.SetUpAndSignInAsAdminAsync();
        }

        var expenses = host.Get<ExpenseService>();
        return new Shop(expenses, await expenses.GetDeskAsync());
    }

    private static async Task SignInAsAsync(TestHost host, string role, string username)
    {
        Guid roleId;
        await using (var db = host.CreateDbContext())
        {
            roleId = (await db.Roles.SingleAsync(r => r.Name == role)).Id;
        }

        await host.CreateAndSignInAsync(username, roleId);
    }

    private static async Task SignInAsOwnerAsync(TestHost host)
    {
        host.Session.SignOut();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
    }

    private static async Task AssertBooksBalanceAsync(TestHost host)
    {
        await using var db = host.CreateDbContext();
        var lines = await db.JournalEntryLines.Select(l => new { l.Debit, l.Credit }).ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.True(await db.JournalEntries.AllAsync(j => j.Status == DocumentStatus.Posted));
    }

    private static object? Cell(ReportTable table, string row, string column) =>
        table.Rows.Single(r => Equals(r[0], row))[table.Columns.ToList().FindIndex(c => c.Name == column)];

    [Fact]
    public async Task The_shop_starts_with_the_fifteen_categories_each_with_its_own_account()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);

        Assert.Equal(
            ["Shop Rent", "Electricity", "Employee Salaries", "Employee Commission", "Transportation", "Freight", "Marketing", "Internet", "Packaging", "Shopping Bags",
                "Cleaning", "Maintenance", "Tea and Refreshments", "Bank Charges", "Miscellaneous"],
            shop.Desk.Categories.Select(c => c.Name));
        Assert.Contains("purchase", shop.Desk.Categories.Single(c => c.Name == "Freight").Hint!, StringComparison.Ordinal);

        await using (var db = host.CreateDbContext())
        {
            var accounts = await db.ExpenseCategories.Select(c => c.AccountId).ToListAsync();
            Assert.DoesNotContain(null, accounts);
            Assert.Equal(15, accounts.Distinct().Count());
            Assert.Equal(0, await db.Expenses.CountAsync()); // only reference data is seeded
        }

        // A category the shop switched off stays off after the next start, and a new one gets an account of its own.
        var setup = host.Get<ExpenseSetupService>();
        await setup.SaveCategoryAsync(shop.Category("Marketing"), "Marketing", ExpensePrivacy.Normal, isActive: false);
        await setup.SaveCategoryAsync(null, "Generator Fuel", ExpensePrivacy.Normal, isActive: true);
        await Assert.ThrowsAsync<AppValidationException>(() => setup.SaveCategoryAsync(null, "generator  fuel", ExpensePrivacy.Normal, true));
        await host.Get<IDatabaseInitializer>().InitializeAsync();
        var names = (await shop.Expenses.GetDeskAsync()).Categories.Select(c => c.Name).ToList();
        Assert.DoesNotContain("Marketing", names);
        Assert.Contains("Generator Fuel", names);
        Assert.Equal("6200 Generator Fuel", (await setup.GetCategoriesAsync()).Single(c => c.Name == "Generator Fuel").Account);
    }

    [Fact]
    public async Task A_paid_expense_posts_once_to_its_category_and_the_money_account()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var rent = shop.New("Shop Rent", 60_000m) with { Payee = "Landlord", Notes = "December" };

        var first = await shop.Expenses.SaveAsync(rent);
        Assert.Equal(("EXP-000001", false), (first.Number, first.WaitingForApproval));
        Assert.Equal(first, await shop.Expenses.SaveAsync(rent)); // a second click records nothing

        Assert.Equal(60_000m, await AccountAsync(host, SystemAccounts.ShopRent));
        Assert.Equal(-60_000m, await AccountAsync(host, SystemAccounts.Bank));
        await AssertBooksBalanceAsync(host);

        // The same amount for the same thing on the same day is asked about, and can be entered when it really is another one.
        var again = shop.New("Shop Rent", 60_000m);
        await Assert.ThrowsAsync<PossibleDuplicateExpenseException>(() => shop.Expenses.SaveAsync(again));
        Assert.Equal("EXP-000002", (await shop.Expenses.SaveAsync(again with { AllowDuplicate = true })).Number);

        // Recorded expenses cannot be changed or deleted, not even in the database.
        await using var db = host.CreateDbContext();
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"Expenses\" SET \"Amount\" = 1;"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"Expenses\";"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"ExpensePayments\";"));
    }

    [Fact]
    public async Task Wrong_entries_are_refused_in_plain_words()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        async Task RefusedAsync(NewExpense request, string text) =>
            Assert.Contains(text, (await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.SaveAsync(request))).Message, StringComparison.Ordinal);

        await RefusedAsync(shop.New("Cleaning", 0m), "amount");
        await RefusedAsync(shop.New("Cleaning", 10.005m), "decimals");
        await RefusedAsync(shop.New("Cleaning", 100m) with { Date = Today.AddDays(1) }, "future");
        await RefusedAsync(shop.New("Cleaning", 100m) with { CategoryId = Guid.CreateVersion7() }, "what the expense is for");
        await RefusedAsync(shop.New("Cleaning", 100m) with { PaymentMethodId = null }, "how it was paid");
        await RefusedAsync(shop.New("Cleaning", 100m) with { Reference = null }, "reference");
        await RefusedAsync(shop.New("Cleaning", 100m, "Petty cash"), "petty cash");
        await RefusedAsync(shop.New("Cleaning", 100m, null) with { DueDate = Today.AddDays(-1) }, "pay by");
        await RefusedAsync(shop.New("Cleaning", 100m) with { Receipt = new ExpenseReceiptFile("notes.txt", [1, 2, 3]) }, "PNG");

        // No shift is open, so the drawer is neither offered nor accepted.
        Assert.DoesNotContain(shop.Desk.PaymentOptions, o => o.CashSource == CashSource.Drawer);
        await RefusedAsync(shop.New("Cleaning", 100m, "Petty cash") with { CashSource = CashSource.Drawer }, "No shift is open");

        await using var db = host.CreateDbContext();
        Assert.Equal(0, await db.Expenses.CountAsync());
        Assert.Equal(0, await db.JournalEntries.CountAsync());
    }

    [Fact]
    public async Task An_unpaid_bill_is_owed_until_it_is_paid_once()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var bill = await shop.Expenses.SaveAsync(shop.New("Electricity", 18_500.50m, null) with { Payee = "QESCO", DueDate = Today.AddDays(7) });
        Assert.Equal(18_500.50m, await AccountAsync(host, SystemAccounts.Electricity));
        Assert.Equal(-18_500.50m, await AccountAsync(host, SystemAccounts.ExpensesPayable));

        var reports = host.Get<ExpenseReportService>();
        Assert.Equal(18_500.50m, Assert.Single((await reports.RunAsync(ExpenseReportKind.Unpaid, Today, Today)).Rows)[^1]);
        host.Clock.Advance(TimeSpan.FromDays(10));
        Assert.Equal(3, Assert.Single((await reports.RunAsync(ExpenseReportKind.Unpaid, Today, Today)).Rows)[3]); // days late

        var pay = new PayExpenseRequest(bill.Id, Today.AddDays(10), shop.By("JazzCash").MethodId, null, "JC-77", Guid.CreateVersion7());
        await shop.Expenses.PayAsync(pay);
        await shop.Expenses.PayAsync(pay);
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.PayAsync(pay with { IdempotencyKey = Guid.CreateVersion7() }));

        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.ExpensesPayable));
        Assert.Equal(-18_500.50m, await AccountAsync(host, SystemAccounts.MobileWallets));
        Assert.Equal(18_500.50m, await AccountAsync(host, SystemAccounts.Electricity));
        Assert.Empty((await reports.RunAsync(ExpenseReportKind.Unpaid, Today, Today)).Rows);
        var details = await shop.Expenses.GetDetailsAsync(bill.Id);
        Assert.Equal((ExpenseState.Paid, "JazzCash", Today.AddDays(10)), (details.Item.State, details.Item.PaidBy, details.PaidOn!.Value));
        Assert.Equal(["Recorded", "Paid on 23-Dec-2026: JazzCash"], details.History.Select(h => h.Text));
        await AssertBooksBalanceAsync(host);
    }

    [Fact]
    public async Task Cash_from_the_drawer_lowers_the_expected_cash_and_is_in_the_accounts_once()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var shop = await ShopAsync(host);
        var shifts = host.Get<ShiftService>();
        Assert.Contains("SH-000001", shop.By("Cash from the drawer").Hint!, StringComparison.Ordinal);

        var tea = await shop.Expenses.SaveAsync(shop.New("Tea and Refreshments", 350m, "Cash from the drawer", "Tea for customers") with { Payee = "Ahmed" });
        var report = (await shifts.GetDeskAsync()).Shift!;
        Assert.Equal((350m, OpeningCash - 350m), (report.Shift.Totals.Expenses, report.Shift.Totals.Expected));
        Assert.Equal(-350m, await AccountAsync(host, SystemAccounts.CashInShop));
        Assert.Equal((350m, 0m), (await AccountAsync(host, SystemAccounts.TeaAndRefreshments), await AccountAsync(host, SystemAccounts.CashExpenses)));

        // The drawer entry belongs to the voucher: it cannot be corrected on its own.
        var entry = Assert.Single(report.Movements);
        Assert.Equal(("EXP-000001: Tea for customers", "Ahmed"), (entry.Reason, entry.Reference));
        var refused = await Assert.ThrowsAsync<AppValidationException>(() =>
            shifts.ReverseMovementAsync(new ReverseCashMovementRequest(Guid.CreateVersion7(), entry.Id, "Wrong")));
        Assert.Contains("Expenses page", refused.Message, StringComparison.Ordinal);

        // More than the drawer holds, or another day, is refused.
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.SaveAsync(shop.New("Maintenance", 50_000m, "Cash from the drawer")));
        await Assert.ThrowsAsync<AppValidationException>(() =>
            shop.Expenses.SaveAsync(shop.New("Maintenance", 50m, "Cash from the drawer") with { Date = Today.AddDays(-1) }));

        // Reversing puts the cash back into the same shift.
        await shop.Expenses.ReverseAsync(new ReverseExpenseRequest(tea.Id, "Typed twice", Guid.CreateVersion7()));
        Assert.Equal(OpeningCash, (await shifts.GetDeskAsync()).Shift!.Shift.Totals.Expected);
        Assert.Equal((0m, 0m), (await AccountAsync(host, SystemAccounts.CashInShop), await AccountAsync(host, SystemAccounts.TeaAndRefreshments)));

        // Both kinds of till expense are in the reports exactly once.
        await shop.Expenses.SaveAsync(shop.New("Cleaning", 200m, "Cash from the drawer"));
        await shifts.RecordMovementAsync(new CashMovementRequest(Guid.CreateVersion7(), CashMovementType.Expense, 120m, "Rickshaw", null));
        var reports = host.Get<ExpenseReportService>();
        var byCategory = await reports.RunAsync(ExpenseReportKind.Categories, Today, Today);
        Assert.Equal(320m, byCategory.Totals![2]);
        Assert.Equal((200m, 120m), (Cell(byCategory, "Cleaning", "Amount"), Cell(byCategory, ExpenseText.TillCategory, "Amount")));
        var byMethod = await reports.RunAsync(ExpenseReportKind.PaymentMethods, Today, Today);
        Assert.Equal((670m, 350m, 320m),
            (Cell(byMethod, "Cash from the drawer", "Paid"), Cell(byMethod, "Cash from the drawer", "Put back"), Cell(byMethod, "Cash from the drawer", "Net")));
        Assert.Equal(120m, (await shop.Expenses.GetListAsync(new ExpenseQuery(Today, Today))).TillExpenses);
        await AssertBooksBalanceAsync(host);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_drawer_expense_of_a_closed_shift_is_reversed_against_the_cash_difference_or_the_open_drawer(bool cashBack)
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var shop = await ShopAsync(host);
        var shifts = host.Get<ShiftService>();
        var wrong = await shop.Expenses.SaveAsync(shop.New("Packaging", 900m, "Cash from the drawer"));
        var shift = (await shifts.GetDeskAsync()).Shift!.Shift;

        // When only the entry was wrong nothing left the drawer, so the closing count finds too much cash.
        var counted = cashBack ? OpeningCash - 900m : OpeningCash;
        await shifts.CloseShiftAsync(new CloseShiftRequest(shift.Id, CashCountInput.Total(counted), cashBack ? null : "Too much cash"));
        await OpenShiftAsync(host, counted);
        Assert.True((await shop.Expenses.GetDetailsAsync(wrong.Id)).CashLeftClosedShift);

        await shop.Expenses.ReverseAsync(new ReverseExpenseRequest(wrong.Id, "Wrong", Guid.CreateVersion7(), CashBackInDrawer: cashBack));
        Assert.Equal(OpeningCash, (await shifts.GetDeskAsync()).Shift!.Shift.Totals.Expected);
        foreach (var account in new[] { SystemAccounts.CashInShop, SystemAccounts.Packaging, SystemAccounts.CashShortages })
        {
            Assert.Equal(0m, await AccountAsync(host, account));
        }
    }

    [Fact]
    public async Task Expenses_above_the_limit_wait_for_approval_or_are_approved_on_the_spot()
    {
        await using var host = await TestHost.CreateAsync();
        await ShopAsync(host);
        await host.Get<SystemSettingsService>().SaveExpenseApprovalLimitAsync(1_000m);
        await SignInAsAsync(host, SystemRoles.Manager, "manager1");
        var shop = await ShopAsync(host);

        Assert.False((await shop.Expenses.SaveAsync(shop.New("Cleaning", 1_000m))).WaitingForApproval);
        var repair = shop.New("Maintenance", 5_000m, description: "Shutter repair");
        var needed = await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => shop.Expenses.SaveAsync(repair));
        Assert.Equal(Permissions.AccountsApproveExpense, needed.Permission);

        var waiting = await shop.Expenses.SaveAsync(repair with { SendForApproval = true });
        Assert.True(waiting.WaitingForApproval);
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.Maintenance)); // nothing in the accounts yet
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Expenses.ApproveAsync(waiting.Id));

        var onTheSpot = await shop.Expenses.SaveAsync(shop.New("Maintenance", 2_000m) with { Approval = OwnerApproval() });
        Assert.Equal("Shop Owner (admin)", (await shop.Expenses.GetDetailsAsync(onTheSpot.Id)).ApprovedBy);
        var refused = await shop.Expenses.SaveAsync(shop.New("Marketing", 9_000m) with { SendForApproval = true });

        await SignInAsOwnerAsync(host);
        Assert.Equal(2, (await shop.Expenses.GetGlanceAsync()).WaitingCount);
        Assert.Equal("EXP-000003", (await shop.Expenses.ApproveAsync(waiting.Id)).Number);
        Assert.Equal("EXP-000003", (await shop.Expenses.ApproveAsync(waiting.Id)).Number); // approving twice posts once
        Assert.Equal(7_000m, await AccountAsync(host, SystemAccounts.Maintenance));

        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.RejectAsync(refused.Id, " "));
        await shop.Expenses.RejectAsync(refused.Id, "Not this month");
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.ApproveAsync(refused.Id));
        Assert.Equal(0m, await AccountAsync(host, SystemAccounts.Marketing));
        var rejected = Assert.Single((await shop.Expenses.GetListAsync(new ExpenseQuery(Today, Today, ExpenseFilter.NotApproved))).Items);
        Assert.Equal(ExpenseState.NotApproved, rejected.State);
        await AssertBooksBalanceAsync(host);
    }

    [Fact]
    public async Task An_expense_is_taken_back_once_by_an_approved_reversal()
    {
        await using var host = await TestHost.CreateAsync();
        await ShopAsync(host);
        await host.Get<SystemSettingsService>().SaveExpenseApprovalLimitAsync(100_000m);
        await SignInAsAsync(host, SystemRoles.Manager, "manager1");
        var shop = await ShopAsync(host);
        var internet = await shop.Expenses.SaveAsync(shop.New("Internet", 4_000m));

        var request = new ReverseExpenseRequest(internet.Id, "Wrong amount", Guid.CreateVersion7());
        await Assert.ThrowsAsync<ManagerApprovalRequiredException>(() => shop.Expenses.ReverseAsync(request));
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.ReverseAsync(request with { Reason = " " }));
        var approved = request with { Approval = OwnerApproval() };
        var reversed = await shop.Expenses.ReverseAsync(approved);
        Assert.Equal("EXP-000002", reversed.Number);
        Assert.Equal("EXP-000002", (await shop.Expenses.ReverseAsync(approved)).Number);
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.ReverseAsync(approved with { IdempotencyKey = Guid.CreateVersion7() }));
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.ReverseAsync(new ReverseExpenseRequest(reversed.Id, "Again", Guid.CreateVersion7())));

        Assert.Equal((0m, 0m), (await AccountAsync(host, SystemAccounts.Internet), await AccountAsync(host, SystemAccounts.Bank)));
        var list = await shop.Expenses.GetListAsync(new ExpenseQuery(Today, Today));
        Assert.Equal((2, 0m), (list.Items.Count, list.Total)); // both stay in the history
        var details = await shop.Expenses.GetDetailsAsync(internet.Id);
        Assert.Equal((ExpenseState.Reversed, "EXP-000002"), (details.Item.State, details.ReversedByNumber));
        await Assert.ThrowsAsync<AppValidationException>(() =>
            shop.Expenses.PayAsync(new PayExpenseRequest(internet.Id, Today, shop.By("JazzCash").MethodId, null, "1", Guid.CreateVersion7())));
    }

    [Fact]
    public async Task A_regular_expense_only_reminds_and_each_due_date_is_entered_once()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var setup = host.Get<ExpenseSetupService>();
        var start = new DateOnly(2026, 10, 31);
        var id = await setup.SaveRecurringAsync(new RecurringExpenseInput(null, shop.Desk.BranchId, shop.Category("Shop Rent"), "Shop rent", 60_000m, "Landlord",
            RecurringFrequency.Monthly, start, null, IsActive: true));

        var due = Assert.Single(await setup.GetDueAsync());
        Assert.Equal((start, true), (due.NextDueDate, due.IsDue));
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal(0, await db.Expenses.CountAsync()); // being due posts nothing
        }

        NewExpense Enter(DateOnly dueDate) => shop.New("Shop Rent", 60_000m) with { Date = dueDate, RecurringExpenseId = id, RecurringDueDate = dueDate };
        await shop.Expenses.SaveAsync(Enter(start));

        // The same month again (another computer with an old screen) is refused, even when the duplicate question is confirmed.
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.SaveAsync(Enter(start) with { AllowDuplicate = true }));
        var november = new DateOnly(2026, 11, 30); // the last day of a shorter month
        Assert.Equal(november, Assert.Single(await setup.GetDueAsync()).NextDueDate);
        await setup.SkipAsync(id, november);
        await Assert.ThrowsAsync<AppValidationException>(() => setup.SkipAsync(id, november));

        // A new schedule cannot ask again for a date that was entered.
        var weekly = new RecurringExpenseInput(id, shop.Desk.BranchId, shop.Category("Shop Rent"), "Shop rent", 60_000m, "Landlord", RecurringFrequency.Weekly, start, null, true);
        await Assert.ThrowsAsync<AppValidationException>(() => setup.SaveRecurringAsync(weekly));

        Assert.Empty(await setup.GetDueAsync());
        var december = new DateOnly(2026, 12, 31);
        Assert.Equal(december, Assert.Single(await setup.GetRecurringAsync()).NextDueDate);
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.SaveAsync(Enter(december) with { Date = Today }));
        Assert.Equal(60_000m, await AccountAsync(host, SystemAccounts.ShopRent));

        // The database itself refuses a second entry for the same due date.
        await using var raw = host.CreateDbContext();
        var copy = new Expense(shop.Desk.BranchId, shop.Category("Shop Rent"), "Copy", 1m, start, null, null, host.Session.CurrentUser!.UserId, Guid.CreateVersion7());
        copy.SetUnpaid(null);
        copy.SetRecurring(id, start);
        raw.Expenses.Add(copy);
        await Assert.ThrowsAsync<DbUpdateException>(() => raw.SaveChangesAsync());
    }

    [Fact]
    public async Task Budgets_compare_with_what_was_spent_in_the_month()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var setup = host.Get<ExpenseSetupService>();
        await setup.SaveBudgetAsync(Today, new Dictionary<Guid, decimal> { [shop.Category("Marketing")] = 10_000m, [shop.Category("Cleaning")] = 2_000m });
        await setup.SaveBudgetAsync(Today, new Dictionary<Guid, decimal> { [shop.Category("Cleaning")] = 3_000m });
        await shop.Expenses.SaveAsync(shop.New("Marketing", 12_500m));
        await shop.Expenses.SaveAsync(shop.New("Cleaning", 600m, null));
        await shop.Expenses.SaveAsync(shop.New("Internet", 500m));
        await shop.Expenses.SaveAsync(shop.New("Cleaning", 9_999m) with { Date = new DateOnly(2026, 11, 30) });

        var report = await host.Get<ExpenseReportService>().RunAsync(ExpenseReportKind.BudgetVersusActual, Today, Today);
        Assert.Equal(["Marketing", 10_000m, 12_500m, -2_500m, 125m, "Over budget"], report.Rows.Single(r => Equals(r[0], "Marketing")));
        Assert.Equal((3_000m, 600m, "Within budget"), (Cell(report, "Cleaning", "Budget"), Cell(report, "Cleaning", "Spent"), Cell(report, "Cleaning", "Result")));
        Assert.Equal("No budget", Cell(report, "Internet", "Result"));
        await Assert.ThrowsAsync<AppValidationException>(() => setup.SaveBudgetAsync(Today, new Dictionary<Guid, decimal> { [shop.Category("Cleaning")] = -1m }));
    }

    [Fact]
    public async Task Salaries_are_hidden_from_people_who_may_not_see_them()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var salary = await shop.Expenses.SaveAsync(shop.New("Employee Salaries", 45_000m, description: "Ali December"));
        await shop.Expenses.SaveAsync(shop.New("Cleaning", 700m));

        // An auditor sees expenses but no salaries: not in the list, the totals, the reports or the activity log.
        await SignInAsAsync(host, SystemRoles.Auditor, "auditor1");
        var list = await shop.Expenses.GetListAsync(new ExpenseQuery(Today, Today));
        Assert.Equal(("Cleaning", 700m), (Assert.Single(list.Items).Category, list.Total));
        Assert.Contains("Salaries", list.HiddenNote!, StringComparison.Ordinal);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Expenses.GetDetailsAsync(salary.Id));
        var report = await host.Get<ExpenseReportService>().RunAsync(ExpenseReportKind.Annual, Today, Today);
        Assert.Equal(700m, report.Totals![^1]);
        Assert.Contains("not included", report.Note!, StringComparison.Ordinal);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Expenses.SaveAsync(shop.New("Cleaning", 1m)));
        await using (var db = host.CreateDbContext())
        {
            Assert.DoesNotContain(await db.AuditLogs.Select(a => a.Details).ToListAsync(), d => d?.Contains("45,000", StringComparison.Ordinal) == true);
        }

        // A manager without "View salaries" cannot even choose the category, and sees only their own entries.
        await SignInAsOwnerAsync(host);
        await host.Get<SystemSettingsService>().SaveExpenseApprovalLimitAsync(100_000m);
        await SignInAsAsync(host, SystemRoles.Manager, "manager1");
        Assert.DoesNotContain((await shop.Expenses.GetDeskAsync()).Categories, c => c.Name == "Employee Salaries");
        await Assert.ThrowsAsync<AppValidationException>(() => shop.Expenses.SaveAsync(shop.New("Employee Salaries", 1m)));
        await shop.Expenses.SaveAsync(shop.New("Packaging", 250m));
        Assert.Equal("Packaging", Assert.Single((await shop.Expenses.GetListAsync(new ExpenseQuery(Today, Today))).Items).Category);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<ExpenseReportService>().RunAsync(ExpenseReportKind.Daily, Today, Today));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<ExpenseSetupService>().SaveCategoryAsync(null, "X", ExpensePrivacy.Normal, true));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<OwnerMoneyService>().GetListAsync(Today, Today));

        await SignInAsOwnerAsync(host);
        await SignInAsAsync(host, SystemRoles.Cashier, "cashier9");
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Expenses.GetDeskAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => shop.Expenses.SaveAsync(shop.New("Cleaning", 1m)));
    }

    [Fact]
    public async Task The_owners_money_is_never_an_expense_or_income()
    {
        await using var host = await TestHost.CreateAsync();
        await TillAsync(host);
        var shop = await ShopAsync(host);
        var owner = host.Get<OwnerMoneyService>();
        var options = await owner.GetOptionsAsync();
        Assert.DoesNotContain(options, o => o.CashSource is CashSource.Drawer or CashSource.OwnersPocket);
        var bank = options.Single(o => o.Name == "Bank transfer").MethodId;

        var putIn = new OwnerMoneyRequest(OwnerMoneyKind.Contribution, Today, 200_000m, bank, null, "Start-up money", "TT-9", Guid.CreateVersion7());
        Assert.Equal(await owner.SaveAsync(putIn), await owner.SaveAsync(putIn));
        await owner.SaveAsync(new OwnerMoneyRequest(OwnerMoneyKind.Drawing, Today, 30_000m, bank, null, "School fees", "TT-10", Guid.CreateVersion7()));
        await host.Get<ShiftService>().RecordMovementAsync(new CashMovementRequest(Guid.CreateVersion7(), CashMovementType.Withdrawal, 1_000m, "Owner", null));
        await shop.Expenses.SaveAsync(shop.New("Transportation", 500m, "Owner's own cash"));

        Assert.Equal((-200_500m, 31_000m, 170_000m),
            (await AccountAsync(host, SystemAccounts.OwnersCapital), await AccountAsync(host, SystemAccounts.OwnersDrawings), await AccountAsync(host, SystemAccounts.Bank)));
        var report = await host.Get<ExpenseReportService>().RunAsync(ExpenseReportKind.MoneyOut, Today, Today);
        Assert.Equal((500m, 31_000m, 200_500m),
            (Cell(report, "Operating expenses", "Amount"), Cell(report, "Owner took money out", "Amount"), Cell(report, "Owner put money in", "Amount")));
        Assert.Equal("Operating expenses", Assert.Single(report.Rows, r => Equals(r[2], "Yes"))[0]);

        var entry = (await owner.GetListAsync(Today, Today)).Single(o => o.Description == "School fees");
        await owner.ReverseAsync(entry.Id!.Value, "Wrong", Guid.CreateVersion7());
        await Assert.ThrowsAsync<AppValidationException>(() => owner.ReverseAsync(entry.Id!.Value, "Again", Guid.CreateVersion7()));
        Assert.Equal(1_000m, await AccountAsync(host, SystemAccounts.OwnersDrawings));
        await AssertBooksBalanceAsync(host);
    }

    [Fact]
    public async Task Every_report_runs_and_a_receipt_can_be_attached_and_opened()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        byte[] pdf = [.. "%PDF-1.4 bill"u8];
        var bill = await shop.Expenses.SaveAsync(shop.New("Electricity", 8_000m) with { Receipt = new ExpenseReceiptFile("C:\\scans\\bill.pdf", pdf) });
        await shop.Expenses.AddReceiptAsync(bill.Id, new ExpenseReceiptFile("second.pdf", pdf));
        var details = await shop.Expenses.GetDetailsAsync(bill.Id);
        Assert.Equal(["bill.pdf", "second.pdf"], details.Receipts.Select(r => r.FileName));
        Assert.Equal(pdf, (await shop.Expenses.GetReceiptAsync(details.Receipts[0].Id)).Data);

        await shop.Expenses.SaveAsync(shop.New("Electricity", 5_000m) with { Date = new DateOnly(2026, 11, 13) });
        var reports = host.Get<ExpenseReportService>();
        foreach (var info in ExpenseReportService.Catalog)
        {
            var table = await reports.RunAsync(info.Kind, Today, Today);
            Assert.All(table.Rows, r => Assert.Equal(table.Columns.Count, r.Length));
            Assert.True(table.Totals is null || table.Totals.Length == table.Columns.Count, info.Name);
            using var file = new MemoryStream();
            await reports.ExportAsync(info.Kind, Today, Today, file);
            Assert.True(file.Length > 1_000);
        }

        var trends = await reports.RunAsync(ExpenseReportKind.Trends, Today, Today);
        Assert.Equal(12, trends.Rows.Count);
        Assert.Equal(["December 2026", 1, 8_000m, 3_000m, 60m, "Electricity"], trends.Rows[^1]);
        var annual = await reports.RunAsync(ExpenseReportKind.Annual, Today, Today);
        Assert.Equal((5_000m, 8_000m, 13_000m), (Cell(annual, "Electricity", "Nov"), Cell(annual, "Electricity", "Dec"), Cell(annual, "Electricity", "Year")));
        Assert.Equal(("Electricity", 8_000m), Assert.Single(await reports.GetCategoryTotalsAsync(Today, Today)));
        var glance = await shop.Expenses.GetGlanceAsync();
        Assert.Equal((8_000m, 8_000m, 0, 0), (glance.Today, glance.ThisMonth, glance.UnpaidCount, glance.WaitingCount));
    }
}

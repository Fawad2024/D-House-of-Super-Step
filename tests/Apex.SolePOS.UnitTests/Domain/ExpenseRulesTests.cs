using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>Rules of expenses, regular expenses, budgets and the owner's money, without a database.</summary>
public sealed class ExpenseRulesTests
{
    private static readonly DateOnly Day = new(2026, 12, 13);
    private static readonly DateTime Now = new(2026, 12, 13, 5, 0, 0, DateTimeKind.Utc);

    private static Expense Bill(decimal amount = 500m, DateOnly? date = null) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "Cleaning", amount, date ?? Day, null, null, Guid.CreateVersion7(), Guid.CreateVersion7());

    private static RecurringExpense Rent(RecurringFrequency frequency, DateOnly start, DateOnly? end = null) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "Shop rent", 60_000m, "Landlord", frequency, start, end);

    [Fact]
    public void The_default_categories_have_their_own_expense_accounts_and_salaries_are_private()
    {
        var all = DefaultExpenseCategories.All;
        Assert.Equal(15, all.Count);
        Assert.Equal(15, all.Select(c => c.AccountCode).Distinct().Count());
        Assert.All(all, c => Assert.Equal(AccountType.Expense, SystemAccounts.All.Single(a => a.Code == c.AccountCode).Type));
        Assert.Equal(["Employee Salaries", "Employee Commission"], all.Where(c => c.Privacy == ExpensePrivacy.Salary).Select(c => c.Name));

        // Stock, suppliers and the owner's money have accounts of other kinds, so they cannot end up as expenses.
        Assert.DoesNotContain(all, c => c.AccountCode is SystemAccounts.OwnersDrawings or SystemAccounts.OwnersCapital or SystemAccounts.ExpensesPayable);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("10.005")]
    public void An_expense_needs_an_amount_above_zero_with_at_most_two_decimals(string amount) =>
        Assert.Throws<DomainException>(() => Bill(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void A_recorded_expense_is_locked_and_is_taken_back_only_by_its_opposite()
    {
        var bill = Bill();
        Assert.Throws<DomainException>(() => bill.SetUnpaid(Day.AddDays(-1))); // to be paid before it was billed
        bill.SetUnpaid(Day.AddDays(5));
        bill.Post("EXP-000001", Now, Guid.CreateVersion7());
        Assert.Throws<DomainException>(() => bill.SetPaid(Guid.CreateVersion7(), null));
        Assert.Equal(500m, bill.Effect);

        var reversal = Expense.Reversal(bill, "Wrong", Day.AddDays(1), Guid.CreateVersion7(), Guid.CreateVersion7(), null, null);
        Assert.Equal((true, 500m, -500m, bill.Id), (reversal.IsReversal, reversal.Amount, reversal.Effect, reversal.ReversesExpenseId!.Value));
        Assert.Equal((bill.ExpenseCategoryId, bill.BranchId), (reversal.ExpenseCategoryId, reversal.BranchId));
        Assert.Throws<DomainException>(() => Expense.Reversal(bill, " ", Day, Guid.CreateVersion7(), Guid.CreateVersion7(), null, null));
    }

    [Fact]
    public void Due_dates_keep_the_day_of_the_first_one_and_move_on_only_one_at_a_time()
    {
        var rent = Rent(RecurringFrequency.Monthly, new DateOnly(2026, 1, 31));
        Assert.Equal([new(2026, 1, 31), new(2026, 2, 28), new(2026, 3, 31), new(2026, 4, 30)], Enumerable.Range(0, 4).Select(rent.DueDate));
        Assert.True(rent.IsDue(new DateOnly(2026, 3, 1)));
        Assert.False(rent.IsDue(new DateOnly(2026, 1, 30)));

        rent.Advance(new DateOnly(2026, 1, 31));
        Assert.Throws<DomainException>(() => rent.Advance(new DateOnly(2026, 1, 31))); // never twice
        Assert.Throws<DomainException>(() => rent.Advance(new DateOnly(2026, 3, 31))); // and none is jumped over
        Assert.Equal(new DateOnly(2026, 2, 28), rent.NextDueDate);

        Assert.Equal(new DateOnly(2026, 1, 15), Rent(RecurringFrequency.Weekly, new DateOnly(2026, 1, 1)).DueDate(2));
        Assert.Equal(new DateOnly(2026, 7, 1), Rent(RecurringFrequency.Quarterly, new DateOnly(2026, 1, 1)).DueDate(2));
        Assert.Equal(new DateOnly(2028, 1, 1), Rent(RecurringFrequency.Yearly, new DateOnly(2026, 1, 1)).DueDate(2));
    }

    [Fact]
    public void A_regular_expense_stops_after_its_last_date_or_when_switched_off()
    {
        var rent = Rent(RecurringFrequency.Monthly, new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 15));
        rent.Advance(new DateOnly(2026, 11, 1));
        Assert.True(rent.IsDue(Day));
        rent.SetActive(false);
        Assert.False(rent.IsDue(Day));
        rent.SetActive(true);
        rent.Advance(new DateOnly(2026, 12, 1));
        Assert.True(rent.IsFinished);
        Assert.False(rent.IsDue(new DateOnly(2027, 6, 1)));
        Assert.Throws<DomainException>(() => Rent(RecurringFrequency.Monthly, Day, Day.AddDays(-1)));
    }

    [Fact]
    public void A_budget_is_for_a_whole_month_and_never_negative()
    {
        var budget = new ExpenseBudget(Guid.CreateVersion7(), Guid.CreateVersion7(), Day, 10_000m);
        Assert.Equal(new DateOnly(2026, 12, 1), budget.Month);
        budget.SetAmount(0m);
        Assert.Throws<DomainException>(() => budget.SetAmount(-1m));
    }

    [Fact]
    public void The_expenses_page_opens_for_people_who_enter_see_or_approve_expenses()
    {
        foreach (var permission in new[] { Permissions.AccountsCreateExpense, Permissions.AccountsViewExpenses, Permissions.AccountsApproveExpense })
        {
            Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Expenses, p => p == permission));
        }

        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Expenses, p => p == Permissions.SalesCreate));
        Assert.Contains(NavigationCatalog.Simple, e => e.Key == ModuleKeys.Expenses && e.IsAvailable);

        // The owner's money is for the owner and the accountant; set-up is not for managers or cashiers.
        Assert.Equal(new[] { SystemRoles.Accountant, SystemRoles.Owner }.Order(),
            SystemRoles.All.Where(r => SystemRoles.DefaultPermissions[r].Contains(Permissions.AccountsOwnerMoney)).Order());
        Assert.DoesNotContain(Permissions.AccountsManageExpenses, SystemRoles.DefaultPermissions[SystemRoles.Manager]);
    }
}

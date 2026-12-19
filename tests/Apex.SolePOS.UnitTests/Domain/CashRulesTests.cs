using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>The cash arithmetic of a shift: expected cash, counts, note values, approval rules and closing.</summary>
public sealed class CashRulesTests
{
    private static readonly Guid Shift = Guid.CreateVersion7();
    private static readonly Guid User = Guid.CreateVersion7();
    private static readonly DateTime Now = new(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);

    private static CashMovement Movement(CashMovementType type, decimal amount) =>
        new(Shift, type, amount, "Reason", null, Now, User, Guid.CreateVersion7(), null);

    [Fact]
    public void Expected_cash_is_opening_plus_receipts_and_deposits_less_refunds_expenses_and_withdrawals()
    {
        var tea = Movement(CashMovementType.Expense, 300m);
        var movements = new List<CashMovement>
        {
            Movement(CashMovementType.Receipt, 200m),
            Movement(CashMovementType.Deposit, 1_000m),
            tea,
            Movement(CashMovementType.PettyCash, 400m),
            Movement(CashMovementType.Withdrawal, 500m),
            Movement(CashMovementType.BankDeposit, 5_000m),
            CashMovement.Reversal(tea, "Typed twice", Now, User, Guid.CreateVersion7(), null),
        };

        var totals = DrawerTotals.From(10_000m, 6_500m, 4_500m, movements);

        Assert.Equal((200m, 1_000m, 0m, 400m, 500m, 5_000m), (totals.Receipts, totals.Deposits, totals.Expenses, totals.PettyCash, totals.Withdrawals, totals.BankDeposits));
        Assert.Equal(6_700m, totals.CashReceipts);
        Assert.Equal(10_000m + 6_500m + 200m + 1_000m - 4_500m - 400m - 500m - 5_000m, totals.Expected);
        Assert.Equal(7_300m, totals.Expected);
    }

    [Fact]
    public void Cash_in_entries_add_to_the_drawer_and_their_corrections_take_it_away_again()
    {
        var receipt = Movement(CashMovementType.Receipt, 200m);
        var expense = Movement(CashMovementType.Expense, 300m);
        Assert.Equal((200m, -300m), (receipt.DrawerEffect, expense.DrawerEffect));

        var undone = CashMovement.Reversal(receipt, "Wrong", Now, User, Guid.CreateVersion7(), null);
        Assert.Equal((CashMovementType.Receipt, -200m, receipt.Id), (undone.Type, undone.DrawerEffect, undone.ReversesMovementId));
        Assert.Throws<DomainException>(() => CashMovement.Reversal(undone, "Again", Now, User, Guid.CreateVersion7(), null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_cash_entry_needs_a_positive_amount(int amount)
    {
        Assert.Throws<DomainException>(() => Movement(CashMovementType.Expense, amount));
    }

    [Fact]
    public void A_count_adds_the_notes_and_the_other_cash_and_skips_empty_values()
    {
        var count = new CashCount(Shift, CashCountPurpose.Closing, [(5000m, 1), (1000m, 4), (500m, 0), (10m, 7)], 35.5m, Now, User);

        Assert.Equal([(5000m, 1, 5000m), (1000m, 4, 4000m), (10m, 7, 70m)], count.Lines.Select(l => (l.Denomination, l.Quantity, l.Amount)));
        Assert.Equal(9_105.5m, count.Total);
        Assert.Throws<DomainException>(() => new CashCount(Shift, CashCountPurpose.Closing, [(1000m, 1), (1000m, 2)], 0m, Now, User));
        Assert.Throws<DomainException>(() => new CashCount(Shift, CashCountPurpose.Closing, [(1000m, -1)], 0m, Now, User));
        Assert.Throws<DomainException>(() => new CashCount(Shift, CashCountPurpose.Closing, [(0m, 1)], 0m, Now, User));
        Assert.Throws<DomainException>(() => new CashCount(Shift, CashCountPurpose.Closing, [], -1m, Now, User));
    }

    [Fact]
    public void Note_values_are_sorted_without_repeats_and_must_be_real_amounts()
    {
        Assert.Equal([5000m, 1000m, 500m, 100m, 50m, 20m, 10m], CashDenominations.Default);
        Assert.Equal([1000m, 75m, 10m], CashDenominations.Normalize([10m, 1000m, 75m, 10m]).Values);
        Assert.NotNull(CashDenominations.Normalize([]).Error);
        Assert.NotNull(CashDenominations.Normalize([100m, 0m]).Error);
        Assert.NotNull(CashDenominations.Normalize([0.001m]).Error);
        Assert.NotNull(CashDenominations.Normalize(Enumerable.Range(1, CashDenominations.MaxCount + 1).Select(i => (decimal)i)).Error);
    }

    [Fact]
    public void Owner_cash_petty_cash_and_bank_deposits_always_need_a_manager_and_expenses_above_the_limit()
    {
        var policy = CashPolicy.Default with { ExpenseApprovalLimit = 500m, DifferenceLimit = 100m };

        Assert.False(policy.NeedsApproval(CashMovementType.Receipt, 1_000_000m));
        Assert.False(policy.NeedsApproval(CashMovementType.Expense, 500m));
        Assert.True(policy.NeedsApproval(CashMovementType.Expense, 500.01m));
        foreach (var type in new[] { CashMovementType.Deposit, CashMovementType.Withdrawal, CashMovementType.PettyCash, CashMovementType.BankDeposit })
        {
            Assert.True(policy.NeedsApproval(type, 1m));
        }

        Assert.False(policy.DifferenceNeedsApproval(-100m));
        Assert.True(policy.DifferenceNeedsApproval(100.5m));
        Assert.True(CashPolicy.Default.DifferenceNeedsApproval(-1m)); // by default every difference
        Assert.True(CashPolicy.Default.NeedsApproval(CashMovementType.Expense, 1m)); // and every expense
        Assert.Null(CashPolicy.Default.Check());
        Assert.NotNull((CashPolicy.Default with { DifferenceLimit = -1m }).Check());
        Assert.NotNull((CashPolicy.Default with { ExpenseApprovalLimit = 1.001m }).Check());
    }

    [Fact]
    public void A_closed_shift_keeps_its_count_and_difference_and_cannot_be_closed_again()
    {
        var shift = new CashierShift(Guid.CreateVersion7(), Guid.CreateVersion7(), User, "SH-000001", 5_000m, Now, new DateOnly(2026, 12, 18));
        shift.SetOpening(Guid.CreateVersion7(), 5_300m, "Owner took 300");
        Assert.Equal(-300m, shift.OpeningDifference);

        shift.Close(9_500m, 9_300m, Now.AddHours(8), User, "Wrong change once");
        Assert.Equal((ShiftStatus.Closed, (decimal?)9_500m, (decimal?)9_300m, (decimal?)-200m), (shift.Status, shift.ExpectedCash, shift.CountedCash, shift.CashDifference));
        Assert.Throws<DomainException>(() => shift.Close(9_500m, 9_500m, Now.AddHours(9), User, null));
    }

    [Fact]
    public void The_drawer_breakdown_lists_only_what_happened_and_differences_read_plainly()
    {
        var totals = new DrawerTotals(10_000m, 4_500m, 0m, 0m, 0m, 300m, 0m, 0m, 0m);
        Assert.Equal([("Opening cash", 10_000m), ("Cash sales (after change)", 4_500m), ("Expenses paid", -300m)], CashText.DrawerLines(totals));
        Assert.Equal(("Exact", "Rs 200 short", "Rs 50 over"), (CashText.Difference(0m), CashText.Difference(-200m), CashText.Difference(50m)));
    }

    [Fact]
    public void Cash_and_shifts_open_with_the_shift_or_the_cash_reports_permission()
    {
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Cash, p => p == Permissions.SalesShift));
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Cash, p => p == Permissions.SalesCashReports));
        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Cash, p => p == Permissions.SalesCreate));
        Assert.Contains(NavigationCatalog.Simple, e => e.Key == ModuleKeys.Cash);
    }
}

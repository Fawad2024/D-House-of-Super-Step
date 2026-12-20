using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Employees;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class EmployeeRulesTests
{
    private static readonly Guid Heels = Guid.CreateVersion7();
    private static readonly Guid Bags = Guid.CreateVersion7();
    private static readonly Guid Person = Guid.CreateVersion7();
    private static readonly DateOnly Day = new(2026, 12, 13);
    private static readonly DateTime Now = new(2026, 12, 13, 7, 0, 0, DateTimeKind.Utc);

    private static CommissionRule Rule(CommissionBasis basis, decimal rate) => new(Guid.CreateVersion7(), "Rule", basis, rate, 0);

    [Theory]
    [InlineData(CommissionBasis.PercentOfSales, 2, 3, 12_345, 246.90)]
    [InlineData(CommissionBasis.PercentOfSales, 1.5, 1, 4_333, 65.00)] // 64.995 is rounded half up
    [InlineData(CommissionBasis.FixedPerPiece, 50, 3, 12_345, 150)]
    public void Commission_is_a_percent_of_sales_or_an_amount_a_pair(CommissionBasis basis, decimal rate, int pieces, decimal amount, decimal expected) =>
        Assert.Equal(expected, Rule(basis, rate).Earn(Heels, pieces, amount));

    [Fact]
    public void A_category_uses_its_own_rate_also_when_that_is_nothing()
    {
        var rule = Rule(CommissionBasis.PercentOfSales, 2);
        rule.SetCategories([(Heels, CommissionBasis.FixedPerPiece, 100), (Bags, CommissionBasis.PercentOfSales, 0)]);

        Assert.Equal((200m, 0m, 20m), (rule.Earn(Heels, 2, 9_000), rule.Earn(Bags, 1, 5_000), rule.Earn(Guid.CreateVersion7(), 1, 1_000)));
        Assert.Throws<DomainException>(() => rule.SetCategories([(Heels, CommissionBasis.FixedPerPiece, 1), (Heels, CommissionBasis.FixedPerPiece, 2)]));
        rule.SetCategories([]);
        Assert.Equal(180m, rule.Earn(Heels, 2, 9_000));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void A_percentage_outside_0_to_100_is_refused(decimal rate) => Assert.Throws<DomainException>(() => Rule(CommissionBasis.PercentOfSales, rate));

    [Fact]
    public void Returns_one_by_one_take_back_exactly_what_was_earned()
    {
        var earned = CommissionTransaction.ForSale(Rule(CommissionBasis.PercentOfSales, 1), Person, Guid.CreateVersion7(), Guid.CreateVersion7(), Heels, 3, 10_000m, Day, Now, Person);
        var back = new List<CommissionTransaction>();
        for (var i = 0; i < 3; i++)
        {
            back.Add(CommissionTransaction.ForReturn(earned, back, Guid.CreateVersion7(), Guid.CreateVersion7(), 1, Day.AddDays(i), Now, Person));
        }

        Assert.Equal((-100m, -10_000m, -3), (back.Sum(b => b.CommissionAmount), back.Sum(b => b.BaseAmount), back.Sum(b => b.Pieces)));
        Assert.All(back, b => Assert.InRange(b.CommissionAmount, -33.34m, -33.33m));
        Assert.All(back, b => Assert.Equal(Person, b.EmployeeId));
    }

    [Fact]
    public void Leave_covers_its_days_until_it_is_cancelled()
    {
        var leave = new EmployeeLeave(Person, Day, Day.AddDays(2), LeaveKind.Sick, " Fever ");
        Assert.Equal((3, "Fever", true, true, false), (leave.Days, leave.Reason, leave.Covers(Day), leave.Covers(Day.AddDays(2)), leave.Covers(Day.AddDays(3))));
        leave.Cancel();
        Assert.False(leave.Covers(Day));
        Assert.Throws<DomainException>(() => new EmployeeLeave(Person, Day, Day.AddDays(-1), LeaveKind.Sick, null));
    }

    [Fact]
    public void An_employee_works_from_the_joining_date_to_the_last_day()
    {
        var employee = new Employee(Guid.CreateVersion7(), Guid.CreateVersion7(), "E-001", "Bilal Ahmed", Day);
        Assert.Throws<DomainException>(() => employee.Leave(Day.AddDays(-1)));
        employee.Leave(Day.AddDays(5));
        Assert.Equal((false, true, true, false), (employee.WorksOn(Day.AddDays(-1)), employee.WorksOn(Day), employee.WorksOn(Day.AddDays(5)), employee.WorksOn(Day.AddDays(6))));
        employee.Return();
        Assert.True(employee.IsActive && employee.WorksOn(Day.AddDays(6)));
    }
}

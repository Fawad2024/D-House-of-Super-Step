using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>The profit formulas, the account groups, financial years and the records of the accounts.</summary>
public sealed class AccountingRulesTests
{
    [Fact]
    public void The_formulas_follow_the_owner_s_example()
    {
        var profit = new ProfitFigures(GrossSales: 4_000m, Discounts: 200m, Returns: 0m, CostOfGoodsSold: 2_500m, OperatingExpenses: 300m);
        Assert.Equal((3_800m, 1_300m, 1_000m), (profit.NetRevenue, profit.GrossProfit, profit.OperatingProfit));
    }

    [Fact]
    public void Every_step_from_gross_sales_to_net_profit()
    {
        var profit = new ProfitFigures(100_000m, 5_000m, 10_000m, 50_000m, 15_000m, OtherIncome: 2_000m, OtherExpenses: 1_000m, IncomeTax: 4_200m);
        Assert.Equal(85_000m, profit.NetRevenue);
        Assert.Equal(35_000m, profit.GrossProfit);
        Assert.Equal(20_000m, profit.OperatingProfit);
        Assert.Equal(21_000m, profit.ProfitBeforeTax);
        Assert.Equal(16_800m, profit.NetProfit);
        Assert.Equal((41.18m, 19.76m), (profit.GrossMargin, profit.NetMargin));
        Assert.Equal(33_600m, (profit + profit).NetProfit);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(500, 500)] // everything sold came back
    [InlineData(100, 500)] // more came back than was sold
    public void Without_revenue_there_is_no_margin(decimal sales, decimal returns)
    {
        var profit = new ProfitFigures(sales, 0m, returns, 0m, 1_000m);
        Assert.Null(profit.GrossMargin);
        Assert.Null(profit.NetMargin);
    }

    [Theory]
    [InlineData(118, 18, 100)]
    [InlineData(100, 18, 84.75)]
    [InlineData(100, 0, 100)]
    public void Tax_is_taken_out_of_an_amount_that_includes_it(decimal amount, decimal rate, decimal expected) =>
        Assert.Equal(expected, ProfitFigures.WithoutTax(amount, rate));

    [Fact]
    public void Every_built_in_account_has_one_code_and_the_type_of_its_group()
    {
        Assert.Equal(SystemAccounts.All.Count, SystemAccounts.All.Select(a => a.Code).Distinct().Count());
        Assert.All(SystemAccounts.All, a => Assert.Equal(a.Type, AccountGroups.Info(AccountGroups.Of(a.Code, a.Type)).Type));
        foreach (var (group, next) in AccountGroups.All.Zip(AccountGroups.All.Skip(1)))
        {
            Assert.True(group.From <= group.To && group.To < next.From, group.Name);
        }

        // A code that does not fit its type falls back to a group of that type instead of landing in the wrong statement.
        Assert.Equal(AccountGroup.OperatingExpenses, AccountGroups.Of("1999", AccountType.Expense));
        Assert.Equal(AccountGroup.OtherCurrentAssets, AccountGroups.Of("77", AccountType.Asset));
    }

    [Theory]
    [InlineData("2026-07-01", 7, "2026-07-01", "2027-06-30")]
    [InlineData("2026-06-30", 7, "2025-07-01", "2026-06-30")]
    [InlineData("2028-02-29", 1, "2028-01-01", "2028-12-31")]
    public void A_financial_year_starts_in_the_month_the_shop_chose(string date, int month, string from, string to) =>
        Assert.Equal((DateOnly.Parse(from), DateOnly.Parse(to)), FiscalCalendar.YearOf(DateOnly.Parse(date), month));

    [Fact]
    public void A_journal_entry_balances_and_its_reversal_mirrors_it()
    {
        var (cash, sales) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var entry = new JournalEntry(Guid.CreateVersion7(), new DateOnly(2026, 12, 13), "Sale", DocumentType.Sale, Guid.CreateVersion7());
        entry.Debit(cash, 100m);
        Assert.Throws<DomainException>(() => entry.Post("JV-1", DateTime.UtcNow, null)); // one side only
        entry.Credit(sales, 90m);
        Assert.Throws<DomainException>(() => entry.Post("JV-1", DateTime.UtcNow, null));
        Assert.Throws<DomainException>(() => entry.CreateReversal(entry.EntryDate, "Not posted"));
        entry.Credit(sales, 10m);
        entry.Post("JV-1", DateTime.UtcNow, null);
        var reversal = entry.CreateReversal(entry.EntryDate, "Taken back");
        Assert.Equal(entry.Id, reversal.ReversesEntryId);
        Assert.Equal((100m, 100m), (reversal.Lines.Where(l => l.AccountId == sales).Sum(l => l.Debit), reversal.Lines.Single(l => l.AccountId == cash).Credit));
    }

    [Fact]
    public void Accounts_that_follow_a_list_kept_elsewhere_cannot_be_used_in_vouchers()
    {
        Assert.All(new[] { SystemAccounts.Customers, SystemAccounts.Inventory, SystemAccounts.Suppliers, SystemAccounts.GiftCards }, c => Assert.NotNull(ControlAccounts.WhyBlocked(c)));
        Assert.All(new[] { SystemAccounts.Bank, SystemAccounts.FixedAssets, SystemAccounts.OtherIncome }, c => Assert.Null(ControlAccounts.WhyBlocked(c)));
    }
}

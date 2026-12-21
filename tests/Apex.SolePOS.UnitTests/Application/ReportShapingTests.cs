using System.Text;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>Search, sort, group, pages and CSV of the Reports page, and its catalogue.</summary>
public sealed class ReportShapingTests
{
    private static readonly ReportTable Sales = new("Article-wise sales", "1 Dec 2026 to 13 Dec 2026",
        [new("Article"), new("Category"), new("Pairs", ReportColumnKind.Number), new("Net sales", ReportColumnKind.Money), new("Share", ReportColumnKind.Percent)],
        [
            ["1056", "Ladies Heels", 3, 13_000m, 50m],
            ["3001", "Boots", 2, 8_000m, 30.77m],
            ["2040", "Ladies Heels", 1, 5_000m, 19.23m],
            ["9001", null, null, null, null],
        ],
        ["Total", null, 6, 26_000m, 100m], "Net of returns.");

    [Fact]
    public void Only_columns_whose_total_is_the_sum_of_the_rows_are_summed()
    {
        Assert.Equal([2, 3], ReportShaping.SummableColumns(Sales).Order());
        var balances = Sales with { Totals = ["Total", null, 6, 1m, 100m] }; // a closing balance is not a sum
        Assert.Equal([2], ReportShaping.SummableColumns(balances));
    }

    [Fact]
    public void A_search_keeps_matching_rows_and_recomputes_their_totals()
    {
        var heels = ReportShaping.Search(Sales, "  ladies  ");
        Assert.Equal(["1056", "2040"], heels.Rows.Select(r => r[0]));
        Assert.Equal(["Total", null, 4, 18_000m, null], heels.Totals!); // the share no longer adds up, so it is left out
        Assert.Contains("Only rows with \"ladies\": 2 of 4.", heels.Note, StringComparison.Ordinal);
        Assert.StartsWith("Net of returns.", heels.Note, StringComparison.Ordinal);

        Assert.Equal(["1056"], ReportShaping.Search(Sales, "heels 13000").Rows.Select(r => r[0])); // every word must match
        Assert.Empty(ReportShaping.Search(Sales, "sandals").Rows);
        Assert.Same(Sales, ReportShaping.Search(Sales, " "));
    }

    [Fact]
    public void Sorting_compares_numbers_as_numbers_and_puts_empty_cells_last()
    {
        Assert.Equal(["2040", "3001", "1056", "9001"], ReportShaping.Sort(Sales, 3, descending: false).Rows.Select(r => r[0]));
        Assert.Equal(["1056", "3001", "2040", "9001"], ReportShaping.Sort(Sales, 3, descending: true).Rows.Select(r => r[0]));
        Assert.Equal(["3001", "1056", "2040", "9001"], ReportShaping.Sort(Sales, 1, descending: false).Rows.Select(r => r[0]));
        Assert.Equal(Sales.Totals, ReportShaping.Sort(Sales, 3, true).Totals);

        var statement = Sales with { BoldRows = [0] }; // a statement keeps its order
        Assert.Same(statement, ReportShaping.Sort(statement, 3, true));
    }

    [Fact]
    public void Grouping_puts_a_heading_with_the_group_sums_above_each_group()
    {
        var grouped = ReportShaping.Group(Sales, 1);
        Assert.Equal(["Boots · 1 row", "3001", "Ladies Heels · 2 rows", "1056", "2040", "(empty) · 1 row", "9001"], grouped.Rows.Select(r => r[0])); // empty last, as in a sort
        Assert.Equal([0, 2, 5], grouped.BoldRows!);
        Assert.Equal((4, 18_000m), (grouped.Rows[2][2], grouped.Rows[2][3]));
        Assert.Equal(Sales.Totals, grouped.Totals);
        Assert.EndsWith("Grouped by Category.", grouped.Note, StringComparison.Ordinal);

        // The headings are not counted again when the grouped table is searched.
        Assert.Equal([2, 3], ReportShaping.SummableColumns(grouped).Order());
        Assert.Equal(13_000m, ReportShaping.Search(grouped, "1056").Totals![3]);
    }

    [Fact]
    public void Pages_hold_a_fixed_number_of_rows()
    {
        Assert.Equal((2, 2), (ReportShaping.PageCount(Sales, 2), ReportShaping.Page(Sales, 2, 2).Count));
        Assert.Equal("2040", ReportShaping.Page(Sales, 2, 2)[0][0]);
        Assert.Equal(1, ReportShaping.PageCount(Sales with { Rows = [] }, 100));
        Assert.Equal(3, ReportShaping.Page(Sales, 0, 3).Count);
    }

    [Fact]
    public void A_csv_file_has_the_heading_the_rows_the_totals_and_the_footer_and_never_a_formula()
    {
        var table = Sales with { Rows = [.. Sales.Rows, ["=HYPERLINK(\"x\")", "Say \"hi\", ok", -5, -1.5m, null], ["-cmd", "@sum", 0, 0m, null]] };
        using var stream = new MemoryStream();
        ReportShaping.WriteCsv(table, ["D House of Super Steps", "Article-wise sales"], stream, ["Powered by Apex SolePOS"]);
        var bytes = stream.ToArray();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]); // Excel reads it as UTF-8
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n");
        Assert.Equal("D House of Super Steps", lines[0]);
        Assert.Equal("Article,Category,Pairs,Net sales,Share", lines[3]);
        Assert.Equal("1056,Ladies Heels,3,13000,50", lines[4]);
        Assert.Equal("9001,,,,", lines[7]);
        Assert.Equal("\"'=HYPERLINK(\"\"x\"\")\",\"Say \"\"hi\"\", ok\",-5,-1.5,", lines[8]);
        Assert.StartsWith("'-cmd,'@sum,0,0,", lines[9], StringComparison.Ordinal);
        Assert.Equal("Total,,6,26000,100", lines[10]);
        Assert.Contains("Net of returns.", lines, StringComparer.Ordinal);
        Assert.Equal("Powered by Apex SolePOS", lines[^2]);
    }

    [Fact]
    public void The_catalogue_has_every_report_of_the_seven_categories_once()
    {
        var all = ReportCatalog.All;
        Assert.Equal(all.Count, all.Select(r => r.Id).Distinct().Count());
        Assert.Equal(all.Count, all.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(Enum.GetValues<ReportId>().Order(), all.Select(r => r.Id).Order());
        Assert.Equal([17, 18, 8, 6, 6, 15, 6], Enum.GetValues<ReportCategory>().Select(c => all.Count(r => r.Category == c)));
        Assert.All(all, r => Assert.NotEmpty(r.Needs));
        Assert.All(all, r => Assert.All(r.Needs, p => Assert.True(Permissions.All.ContainsKey(p), p)));
        Assert.All(all.Where(r => r.Category == ReportCategory.Sales), r => Assert.True(r.Has(ReportFilters.Branch)));
    }

    [Fact]
    public void Each_role_sees_only_the_reports_its_permissions_allow_and_the_menu_follows()
    {
        bool Holds(string role, string permission) => SystemRoles.DefaultPermissions[role].Contains(permission);

        Assert.Equal(ReportCatalog.All.Count, ReportCatalog.For(_ => true).Count);
        Assert.Empty(ReportCatalog.For(_ => false));
        Assert.False(NavigationCatalog.CanOpen(ModuleKeys.Reports, _ => false));

        var cashier = ReportCatalog.For(p => Holds(SystemRoles.Cashier, p));
        Assert.DoesNotContain(cashier, r => r.Category is ReportCategory.Sales or ReportCategory.Financial or ReportCategory.Purchases or ReportCategory.Administration);
        Assert.Equal(cashier.Count > 0, NavigationCatalog.CanOpen(ModuleKeys.Reports, p => Holds(SystemRoles.Cashier, p)));

        var stock = ReportCatalog.For(p => Holds(SystemRoles.InventoryManager, p));
        Assert.Contains(stock, r => r.Id == ReportId.LowStock);
        Assert.True(NavigationCatalog.CanOpen(ModuleKeys.Reports, p => Holds(SystemRoles.InventoryManager, p)));

        var accountant = ReportCatalog.For(p => Holds(SystemRoles.Accountant, p));
        Assert.Contains(accountant, r => r.Id == ReportId.BalanceSheet);

        // The profit reports need both the reports and the profit permission.
        Assert.DoesNotContain(ReportCatalog.For(p => p == Permissions.AccountsViewFinancialReports), r => r.Category == ReportCategory.Financial);
    }
}

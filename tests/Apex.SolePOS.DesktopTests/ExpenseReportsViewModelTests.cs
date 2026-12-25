using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Expense reports.</summary>
public sealed class ExpenseReportsViewModelTests
{
    [Fact]
    public Task Every_expense_report_is_shown_and_saved() => Shop.Run(async shop =>
    {
        var page = shop.Get<ExpenseReportsViewModel>();
        foreach (var report in page.Reports)
        {
            page.Report = report;
            await Press(page, page.ShowCommand);
            Assert.NotNull(page.Table);
            Outside.File = Path.Combine(shop.Folder, $"{report.Kind}.xlsx");
            await Press(page, page.ExportCommand);
            Assert.True(File.Exists(Outside.File), report.Name);
        }
    });
}

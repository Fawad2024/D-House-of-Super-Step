using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Financial statements.</summary>
public sealed class FinancialReportsViewModelTests
{
    [Fact]
    public Task Every_statement_is_shown_and_saved() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<FinancialReportsViewModel>();
        foreach (var report in page.Reports)
        {
            page.Report = report;
            await Ui.Settle();
            page.Account ??= page.Accounts.FirstOrDefault();
            await Press(page, page.ShowCommand);
            Assert.True(page.Table is not null, report.Name);
            Outside.File = Path.Combine(shop.Folder, $"{report.Kind}.xlsx");
            await Press(page, page.ExportCommand);
            Assert.True(new FileInfo(Outside.File).Length > 1_000, report.Name);
        }

        Assert.Equal(page.Reports.Count, Outside.Started.Count);
    });
}

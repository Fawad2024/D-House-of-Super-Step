using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Customer reports.</summary>
public sealed class CustomerReportsViewModelTests
{
    [Fact]
    public Task Every_customer_report_is_shown_and_saved_to_excel() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<CustomerReportsViewModel>();
        foreach (var report in page.Reports)
        {
            page.Report = report;
            await Ui.Settle();
            page.Customer = page.Customers.First(c => c.Id is not null);
            await Ui.Settle();
            await Press(page, page.ShowCommand);
            Assert.True(page.HasTable || page.Note!.Contains("nothing to show"), report.Name);
            Outside.File = Path.Combine(shop.Folder, $"{report.Kind}.xlsx");
            await Press(page, page.ExportCommand);
            Assert.True(File.Exists(Outside.File), report.Name);
        }
    });
}

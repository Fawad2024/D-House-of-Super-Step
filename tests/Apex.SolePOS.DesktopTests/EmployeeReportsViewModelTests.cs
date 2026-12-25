using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Employee reports, and what a cashier may see.</summary>
public sealed class EmployeeReportsViewModelTests
{
    [Fact]
    public Task Every_employee_report_is_shown_and_saved() => Shop.Run(async shop =>
    {
        var page = await shop.OpenTabAsync<EmployeeReportsViewModel>();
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

    [Fact]
    public Task Salaries_and_accounts_stay_closed_to_a_cashier() => Shop.Run(async shop =>
    {
        ViewModelBase[] tabs = [shop.Get<PayViewModel>(), shop.Get<StaffViewModel>(), shop.Get<CommissionRulesViewModel>(), shop.Get<EmployeeReportsViewModel>(),
            shop.Get<BanksViewModel>(), shop.Get<VouchersViewModel>(), shop.Get<FinancialReportsViewModel>()];
        foreach (var tab in tabs.Cast<AccountsTabViewModel>())
        {
            await tab.LoadAsync();
            await Ui.Settle();
            Assert.True(tab.ErrorMessage is not null, $"{tab.GetType().Name} opened for a cashier.");
        }
    }, Cashier);
}

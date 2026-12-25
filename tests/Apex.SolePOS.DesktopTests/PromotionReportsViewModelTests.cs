using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Promotion reports.</summary>
public sealed class PromotionReportsViewModelTests
{
    [Fact]
    public Task Every_promotion_report_is_shown_and_saved() => Shop.Run(async shop =>
    {
        var today = DateOnly.FromDateTime(shop.Today);
        await shop.Get<IPromotionService>().SaveAsync(new SavePromotionRequest(null, "Mock Sale", null,
            new PromotionTerms(PromotionType.Percentage, DiscountType.Percentage, 10, today, today), []));
        await shop.SellAsync("1002");
        var page = await shop.OpenTabAsync<PromotionReportsViewModel>();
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

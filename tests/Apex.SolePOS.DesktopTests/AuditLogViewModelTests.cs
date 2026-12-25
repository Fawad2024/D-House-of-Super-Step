using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The audit log.</summary>
public sealed class AuditLogViewModelTests
{
    [Fact]
    public Task Activities_are_searched_and_filtered() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<AuditLogViewModel>();
        var all = page.Entries.Count;
        Assert.True(all > 10);
        page.SearchText = "Mock Shoes Lahore";
        await Press(page, page.SearchCommand);
        Assert.InRange(page.Entries.Count, 1, all - 1);
        page.SelectedEntry = page.Entries[0];
        page.SelectedActivity = page.Activities[^1];
        await Ui.Settle();
        Assert.True(page.HasFilter);
        await Press(page, page.ClearFiltersCommand);
        Assert.False(page.HasFilter);
        Assert.Equal(all, page.Entries.Count);
    });

    [Fact]
    public Task A_cashier_cannot_read_the_audit_log() => Shop.Run(async shop =>
    {
        var page = shop.Get<AuditLogViewModel>();
        await page.LoadAsync();
        Assert.NotNull(page.ErrorMessage);
        Assert.Empty(page.Entries);
    }, Cashier);
}

using Apex.SolePOS.Desktop;
using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>What every screen has: refreshing it and closing its messages.</summary>
public sealed class SharedPartsViewModelTests
{
    [Fact]
    public Task Every_page_refreshes_and_its_messages_close() => Shop.Run(async shop =>
    {
        var pages = typeof(App).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(PageViewModel)) && !t.IsAbstract).ToList();
        Assert.True(pages.Count > 15);
        foreach (var type in pages)
        {
            var page = (PageViewModel)shop.Get<IServiceProvider>().GetService(type)!;
            Assert.True(page is not null, $"{type.Name} cannot be created.");
            await page.RefreshCommand.ExecuteAsync(null);
            await Ui.Settle();
            Assert.True(page.ErrorMessage is null, $"{type.Name}: {page.ErrorMessage}");
            Assert.NotEmpty(page.Title);
            (page.ErrorMessage, page.StatusMessage) = ("something", "saved");
            page.DismissMessagesCommand.Execute(null);
            Assert.Null(page.ErrorMessage);
            Assert.Null(page.StatusMessage);
            page.OnNavigatedFrom();
        }
    });
}

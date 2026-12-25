using Apex.SolePOS.Desktop.ViewModels;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Reports.</summary>
public sealed class ReportsViewModelTests
{
    [Fact]
    public Task Every_report_is_shown_previewed_and_printed() => Shop.Run(async shop =>
    {
        await shop.BuyAsync("1003", 4);
        var page = await shop.OpenAsync<ReportsViewModel>();
        Assert.True(page.Catalog.Count > 20);
        var withRows = 0;
        foreach (var report in page.Catalog.ToList())
        {
            page.Report = report;
            await Ui.Settle();
            if (page.UsesParty)
            {
                page.Party ??= page.Parties.FirstOrDefault(p => p.Id != Guid.Empty);
            }

            await Press(page, page.ShowCommand);
            Assert.True(page.HasTable || page.IsEmpty, report.Name);
            if (page.HasTable)
            {
                withRows++;
                await Press(page, page.PreviewCommand);
                await Press(page, page.PrintCommand);
            }
        }

        Outside.Printed.Clear();
        Outside.File = Path.Combine(shop.Folder, "preview.pdf");
        page.Report = page.Catalog.First(r => !r.Name.Contains("ustomer"));
        await Press(page, page.ShowCommand);
        Outside.InWindow = window => Outside.Click(window, "Print") ?? Outside.Click(window, "Save as PDF");
        await Press(page, page.PreviewCommand);
        await Ui.Settle();
        Assert.Single(Outside.Printed);
        Assert.StartsWith("%PDF", File.ReadAllText(Outside.File));
        Assert.True(withRows > 15, $"Only {withRows} reports showed the mock sales.");
        Assert.Equal(withRows + 1, Outside.Windows.Count(w => w is Desktop.Views.Reports.ReportPreviewWindow));
    });

    [Fact]
    public Task A_report_is_saved_as_excel_csv_and_pdf() => Shop.Run(async shop =>
    {
        for (var i = 0; i < 130; i++)
        {
            await shop.Get<Application.Catalog.IProductService>().DuplicateAsync((await shop.ArticleAsync("1002")).Id, $"30{i:000}", "Mock Copy");
        }

        var page = await shop.OpenAsync<ReportsViewModel>();
        foreach (var report in page.Catalog)
        {
            page.Report = report;
            await Ui.Settle();
            if (page.UsesParty)
            {
                continue;
            }

            await Press(page, page.ShowCommand);
            if (page.CanPage)
            {
                break;
            }
        }

        Assert.True(page.CanPage, "No report has a second page.");
        await Press(page, page.NextPageCommand);
        Assert.Equal(2, page.Page);
        await Press(page, page.PreviousPageCommand);
        Assert.Equal(1, page.Page);
        foreach (var (button, file, start) in new[] { (page.SaveExcelCommand, "r.xlsx", "PK"), (page.SavePdfCommand, "r.pdf", "%PDF"), (page.SaveCsvCommand, "r.csv", "") })
        {
            Outside.File = Path.Combine(shop.Folder, file);
            await Press(page, button);
            var text = File.ReadAllText(Outside.File);
            Assert.StartsWith(start, text);
            Assert.True(text.Length > 200, file);
        }
    });
}

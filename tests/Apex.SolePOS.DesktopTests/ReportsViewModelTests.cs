using System.Windows;
using System.Windows.Controls;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Desktop.Controls;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Desktop.Views;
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
                if (ReportHighlights.Charts.TryGetValue(report.Definition.Id, out var chart))
                {
                    Assert.Contains(page.Shown!.Columns, c => c.Name == chart.Column); // else the chart would silently never appear
                }

                await Press(page, page.PreviewCommand);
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
        Assert.Equal(withRows + 1, Outside.Windows.Count(w => w is Desktop.Views.Printing.PrintPreviewWindow));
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

    [Fact]
    public Task The_library_is_searched_and_filtered_while_the_open_report_stays() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ReportsViewModel>();
        page.Listed = page.Catalog.First(r => r.Definition.Id == ReportId.DailySales);
        await Press(page, page.ShowCommand);
        var all = page.Catalog.Count;
        Assert.Equal($"All categories ({all})", page.InCategory.Text);

        page.InCategory = page.CategoryChoices.Single(c => c.Value == "Inventory");
        Assert.All(page.Catalog, r => Assert.Equal("Inventory", r.Category));
        Assert.Equal($"Inventory ({page.Catalog.Count})", page.InCategory.Text);
        page.FindReport = "ageing";
        Assert.Equal("Stock ageing", Assert.Single(page.Catalog).Name);
        Assert.Null(page.Listed);
        Assert.Equal("Daily sales", page.Report!.Name);
        Assert.True(page.HasTable);

        (page.FindReport, page.InCategory) = (null, page.CategoryChoices[0]);
        Assert.Equal(all, page.Catalog.Count);
        Assert.Same(page.Report, page.Listed);
    });

    [Fact]
    public Task The_main_figures_the_totals_and_the_chart_say_what_the_table_says() => Shop.Run(async shop =>
    {
        var page = await shop.OpenAsync<ReportsViewModel>();
        page.Report = page.Catalog.First(r => r.Definition.Id == ReportId.ArticleSales);
        await Press(page, page.ShowCommand);
        Assert.Equal("Rs 15,500.00", page.Figures.Single(f => f.Title == "Net sales").Value); // 3 x 3,500 and 5,000

        var view = new ReportsView { DataContext = page };
        var window = new Window { Content = view, Left = -20000, Top = 0, Width = 1130, Height = 640, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        await Ui.Settle();
        var (grid, bar) = ((DataGrid)view.FindName("Table"), (ReportTotalsBar)view.FindName("TotalsBar"));
        var column = page.Shown!.Columns.ToList().FindIndex(c => c.Name == "Net sales");
        var total = (TextBlock)bar.Children[column];
        Assert.Equal("15,500.00", total.Text);
        Assert.Equal(grid.Columns[column].ActualWidth, total.Width, 0.5);
        Assert.Equal(1 + grid.Columns.Take(column).Sum(c => c.ActualWidth), Canvas.GetLeft(total), 0.5);
        Assert.Equal(page.Shown.Rows.Count, grid.Items.Count); // the totals are not a row of the table any more

        page.Search = "Oxford";
        await Ui.Settle();
        Assert.Equal("Rs 5,000.00", page.Figures.Single(f => f.Title == "Net sales").Value);
        Assert.False(page.CanChart); // one row
        page.Search = null;

        Assert.True(page.IsTableVisible);
        page.ShowChart = true;
        await Ui.Settle();
        Assert.True(page.IsChartVisible && !page.IsTableVisible && !page.CanShape);
        Assert.Equal([("1001", "10,500.00", 1d), ("1002", "5,000.00", 0.476d)], page.ChartRows!.Select(r => (r.Name, r.Value, Math.Round(r.Length, 3))));

        page.Report = page.Catalog.First(r => r.Definition.Id == ReportId.DailySales);
        await Press(page, page.ShowCommand);
        Assert.Equal((13, 15_500m), (page.ChartPoints!.Count, page.ChartPoints![^1].First));

        page.Report = page.Catalog.First(r => r.Definition.Id == ReportId.InvoiceSales); // a list of bills has no chart
        await Press(page, page.ShowCommand);
        Assert.True(page.IsTableVisible && !page.CanChart);
        window.Close();
    });
}

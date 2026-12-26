using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Desktop.Views.Printing;
using Apex.SolePOS.Hardware.Printing;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.DesktopTests;

/// <summary>The preview before printing: it shows the real pages, chooses the usual printer and saves a PDF.</summary>
public sealed class PrintPreviewTests
{
    private static FlowDocument Document(int paragraphs)
    {
        var document = new FlowDocument { PageWidth = 793.7, PageHeight = 1122.5, ColumnWidth = 700, Background = Brushes.White };
        for (var i = 0; i < paragraphs; i++)
        {
            document.Blocks.Add(new Paragraph(new Run($"Line {i} of the mock voucher")));
        }

        return document;
    }

    private static T Part<T>(PrintPreviewWindow window, string name) => (T)window.FindName(name);

    /// <summary>How many dots of a page are not white.</summary>
    private static int Ink(FixedPage page)
    {
        page.Measure(new System.Windows.Size(page.Width, page.Height));
        page.Arrange(new System.Windows.Rect(0, 0, page.Width, page.Height));
        page.UpdateLayout();
        var picture = new RenderTargetBitmap((int)page.Width, (int)page.Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(page);
        var dots = new int[picture.PixelWidth * picture.PixelHeight];
        picture.CopyPixels(dots, picture.PixelWidth * 4, 0);
        return dots.Count(d => (d & 0xFF) < 128 && ((d >> 24) & 0xFF) == 0xFF);
    }

    [Fact]
    public Task Every_page_is_shown_and_the_windows_printer_is_chosen() => Shop.Run(shop =>
    {
        Outside.Printers = [new InstalledPrinter("Mock office printer", true), new InstalledPrinter("Mock receipt printer", false)];
        var window = new PrintPreviewWindow(PrintPreview.Of("Mock voucher", () => Document(120)), _ => null);
        var pages = ((FixedDocument)Part<DocumentViewer>(window, "Viewer").Document).Pages;
        Assert.True(pages.Count > 1);
        GC.Collect(); // the pages must keep their drawings
        GC.WaitForPendingFinalizers();
        Assert.All(pages, p => Assert.True(Ink(p.Child) > 300, "A page of the preview is empty."));
        Assert.Equal("Mock office printer", Part<ComboBox>(window, "PrinterBox").SelectedItem);

        window = new PrintPreviewWindow(PrintPreview.Of("Mock shift", () => Document(3)) with { Printer = "mock RECEIPT printer" }, _ => null);
        Assert.Equal("Mock receipt printer", Part<ComboBox>(window, "PrinterBox").SelectedItem);
        return Task.CompletedTask;
    });

    [Fact]
    public Task It_prints_the_copies_chosen_and_saves_a_pdf() => Shop.Run(async shop =>
    {
        var recorded = 0;
        Outside.File = Path.Combine(shop.Folder, "voucher.pdf");
        Outside.InWindow = window =>
        {
            Part<ComboBox>((PrintPreviewWindow)window, "CopiesBox").SelectedItem = 2;
            return Outside.Click(window, "Print") ?? Outside.Click(window, "Save as PDF");
        };
        var job = PrintPreview.Of("Mock voucher", () => Document(5)) with { AfterPrint = () => { recorded++; return Task.CompletedTask; } };
        Assert.True(shop.Get<DialogService>().ShowPrintPreview(job));
        await Ui.Settle();
        Assert.Equal(["Mock voucher (1 of 2)", "Mock voucher (2 of 2)"], Outside.Printed.Select(p => p.Title));
        Assert.Equal(1, recorded);
        Assert.StartsWith("%PDF", File.ReadAllText(Outside.File));
    });

    [Fact]
    public Task Closing_the_preview_prints_nothing_and_a_missing_printer_is_explained() => Shop.Run(shop =>
    {
        var job = PrintPreview.Of("Mock voucher", () => Document(5));
        Assert.False(shop.Get<DialogService>().ShowPrintPreview(job));
        Outside.InWindow = window => Outside.Click(window, "Print");
        Assert.False(shop.Get<DialogService>().ShowPrintPreview(job with { Printer = "Mock printer that is gone" }));
        Assert.Empty(Outside.Printed);
        Assert.Contains("not installed", Part<TextBlock>((PrintPreviewWindow)Outside.Windows[^1], "ErrorText").Text);
        return Task.CompletedTask;
    });

    [Fact]
    public void Only_the_preview_opens_the_windows_print_window()
    {
        // The print window of Windows has no preview for desktop programs, so no page may go to it directly.
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "ApexSolePOS.sln")))
        {
            folder = folder.Parent!;
        }

        var pages = Directory.GetFiles(Path.Combine(folder.FullName, "src", "Apex.SolePOS.Desktop", "ViewModels"), "*.cs", SearchOption.AllDirectories);
        Assert.DoesNotContain(pages, f => Regex.IsMatch(File.ReadAllText(f), @"ShowPrintDialog|new PrintDialog|ReceiptOutput\.Print\("));
    }
}

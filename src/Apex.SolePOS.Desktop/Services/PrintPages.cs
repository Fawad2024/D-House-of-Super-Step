using System.IO;
using System.Printing;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Apex.SolePOS.Hardware.Printing;

namespace Apex.SolePOS.Desktop.Services;

public enum PrintPaper
{
    A4 = 0,
    A4Sideways = 1,

    /// <summary>The 80 mm receipt roll.</summary>
    Roll = 2,
}

/// <summary>
/// Something to look at before it is printed. <paramref name="Pages"/> makes the pages anew each time, because the
/// preview, the printer and the PDF each need their own.
/// </summary>
public sealed record PrintPreview(string Title, Func<DocumentPaginator> Pages, PrintPaper Paper = PrintPaper.A4)
{
    /// <summary>The printer chosen in Settings for this kind of document; null = the one Windows uses.</summary>
    public string? Printer { get; init; }

    public bool CanSavePdf { get; init; } = true;

    /// <summary>Saves the PDF in the page's own way (permission and activity log); null = the preview saves its pages.</summary>
    public Func<Task>? SavePdf { get; init; }

    /// <summary>Runs after each printing, for the activity log.</summary>
    public Func<Task>? AfterPrint { get; init; }

    public static PrintPreview Of(string title, Func<FlowDocument> document, PrintPaper paper = PrintPaper.A4) =>
        new(title, () => ((IDocumentPaginatorSource)document()).DocumentPaginator, paper);
}

/// <summary>Sends pages to a Windows printer, and shows them in the preview window.</summary>
public static class PrintPages
{
    public static string Describe(PrintPaper paper) => paper switch
    {
        PrintPaper.A4Sideways => "A4, turned sideways",
        PrintPaper.Roll => "the receipt roll",
        _ => "A4",
    };

    /// <summary>
    /// Prints at once on the printer given; without one the Windows print window asks. Returns false when that window was
    /// closed. Throws <see cref="IOException"/> when the printer is missing or not ready.
    /// </summary>
    public static bool Print(PrintPreview preview, string? printer, int copies = 1)
    {
        ArgumentNullException.ThrowIfNull(preview);
        LocalPrintServer? server = null;
        PrintQueue? queue = null;
        try
        {
            var dialog = new PrintDialog();
            if (!string.IsNullOrWhiteSpace(printer))
            {
                server = new LocalPrintServer();
                queue = PrintQueues.Find(server, printer)
                    ?? throw new IOException($"The printer '{printer}' is not installed on this computer any more. Choose another one.");
                if (queue.IsOffline || queue.IsInError || queue.IsPaperJammed || queue.IsOutOfPaper)
                {
                    throw new IOException($"The printer '{printer}' is not ready (offline, out of paper or jammed).");
                }

                dialog.PrintQueue = queue;
                SetPaper(dialog, preview.Paper);
            }
            else
            {
                SetPaper(dialog, preview.Paper);
                if (WindowsShell.ShowPrintDialog(dialog) != true)
                {
                    return false;
                }

                SetPaper(dialog, preview.Paper);
            }

            for (var copy = 1; copy <= copies; copy++)
            {
                WindowsShell.PrintPages(dialog, preview.Pages(), copies == 1 ? preview.Title : $"{preview.Title} ({copy} of {copies})");
            }

            return true;
        }
        finally
        {
            queue?.Dispose();
            server?.Dispose();
        }
    }

    private static void SetPaper(PrintDialog dialog, PrintPaper paper)
    {
        if (paper == PrintPaper.Roll)
        {
            return; // the roll's own size is set in the printer's driver
        }

        dialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);
        dialog.PrintTicket.PageOrientation = paper == PrintPaper.A4Sideways ? PageOrientation.Landscape : PageOrientation.Portrait;
    }

    /// <summary>The pages for the preview window: drawings, not pictures, so a long document stays light.</summary>
    public static FixedDocument ToFixedDocument(DocumentPaginator pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages is ReportPages report)
        {
            return report.ToFixedDocument();
        }

        pages.ComputePageCount();
        var document = new FixedDocument();
        for (var i = 0; i < pages.PageCount; i++)
        {
            var source = pages.GetPage(i);
            var size = source.Size;
            var page = new FixedPage { Width = size.Width, Height = size.Height, Background = Brushes.White, Tag = source }; // the drawing lives as long as its page
            page.Children.Add(new Rectangle
            {
                Width = size.Width, Height = size.Height,
                Fill = new VisualBrush(source.Visual)
                {
                    Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new System.Windows.Rect(size),
                    ViewportUnits = BrushMappingMode.Absolute, Viewport = new System.Windows.Rect(size),
                },
            });
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }

        return document;
    }
}

/// <summary>The list of printers in a preview window, with the shop's or Windows' usual printer already chosen.</summary>
internal static class PrinterChoice
{
    public const string Ask = "Another printer (Windows print window)";

    /// <summary>Fills the list; <paramref name="preferred"/> is the printer chosen in Settings, or null.</summary>
    public static void Fill(ComboBox box, string? preferred, bool windowsDefault = true)
    {
        var installed = Installed();
        preferred ??= windowsDefault ? installed.FirstOrDefault(p => p.IsDefault)?.Name : null;
        box.Items.Clear();
        foreach (var name in installed.Select(p => p.Name).Append(preferred).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            box.Items.Add(name);
        }

        box.Items.Add(Ask);
        box.SelectedItem = preferred is null ? Ask : box.Items.Cast<string>().First(n => string.Equals(n, preferred, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The printer chosen, or null to ask Windows.</summary>
    public static string? Selected(ComboBox box) => box.SelectedItem is string name && name != Ask ? name : null;

    private static IReadOnlyList<InstalledPrinter> Installed()
    {
        try
        {
            return WindowsShell.Printers();
        }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Serilog.Log.Warning(ex, "The list of printers could not be read");
            return [];
        }
    }
}

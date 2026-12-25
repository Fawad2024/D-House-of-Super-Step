using System.IO;
using System.Printing;
using System.Windows.Controls;
using System.Windows.Media;
using Apex.SolePOS.Application.Labels;
using Apex.SolePOS.Hardware.Printing;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Prints labels through the ordinary Windows printer driver: a dedicated label printer (each label one page of the
/// label's size) or an office printer with A4 label sheets. No printer is needed anywhere else in the program.
/// </summary>
public static class LabelOutput
{
    public static LabelPages Pages(IReadOnlyList<LabelItem> items, LabelSettings settings, string shopName, bool outline = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(settings);
        return new LabelPages([.. items.Select(i => (LabelComposer.Compose(i, settings, shopName), i.Copies))], settings, Logo(), outline);
    }

    public static ImageSource Logo() => ReceiptOutput.Logo();

    /// <summary>The printer set up for this kind of label: the label printer for rolls, the sheet printer for A4 (null = ask).</summary>
    public static string? DefaultPrinter(LabelSettings settings, string? labelPrinter)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Stock == LabelStock.Roll ? labelPrinter : settings.SheetPrinter;
    }

    /// <summary>
    /// Sends the labels to the printer (or asks Windows which one when <paramref name="printer"/> is null). Returns false
    /// when the person closed the Windows print window. A missing or stopped printer gives an <see cref="IOException"/>.
    /// </summary>
    public static bool Print(LabelPages pages, string? printer, string jobName)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var settings = pages.Settings;
        LocalPrintServer? server = null;
        PrintQueue? queue = null;
        try
        {
            PrintDialog dialog;
            if (!string.IsNullOrWhiteSpace(printer))
            {
                server = new LocalPrintServer();
                queue = PrintQueues.Find(server, printer)
                    ?? throw new IOException($"The printer '{printer}' is not installed on this computer any more. Choose it again.");
                if (queue.IsOffline || queue.IsInError || queue.IsPaperJammed || queue.IsOutOfPaper)
                {
                    throw new IOException($"The printer '{printer}' is not ready (offline, out of labels or jammed).");
                }

                dialog = new PrintDialog { PrintQueue = queue };
            }
            else
            {
                dialog = new PrintDialog();
                SetPaper(dialog, pages);
                if (WindowsShell.ShowPrintDialog(dialog) != true)
                {
                    return false;
                }
            }

            SetPaper(dialog, pages);
            WindowsShell.PrintPages(dialog, pages, jobName);
            return true;
        }
        finally
        {
            queue?.Dispose();
            server?.Dispose();
        }
    }

    private static void SetPaper(PrintDialog dialog, LabelPages pages)
    {
        if (pages.Settings.Stock == LabelStock.Roll)
        {
            // The label's own size (label printer drivers accept a custom size; the label gap is the printer's own setting).
            var size = pages.PageSize;
            dialog.PrintTicket.PageMediaSize = new PageMediaSize(size.Width, size.Height);
            dialog.PrintTicket.PageOrientation = PageOrientation.Portrait; // the page is the label as it comes out, width across
        }
        else
        {
            dialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);
            dialog.PrintTicket.PageOrientation = PageOrientation.Portrait;
        }

        dialog.PrintTicket.PageResolution = new PageResolution(pages.Settings.Dpi, pages.Settings.Dpi);
    }
}

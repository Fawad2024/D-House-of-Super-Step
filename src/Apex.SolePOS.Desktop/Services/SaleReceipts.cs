using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Hardware.Printing;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// The shift report for 80 mm receipt printers (about 72 mm printable), and the cash drawer. Sale, return, exchange and
/// payment receipts are drawn by <see cref="ReceiptPages"/>. It prints straight to the receipt printer chosen in Settings,
/// without a dialog; when none is chosen, the Windows print dialog lets the cashier pick one.
/// </summary>
public sealed class SaleReceipts(DisplayTimeZone displayTimeZone, TimeProvider timeProvider)
{
    /// <summary>72 mm at 96 dpi.</summary>
    private const double Width = 272;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public FlowDocument ShiftReport(ShiftReport report, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(report);
        var shift = report.Shift;
        var document = NewDocument();
        Header(document, business);
        document.Blocks.Add(Centred(shift.IsOpen ? "CURRENT SHIFT REPORT" : "SHIFT CLOSING REPORT", 11.5, bold: true, ruled: true));
        var info = Table([1, 1.6]);
        Row(info, "Shift", shift.Number, bold: true);
        Row(info, "Counter", shift.Counter);
        Row(info, "Cashier", shift.Cashier);
        Row(info, "Opened", displayTimeZone.Format(shift.OpenedAtUtc, "dd-MMM-yyyy hh:mm tt"));
        if (shift.ClosedAtUtc is { } closed)
        {
            Row(info, "Closed", displayTimeZone.Format(closed, "dd-MMM-yyyy hh:mm tt"));
            Row(info, "Closed by", shift.ClosedBy ?? string.Empty);
        }

        if (shift.PreviousShift is { } previous)
        {
            Row(info, "Taken over from", previous);
        }

        if (shift.NextShift is { } next)
        {
            Row(info, "Handed over to", next);
        }

        document.Blocks.Add(info);
        document.Blocks.Add(Centred("Cash in the drawer", 10, bold: true));
        var cash = Table([2.2, 1]);
        foreach (var (label, amount) in CashText.DrawerLines(shift.Totals))
        {
            Row(cash, label, (amount < 0 ? "-" : string.Empty) + Money(Math.Abs(amount)));
        }

        Row(cash, "Cash expected", "Rs " + Money(shift.Expected), bold: true);
        if (shift.CountedCash is { } counted)
        {
            Row(cash, "Cash counted", "Rs " + Money(counted), bold: true);
            Row(cash, "Difference", CashText.Difference(shift.Difference ?? 0m), bold: true);
            if (shift.ApprovedBy is { } approver)
            {
                Row(cash, "Approved by", approver);
            }
        }

        if (shift.OpeningDifference is { } opening and not 0)
        {
            Row(cash, "At opening", CashText.Difference(opening));
        }

        document.Blocks.Add(cash);
        if (report.ClosingCount is { } count)
        {
            document.Blocks.Add(Rule());
            document.Blocks.Add(Centred("Cash counted", 10, bold: true));
            var notes = Table([2.2, 1]);
            foreach (var note in count.Notes)
            {
                Row(notes, $"Rs {Money(note.Denomination)} × {note.Quantity}", Money(note.Amount));
            }

            if (count.OtherAmount > 0)
            {
                Row(notes, "Coins and other", Money(count.OtherAmount));
            }

            Row(notes, "Total", "Rs " + Money(count.Total), bold: true);
            document.Blocks.Add(notes);
        }

        document.Blocks.Add(Rule());
        document.Blocks.Add(Centred("Takings", 10, bold: true));
        var takings = Table([2.2, 1]);
        Row(takings, $"Sales ({report.Sales}, {report.Pieces} {(report.Pieces == 1 ? "piece" : "pieces")})", Money(report.SalesTotal));
        if (report.Returns > 0)
        {
            Row(takings, $"Returns ({report.Returns})", "-" + Money(report.ReturnsValue));
        }

        foreach (var payment in report.Payments)
        {
            Row(takings, payment.Method + (payment.Refunded > 0 ? $" (paid back {Money(payment.Refunded)})" : string.Empty), Money(payment.Net));
        }

        document.Blocks.Add(takings);
        if (report.Movements.Count > 0)
        {
            document.Blocks.Add(Rule());
            document.Blocks.Add(Centred("Cash entries", 10, bold: true));
            var entries = Table([2.2, 1]);
            foreach (var movement in report.Movements)
            {
                Row(entries, $"{displayTimeZone.Format(movement.OccurredAtUtc, "hh:mm tt")} {movement.TypeText}", (movement.DrawerEffect < 0 ? "-" : "+") + Money(movement.Amount));
                Row(entries, "   " + movement.Reason + (movement.Reference is { } reference ? $" · {reference}" : string.Empty)
                    + (movement.ApprovedBy is { } by ? $" · approved by {by}" : string.Empty), string.Empty);
            }

            document.Blocks.Add(entries);
        }

        if (!string.IsNullOrWhiteSpace(shift.Notes))
        {
            document.Blocks.Add(new Paragraph(new Run(shift.Notes)) { Margin = new Thickness(0, 4, 0, 0), FontSize = 9.5 });
        }

        document.Blocks.Add(Rule());
        document.Blocks.Add(Centred("Cashier: ____________________", 9.5));
        document.Blocks.Add(Centred("Manager: ____________________", 9.5));
        document.Blocks.Add(Centred($"Printed {displayTimeZone.Format(timeProvider.GetUtcNow().UtcDateTime, "dd-MMM-yyyy hh:mm tt")} · {ProductInfo.EngineName}", 8));
        return document;
    }

    private static FlowDocument NewDocument() => new()
    {
        PageWidth = Width + 8,
        ColumnWidth = Width,
        PagePadding = new Thickness(4),
        FontFamily = new FontFamily("Segoe UI"),
        FontSize = 10.5,
        Foreground = Brushes.Black,
        Background = Brushes.White,
        TextAlignment = TextAlignment.Left,
    };

    private static void Header(FlowDocument document, BusinessProfileDto? business)
    {
        if (System.Windows.Application.Current?.Resources[LogoResources.BusinessLogoKey] is ImageSource logo)
        {
            // Scaled to fit, keeping its shape.
            document.Blocks.Add(new BlockUIContainer(new Image { Source = logo, MaxWidth = 150, MaxHeight = 80, Stretch = Stretch.Uniform }));
        }

        document.Blocks.Add(Centred(business?.BusinessName ?? string.Empty, 14, bold: true));
        foreach (var text in new[] { business?.Address, business?.Phone is { } phone ? "Phone " + phone : null, business?.TaxNumber is { } ntn ? "NTN " + ntn : null })
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                document.Blocks.Add(Centred(text, 9.5));
            }
        }
    }

    /// <summary>
    /// Prints a receipt. With a receipt printer chosen in Settings it prints there at once; otherwise the Windows print
    /// dialog opens. Returns false when the cashier closed the dialog. Throws when the printer fails (the caller shows
    /// the reason; the sale is already saved).
    /// </summary>
    public static bool Print(FlowDocument document, string? receiptPrinter, string title)
    {
        ArgumentNullException.ThrowIfNull(document);
        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        if (!string.IsNullOrWhiteSpace(receiptPrinter))
        {
            using var server = new LocalPrintServer();
            using var queue = PrintQueues.Find(server, receiptPrinter)
                ?? throw new IOException($"The receipt printer '{receiptPrinter}' is not installed on this computer any more. Choose it again in Settings.");
            if (queue.IsOffline || queue.IsInError || queue.IsPaperJammed || queue.IsOutOfPaper)
            {
                throw new IOException($"The receipt printer '{receiptPrinter}' is not ready (offline, out of paper or jammed).");
            }

            WindowsShell.PrintPages(new PrintDialog { PrintQueue = queue }, paginator, title);
            return true;
        }

        var dialog = new PrintDialog();
        if (WindowsShell.ShowPrintDialog(dialog) != true)
        {
            return false;
        }

        WindowsShell.PrintPages(dialog, paginator, title);
        return true;
    }

    /// <summary>Opens the cash drawer connected to the receipt printer, with the command chosen in Settings.</summary>
    public static void OpenCashDrawer(string receiptPrinter, Application.Hardware.CashDrawerCommand command) =>
        RawPrinter.Send(receiptPrinter, Application.Hardware.EscPos.OpenDrawer(command), "Open cash drawer");

    private static string Money(decimal amount) => amount.ToString("#,##0.##", Invariant);

    private static Paragraph Centred(string text, double size, bool bold = false, bool ruled = false)
    {
        var paragraph = new Paragraph(bold ? new Bold(new Run(text)) : new Run(text))
        {
            FontSize = size,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, ruled ? 6 : 0, 0, ruled ? 4 : 1),
        };
        if (ruled)
        {
            paragraph.BorderBrush = Brushes.Black;
            paragraph.BorderThickness = new Thickness(0, 1, 0, 1);
            paragraph.Padding = new Thickness(0, 2, 0, 2);
        }

        return paragraph;
    }

    private static Paragraph Rule() => new() { BorderBrush = Brushes.Black, BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 2, 0, 4), FontSize = 2 };

    private static Table Table(double[] widths)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0) };
        foreach (var width in widths)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(width, GridUnitType.Star) });
        }

        table.RowGroups.Add(new TableRowGroup());
        return table;
    }

    private static void Row(Table table, string label, string value, bool bold = false, double? size = null)
    {
        var row = new TableRow();
        foreach (var (text, right) in new[] { (label, false), (value, true) })
        {
            var paragraph = new Paragraph(bold ? new Bold(new Run(text)) : new Run(text)) { Margin = new Thickness(0, 0, 0, 1) };
            if (size is { } fontSize)
            {
                paragraph.FontSize = fontSize;
            }

            row.Cells.Add(new TableCell(paragraph) { TextAlignment = right ? TextAlignment.Right : TextAlignment.Left });
        }

        table.RowGroups[0].Rows.Add(row);
    }
}

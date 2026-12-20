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
/// The sale receipt for 80 mm receipt printers (about 72 mm printable). It prints straight to the receipt printer chosen
/// in Settings, without a dialog; when none is chosen, the Windows print dialog lets the cashier pick one. Printing
/// always happens after the sale is saved: a printer problem never touches the sale, and the receipt can be printed
/// again.
/// </summary>
public sealed class SaleReceipts(DisplayTimeZone displayTimeZone, TimeProvider timeProvider)
{
    /// <summary>72 mm at 96 dpi.</summary>
    private const double Width = 272;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public FlowDocument Receipt(ReceiptData receipt, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var document = NewDocument();
        Header(document, business);

        document.Blocks.Add(Centred(receipt.IsReprint ? "SALE RECEIPT — REPRINT" : "SALE RECEIPT", 11.5, bold: true, ruled: true));
        var info = Table([1, 1.6]);
        Row(info, "Invoice", receipt.Number, bold: true);
        Row(info, "Date", displayTimeZone.Format(receipt.PostedAtUtc, "dd MMM yyyy hh:mm tt"));
        Row(info, "Cashier", receipt.Cashier);
        if (receipt.Counter is { } counter)
        {
            Row(info, "Counter", counter);
        }

        Row(info, "Customer", receipt.Customer is { } customer ? customer + (receipt.CustomerPhone is { } phone2 ? " · " + phone2 : string.Empty) : "Walk-in customer");
        if (receipt.PriceLevel == SalePriceLevel.Wholesale)
        {
            Row(info, "Prices", "Wholesale");
        }

        document.Blocks.Add(info);
        document.Blocks.Add(Rule());

        var items = Table([2.2, 1]);
        foreach (var line in receipt.Lines)
        {
            Row(items, $"{line.ArticleNumber}  {line.Name}", string.Empty, bold: true);
            Row(items, $"{line.Item}   {line.Quantity} × {Money(line.UnitPrice)}", Money(line.Quantity * line.UnitPrice));
            foreach (var offer in line.Offers)
            {
                Row(items, "   " + offer.Name, "-" + Money(offer.Amount));
            }

            if (line.Discount - line.Offers.Sum(o => o.Amount) is var own and > 0)
            {
                Row(items, "   Discount", "-" + Money(own));
            }
        }

        document.Blocks.Add(items);
        document.Blocks.Add(Rule());

        var totals = Table([2.2, 1]);
        Row(totals, $"Subtotal ({receipt.Pieces} {(receipt.Pieces == 1 ? "piece" : "pieces")})", Money(receipt.Subtotal));
        if (receipt.OfferDiscount > 0)
        {
            Row(totals, "Offers", "-" + Money(receipt.OfferDiscount));
        }

        if (receipt.ItemDiscounts > receipt.OfferDiscount)
        {
            Row(totals, "Item discounts", "-" + Money(receipt.ItemDiscounts - receipt.OfferDiscount));
        }

        if (receipt.BillDiscount > receipt.MembershipDiscount)
        {
            Row(totals, "Bill discount", "-" + Money(receipt.BillDiscount - receipt.MembershipDiscount));
        }

        if (receipt.MembershipDiscount > 0)
        {
            Row(totals, $"Member discount ({receipt.MembershipName})", "-" + Money(receipt.MembershipDiscount));
        }

        Row(totals, "TOTAL", "Rs " + Money(receipt.Total), bold: true, size: 13);
        if (receipt.Tax > 0)
        {
            Row(totals, "Sales tax included", Money(receipt.Tax));
        }

        foreach (var payment in receipt.Payments)
        {
            Row(totals, payment.Method + (string.IsNullOrWhiteSpace(payment.Reference) ? string.Empty : $" ({payment.Reference})"), Money(payment.Amount));
        }

        if (receipt.Change > 0)
        {
            Row(totals, "Change", Money(receipt.Change), bold: true);
        }

        if (receipt.OnCredit > 0)
        {
            Row(totals, "On the customer's account", Money(receipt.OnCredit), bold: true);
        }

        document.Blocks.Add(totals);
        Points(document, ("Points used", -receipt.PointsUsed), ("Points earned", receipt.PointsEarned), receipt.PointsBalance);
        if (!string.IsNullOrWhiteSpace(receipt.Notes))
        {
            document.Blocks.Add(new Paragraph(new Run(receipt.Notes)) { Margin = new Thickness(0, 4, 0, 0), FontSize = 9.5 });
        }

        document.Blocks.Add(Rule());
        if (!string.IsNullOrWhiteSpace(business?.Details.ExchangePolicy))
        {
            document.Blocks.Add(new Paragraph(new Run(business.Details.ExchangePolicy)) { FontSize = 9, Margin = new Thickness(0, 0, 0, 4), TextAlignment = TextAlignment.Center });
        }

        if (!string.IsNullOrWhiteSpace(business?.ReceiptFooter))
        {
            document.Blocks.Add(Centred(business.ReceiptFooter, 10));
        }

        // The invoice number as a barcode: scanned at the returns desk to find the sale at once.
        document.Blocks.Add(InvoiceBarcode(receipt.Number));
        document.Blocks.Add(Centred($"{ProductInfo.EngineName}", 8));
        return document;
    }

    /// <summary>
    /// The return or exchange receipt. It names the original invoice (which is never changed), the pieces brought back
    /// with their condition and reason, and how the value went back: money, customer credit or the new items of an
    /// exchange, which are listed with the difference paid or paid back.
    /// </summary>
    public FlowDocument ReturnReceipt(ReturnReceiptData receipt, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var document = NewDocument();
        Header(document, business);
        var exchange = receipt.NewSale is not null;
        var title = exchange ? "EXCHANGE RECEIPT" : "RETURN RECEIPT";
        document.Blocks.Add(Centred(receipt.IsReprint ? title + " — REPRINT" : title, 11.5, bold: true, ruled: true));
        var info = Table([1, 1.6]);
        if (receipt.ExchangeNumber is { } exchangeNumber)
        {
            Row(info, "Exchange", exchangeNumber, bold: true);
        }

        Row(info, "Return", receipt.Number, bold: !exchange);
        Row(info, "Date", displayTimeZone.Format(receipt.PostedAtUtc, "dd MMM yyyy hh:mm tt"));
        Row(info, "Original invoice", receipt.OriginalNumber);
        Row(info, "Sold on", displayTimeZone.Format(receipt.OriginalPostedAtUtc, "dd MMM yyyy"));
        Row(info, "Cashier", receipt.Cashier);
        Row(info, "Customer", receipt.Customer is { } customer ? customer + (receipt.CustomerPhone is { } phone ? " · " + phone : string.Empty) : "Walk-in customer");
        if (receipt.ApprovedBy is { } approver)
        {
            Row(info, "Approved by", approver);
        }

        document.Blocks.Add(info);
        document.Blocks.Add(Centred("Items returned", 10, bold: true));
        var items = Table([2.2, 1]);
        foreach (var line in receipt.Lines)
        {
            Row(items, $"{line.ArticleNumber}  {line.Name}", string.Empty, bold: true);
            Row(items, $"{line.Item}   × {line.Quantity}", Money(line.Amount));
            Row(items, $"   {line.Condition}" + (line.Reason is { } reason ? $" · {reason}" : string.Empty), string.Empty);
        }

        document.Blocks.Add(items);
        document.Blocks.Add(Rule());
        var totals = Table([2.2, 1]);
        Row(totals, $"Returned ({receipt.Pieces} {(receipt.Pieces == 1 ? "piece" : "pieces")})", "Rs " + Money(receipt.Value), bold: true);
        if (receipt.Tax > 0)
        {
            Row(totals, "Sales tax included", Money(receipt.Tax));
        }

        document.Blocks.Add(totals);
        if (receipt.NewSale is { } sale)
        {
            document.Blocks.Add(Rule());
            document.Blocks.Add(Centred($"New items · invoice {sale.Number}", 10, bold: true));
            var added = Table([2.2, 1]);
            foreach (var line in sale.Lines)
            {
                Row(added, $"{line.ArticleNumber}  {line.Name}", string.Empty, bold: true);
                Row(added, $"{line.Item}   {line.Quantity} × {Money(line.UnitPrice)}", Money(line.Total));
            }

            Row(added, "New items total", "Rs " + Money(sale.Total), bold: true);
            Row(added, "Less returned items", "-" + Money(receipt.ExchangeCredit));
            foreach (var payment in sale.Payments.Where(p => p.Method != SystemPaymentMethods.ExchangeCredit))
            {
                Row(added, "Paid " + payment.Method + (string.IsNullOrWhiteSpace(payment.Reference) ? string.Empty : $" ({payment.Reference})"), Money(payment.Amount));
            }

            if (sale.Change > 0)
            {
                Row(added, "Change", Money(sale.Change), bold: true);
            }

            if (sale.OnCredit > 0)
            {
                Row(added, "On the customer's account", Money(sale.OnCredit), bold: true);
            }

            document.Blocks.Add(added);
        }

        if (receipt.PointsBackValue > 0)
        {
            var points = Table([2.2, 1]);
            Row(points, "Given back as loyalty points", "Rs " + Money(receipt.PointsBackValue), bold: true);
            document.Blocks.Add(points);
        }

        if (receipt.RefundPaid > 0)
        {
            var refund = Table([2.2, 1]);
            Row(refund, receipt.RefundMethod == SystemPaymentMethods.CustomerCredit ? "Added to customer credit" : $"Paid back ({receipt.RefundMethod})",
                "Rs " + Money(receipt.RefundPaid), bold: true, size: 12);
            if (!string.IsNullOrWhiteSpace(receipt.RefundReference))
            {
                Row(refund, "Reference", receipt.RefundReference);
            }

            document.Blocks.Add(Rule());
            document.Blocks.Add(refund);
        }
        else if (exchange && receipt.Difference == 0)
        {
            document.Blocks.Add(Centred("Equal value exchange: nothing paid.", 9.5));
        }

        Points(document, ("Points given back", receipt.PointsBack), ("Points taken back", -receipt.PointsTakenBack), receipt.PointsBalance);

        if (!string.IsNullOrWhiteSpace(receipt.Notes))
        {
            document.Blocks.Add(new Paragraph(new Run(receipt.Notes)) { Margin = new Thickness(0, 4, 0, 0), FontSize = 9.5 });
        }

        document.Blocks.Add(Rule());
        document.Blocks.Add(Centred("Customer signature: ____________________", 9.5));
        if (!string.IsNullOrWhiteSpace(business?.Details.ExchangePolicy))
        {
            document.Blocks.Add(new Paragraph(new Run(business.Details.ExchangePolicy)) { FontSize = 9, Margin = new Thickness(0, 4, 0, 4), TextAlignment = TextAlignment.Center });
        }

        document.Blocks.Add(InvoiceBarcode(receipt.NewSale?.Number ?? receipt.Number));
        document.Blocks.Add(Centred($"{ProductInfo.EngineName}", 8));
        return document;
    }

    /// <summary>
    /// The shift report on the receipt printer: the current shift report while the shift is open, the final closing
    /// report once it is closed. It shows how the expected cash is made up, the count note by note, the difference with
    /// who approved it, the takings by way of payment and every cash entry, with lines for the signatures.
    /// </summary>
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
        Row(info, "Opened", displayTimeZone.Format(shift.OpenedAtUtc, "dd MMM yyyy hh:mm tt"));
        if (shift.ClosedAtUtc is { } closed)
        {
            Row(info, "Closed", displayTimeZone.Format(closed, "dd MMM yyyy hh:mm tt"));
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
        document.Blocks.Add(Centred($"Printed {displayTimeZone.Format(timeProvider.GetUtcNow().UtcDateTime, "dd MMM yyyy hh:mm tt")} · {ProductInfo.EngineName}", 8));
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

    private static BlockUIContainer InvoiceBarcode(string number) =>
        new(new Controls.BarcodeView { Value = number, Width = 230, Height = 70, HorizontalAlignment = HorizontalAlignment.Center }) { Margin = new Thickness(0, 4, 0, 2) };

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

            new PrintDialog { PrintQueue = queue }.PrintDocument(paginator, title);
            return true;
        }

        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        dialog.PrintDocument(paginator, title);
        return true;
    }

    /// <summary>Opens the cash drawer connected to the receipt printer.</summary>
    public static void OpenCashDrawer(string receiptPrinter) => RawPrinter.OpenCashDrawer(receiptPrinter);

    /// <summary>What happened to the customer's loyalty points; nothing when no points moved.</summary>
    private static void Points(FlowDocument document, (string Label, int Points) first, (string Label, int Points) second, int? balance)
    {
        if (balance is not { } left)
        {
            return;
        }

        document.Blocks.Add(Rule());
        var points = Table([2.2, 1]);
        foreach (var (label, change) in new[] { first, second }.Where(p => p.Points != 0))
        {
            Row(points, label, change.ToString("+#,##0;-#,##0", Invariant));
        }

        Row(points, "Points now", left.ToString("#,##0", Invariant), bold: true);
        document.Blocks.Add(points);
    }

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

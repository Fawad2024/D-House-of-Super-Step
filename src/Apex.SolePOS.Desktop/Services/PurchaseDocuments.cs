using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Services;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Printable A4 purchasing documents: the purchase invoice, the supplier payment voucher and the supplier statement.
/// The business logo is scaled uniformly (never cropped or stretched). Printing goes through the Windows print dialog,
/// so any installed printer (or "Microsoft Print to PDF") can be chosen.
/// </summary>
public sealed class PurchaseDocuments(DisplayTimeZone displayTimeZone, TimeProvider timeProvider)
{
    private const double ContentWidth = 700;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Shows the print dialog and prints; false when the user cancelled.</summary>
    public static bool Print(FlowDocument document, string title)
    {
        ArgumentNullException.ThrowIfNull(document);
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        document.PageWidth = dialog.PrintableAreaWidth;
        document.PageHeight = dialog.PrintableAreaHeight;
        document.ColumnWidth = Math.Min(ContentWidth, dialog.PrintableAreaWidth - 96);
        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, title);
        return true;
    }

    public FlowDocument PurchaseInvoice(PurchaseDetails purchase, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(purchase);
        var document = NewDocument();
        Header(document, business, "PURCHASE INVOICE");
        var p = purchase.Summary;
        document.Blocks.Add(TwoColumns(
            [("Supplier", p.Supplier), ("Code", purchase.SupplierCode), ("Phone", purchase.SupplierPhone), ("Address", purchase.SupplierAddress),
                ("NTN", purchase.SupplierTaxNumber)],
            [("Purchase no.", p.Number), ("Supplier bill no.", p.SupplierInvoiceNumber), ("Date", p.Date.ToString("dd MMM yyyy", Invariant)),
                ("Due date", p.DueDate?.ToString("dd MMM yyyy", Invariant)), ("Received into", purchase.Warehouse), ("Goods receipt", p.Receipts)]));

        var table = NewTable([28, 70, 180, 120, 55, 100, 120], 4, 5, 6);
        AddRow(table, Row.Header, "#", "Article", "Name", "Colour / size", "Qty", "Price each", "Value");
        var index = 0;
        foreach (var line in purchase.Lines)
        {
            AddRow(table, Row.Normal, (++index).ToString(Invariant), line.ArticleNumber, line.ProductName, line.Item, line.Quantity.ToString("N0", Invariant),
                Money(line.UnitCost), Money(line.LineTotal));
        }

        AddRow(table, Row.Total, string.Empty, string.Empty, "Total", string.Empty, purchase.Lines.Sum(l => l.Quantity).ToString("N0", Invariant), string.Empty,
            Money(purchase.Subtotal));
        document.Blocks.Add(table);

        var totals = new List<(string, string?)>
        {
            ("Goods", Money(purchase.Subtotal)),
            ("Less discount", Money(purchase.Discount)),
            ("Freight", Money(purchase.Freight)),
            ("Tax", Money(purchase.Tax)),
            ("Total", Money(p.Total)),
            ("Paid and credited", Money(p.Paid)),
            ("Outstanding", Money(p.Outstanding)),
        };
        document.Blocks.Add(Totals(totals));
        if (purchase.Payments.Count > 0)
        {
            document.Blocks.Add(Heading("Payments"));
            var payments = NewTable([110, 110, 150, 160, 140], 4);
            AddRow(payments, Row.Header, "Voucher", "Date", "Paid by", "Reference", "Amount");
            foreach (var payment in purchase.Payments)
            {
                AddRow(payments, Row.Normal, payment.Number ?? string.Empty, payment.Date.ToString("dd MMM yyyy", Invariant), payment.Method, payment.Reference ?? string.Empty,
                    Money(payment.Amount));
            }

            document.Blocks.Add(payments);
        }

        if (!string.IsNullOrWhiteSpace(purchase.Notes))
        {
            document.Blocks.Add(new Paragraph(new Run("Notes: " + purchase.Notes)) { Margin = new Thickness(0, 8, 0, 0) });
        }

        Footer(document, $"Entered by {purchase.EnteredBy ?? "—"} on {displayTimeZone.Format(purchase.PostedAtUtc, "dd MMM yyyy hh:mm tt")}",
            ["Received by", "Checked by", "Approved by"]);
        return document;
    }

    public FlowDocument PaymentVoucher(PaymentVoucher voucher, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(voucher);
        var document = NewDocument();
        Header(document, business, "SUPPLIER PAYMENT VOUCHER");
        var p = voucher.Payment;
        document.Blocks.Add(TwoColumns(
            [("Paid to", p.Supplier), ("Code", voucher.SupplierCode), ("Phone", voucher.SupplierPhone), ("Address", voucher.SupplierAddress)],
            [("Voucher no.", p.Number), ("Date", p.Date.ToString("dd MMM yyyy", Invariant)), ("Paid by", p.Method), ("Reference", p.Reference),
                ("For bill", p.BillNumber ?? "On account")]));
        var amount = new Paragraph { Margin = new Thickness(0, 12, 0, 4), FontSize = 15 };
        amount.Inlines.Add(new Run("Amount: "));
        amount.Inlines.Add(new Bold(new Run(Amounts(p.Amount))));
        document.Blocks.Add(amount);
        document.Blocks.Add(new Paragraph(new Italic(new Run(AmountInWords.Rupees(p.Amount)))) { Margin = new Thickness(0, 0, 0, 10) });
        document.Blocks.Add(Totals(
        [
            ("Balance before", Balance(voucher.BalanceBefore)),
            ("This payment", Money(p.Amount)),
            ("Balance after", Balance(voucher.BalanceAfter)),
        ]));
        if (!string.IsNullOrWhiteSpace(p.Notes))
        {
            document.Blocks.Add(new Paragraph(new Run("Notes: " + p.Notes)) { Margin = new Thickness(0, 8, 0, 0) });
        }

        Footer(document, $"Recorded by {p.EnteredBy ?? "—"} on {displayTimeZone.Format(voucher.PostedAtUtc, "dd MMM yyyy hh:mm tt")}",
            ["Prepared by", "Approved by", "Received by (supplier)"]);
        return document;
    }

    public FlowDocument ExpenseVoucher(ExpenseDetails expense, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(expense);
        var item = expense.Item;
        var document = NewDocument();
        Header(document, business, item.State == ExpenseState.Reversal ? "EXPENSE REVERSAL VOUCHER" : "EXPENSE VOUCHER");
        document.Blocks.Add(TwoColumns(
            [("Paid to", item.Payee), ("Category", item.Category), ("What for", item.Description), ("Branch", item.Branch)],
            [("Voucher no.", item.Number), ("Date", item.Date.ToString("dd MMM yyyy", Invariant)),
                ("Paid by", item.State == ExpenseState.Unpaid ? "Not paid yet" : item.PaidBy + (expense.PaidOn is { } paid && paid != item.Date ? $" on {paid.ToString("dd MMM yyyy", Invariant)}" : string.Empty)),
                ("Reference", expense.PaymentReference ?? expense.Reference)]));
        var amount = new Paragraph { Margin = new Thickness(0, 12, 0, 4), FontSize = 15 };
        amount.Inlines.Add(new Run("Amount: "));
        amount.Inlines.Add(new Bold(new Run(Amounts(item.Amount))));
        document.Blocks.Add(amount);
        document.Blocks.Add(new Paragraph(new Italic(new Run(AmountInWords.Rupees(item.Amount)))) { Margin = new Thickness(0, 0, 0, 10) });
        foreach (var line in new[]
                 {
                     expense.ReversesNumber is { } reverses ? $"This voucher takes back {reverses}." : null,
                     expense.ReversedByNumber is { } reversedBy ? $"REVERSED by {reversedBy}." : null,
                     string.IsNullOrWhiteSpace(expense.Notes) ? null : "Notes: " + expense.Notes,
                     expense.ApprovedBy is { } approvedBy ? "Approved by: " + approvedBy : null,
                 }.OfType<string>())
        {
            document.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0, 4, 0, 0) });
        }

        Footer(document, $"Entered by {item.EnteredBy} on {displayTimeZone.Format(expense.EnteredAtUtc, "dd MMM yyyy hh:mm tt")}", ["Prepared by", "Approved by", "Received by"]);
        return document;
    }

    /// <summary>A payment, receipt, contra, journal or opening balance voucher, with its accounts.</summary>
    public FlowDocument AccountVoucher(VoucherDetails details, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(details);
        var item = details.Item;
        var document = NewDocument();
        Header(document, business, VoucherService.NameOf(item.Kind).ToUpperInvariant() + (item.IsReversal ? " (REVERSAL)" : string.Empty));
        document.Blocks.Add(TwoColumns([("What for", item.Description), ("Party", item.Party), ("Reference", item.Reference)],
            [("Voucher no.", item.Number), ("Date", item.Date.ToString("dd MMM yyyy", Invariant)), ("Journal no.", item.JournalNumber)]));
        var table = NewTable([270, 190, 110, 110], 2, 3);
        AddRow(table, Row.Header, "Account", "Note", "Debit", "Credit");
        foreach (var line in details.Lines)
        {
            AddRow(table, Row.Normal, line.Account, line.Memo ?? string.Empty, line.Debit == 0 ? string.Empty : Money(line.Debit), line.Credit == 0 ? string.Empty : Money(line.Credit));
        }

        AddRow(table, Row.Total, "Total", string.Empty, Money(details.Lines.Sum(l => l.Debit)), Money(details.Lines.Sum(l => l.Credit)));
        document.Blocks.Add(table);
        document.Blocks.Add(new Paragraph(new Italic(new Run(AmountInWords.Rupees(item.Amount)))) { Margin = new Thickness(0, 8, 0, 0) });
        if (item.IsReversed)
        {
            document.Blocks.Add(new Paragraph(new Bold(new Run("This voucher was taken back by a later voucher."))) { Margin = new Thickness(0, 8, 0, 0) });
        }

        Footer(document, $"Entered by {item.EnteredBy}", ["Prepared by", "Approved by", "Received by"]);
        return document;
    }

    public FlowDocument Statement(SupplierStatement statement, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var document = NewDocument();
        Header(document, business, "SUPPLIER STATEMENT");
        var s = statement.Supplier;
        var period = statement.From is { } from ? $"{from:dd MMM yyyy} to {statement.To:dd MMM yyyy}" : $"Up to {statement.To:dd MMM yyyy}";
        document.Blocks.Add(TwoColumns([("Supplier", s.Name), ("Code", s.Code), ("Phone", s.Phone), ("Address", s.Address)],
            [("Period", period), ("Payment terms", s.PaymentTermsDays == 0 ? "On delivery" : $"{s.PaymentTermsDays} days"),
                ("Credit limit", s.CreditLimit is { } limit ? Amounts(limit) : "None")]));
        var table = NewTable([72, 85, 100, 140, 85, 85, 120], 4, 5, 6);
        AddRow(table, Row.Header, "Date", "Number", "Entry", "Details", "Debit", "Credit", "Balance");
        if (statement.From is not null)
        {
            AddRow(table, Row.Normal, string.Empty, string.Empty, "Brought forward", string.Empty, string.Empty, string.Empty, Balance(statement.BroughtForward));
        }

        foreach (var line in statement.Lines)
        {
            AddRow(table, Row.Normal, line.Date.ToString("dd MMM yy", Invariant), line.Number ?? string.Empty, line.KindText, line.Description,
                line.Debit == 0 ? string.Empty : Money(line.Debit), line.Credit == 0 ? string.Empty : Money(line.Credit), Balance(line.Balance));
        }

        document.Blocks.Add(table);
        document.Blocks.Add(Totals([("Closing balance", Balance(statement.ClosingBalance))]));
        document.Blocks.Add(new Paragraph(new Run("Debit reduces what is owed (payments, returns); credit adds to it (bills). \"Advance\" means paid ahead."))
            { FontSize = 10, Foreground = Brushes.DimGray, Margin = new Thickness(0, 8, 0, 0) });
        Footer(document, $"Printed on {displayTimeZone.Format(timeProvider.GetUtcNow().UtcDateTime, "dd MMM yyyy hh:mm tt")}", []);
        return document;
    }

    /// <summary>What a customer bought on credit, returned and paid in a period, with the balance after each.</summary>
    public FlowDocument Statement(CustomerStatement statement, BusinessProfileDto? business)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var document = NewDocument();
        Header(document, business, "CUSTOMER STATEMENT");
        var c = statement.Customer;
        document.Blocks.Add(TwoColumns([("Customer", c.Name), ("Customer ID", c.Code), ("Phone", c.Phone)],
            [("Period", $"{statement.From:dd MMM yyyy} to {statement.To:dd MMM yyyy}"), ("Credit limit", c.CreditLimit > 0 ? Amounts(c.CreditLimit) : "None")]));
        var table = NewTable([75, 115, 100, 170, 75, 75, 90], 4, 5, 6);
        AddRow(table, Row.Header, "Date", "Entry", "Number", "Details", "Added", "Paid", "Balance");
        AddRow(table, Row.Normal, statement.From.ToString("dd MMM yy", Invariant), "Balance before", string.Empty, string.Empty, string.Empty, string.Empty, Owed(statement.BroughtForward));
        foreach (var line in statement.Lines)
        {
            AddRow(table, Row.Normal, line.Date.ToString("dd MMM yy", Invariant), line.Kind, line.Number ?? string.Empty, line.Description,
                line.Change > 0 ? Money(line.Change) : string.Empty, line.Change < 0 ? Money(-line.Change) : string.Empty, Owed(line.Balance));
        }

        document.Blocks.Add(table);
        document.Blocks.Add(Totals([(statement.Closing < 0 ? "In your favour" : "You owe", Amounts(Math.Abs(statement.Closing)))]));
        Footer(document, $"Printed on {displayTimeZone.Format(timeProvider.GetUtcNow().UtcDateTime, "dd MMM yyyy hh:mm tt")}", []);
        return document;

        static string Owed(decimal balance) => balance < 0 ? $"{Money(-balance)} in hand" : Money(balance);
    }

    // ------------------------------------------------------------------ layout helpers

    private static FlowDocument NewDocument() => new()
    {
        PageWidth = 793.7,
        PageHeight = 1122.5,
        ColumnWidth = ContentWidth,
        PagePadding = new Thickness(48),
        FontFamily = new FontFamily("Segoe UI"),
        FontSize = 12,
        Foreground = Brushes.Black,
        Background = Brushes.White,
    };

    private static void Header(FlowDocument document, BusinessProfileDto? business, string title)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 6) };
        table.Columns.Add(new TableColumn { Width = new GridLength(2, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(5, GridUnitType.Star) });
        var group = new TableRowGroup();
        var row = new TableRow();
        var logoCell = new TableCell();
        if (System.Windows.Application.Current?.Resources[LogoResources.BusinessLogoKey] is ImageSource logo)
        {
            // Scaled to fit the box, keeping its shape.
            logoCell.Blocks.Add(new BlockUIContainer(new Image { Source = logo, MaxWidth = 180, MaxHeight = 100, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left }));
        }

        var details = new TableCell { TextAlignment = TextAlignment.Right };
        details.Blocks.Add(new Paragraph(new Bold(new Run(business?.BusinessName ?? string.Empty))) { FontSize = 18, Margin = new Thickness(0) });
        foreach (var text in new[] { business?.Address, business?.Phone is { } phone ? "Phone " + phone : null, business?.TaxNumber is { } ntn ? "NTN " + ntn : null })
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                details.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0), FontSize = 11 });
            }
        }

        row.Cells.Add(logoCell);
        row.Cells.Add(details);
        group.Rows.Add(row);
        table.RowGroups.Add(group);
        document.Blocks.Add(table);
        document.Blocks.Add(new Paragraph(new Bold(new Run(title)))
        {
            FontSize = 16,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 4, 0, 10),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(0, 4, 0, 4),
        });
    }

    private static Table TwoColumns(IEnumerable<(string Label, string? Value)> left, IEnumerable<(string Label, string? Value)> right)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var width in new[] { 95.0, 255, 110, 240 })
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(width / 100, GridUnitType.Star) });
        }

        var group = new TableRowGroup();
        var l = left.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToList();
        var r = right.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToList();
        for (var i = 0; i < Math.Max(l.Count, r.Count); i++)
        {
            var row = new TableRow();
            row.Cells.Add(Cell(i < l.Count ? l[i].Label : string.Empty, muted: true));
            row.Cells.Add(Cell(i < l.Count ? l[i].Value! : string.Empty, bold: i == 0));
            row.Cells.Add(Cell(i < r.Count ? r[i].Label : string.Empty, muted: true));
            row.Cells.Add(Cell(i < r.Count ? r[i].Value! : string.Empty, bold: i == 0));
            group.Rows.Add(row);
        }

        table.RowGroups.Add(group);
        return table;
    }

    private enum Row
    {
        Header,
        Normal,
        Total,
    }

    /// <summary>A bordered table whose columns share the page width in the given proportions; the listed columns hold amounts (right-aligned).</summary>
    private static Table NewTable(IEnumerable<double> widths, params int[] amountColumns)
    {
        var table = new Table
        {
            CellSpacing = 0,
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(0.5),
            Margin = new Thickness(0, 4, 0, 8),
            Tag = amountColumns.ToHashSet(),
        };
        foreach (var width in widths)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(width / 100, GridUnitType.Star) });
        }

        table.RowGroups.Add(new TableRowGroup());
        return table;
    }

    private static void AddRow(Table table, Row kind, params string[] values)
    {
        var amounts = (HashSet<int>)table.Tag;
        var row = new TableRow();
        if (kind != Row.Normal)
        {
            row.Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE));
        }

        for (var i = 0; i < values.Length; i++)
        {
            var cell = Cell(values[i], bold: kind != Row.Normal);
            cell.BorderBrush = Brushes.LightGray;
            cell.BorderThickness = new Thickness(0, 0, 0, 0.5);
            cell.Padding = new Thickness(4, 3, 4, 3);
            if (amounts.Contains(i))
            {
                cell.TextAlignment = TextAlignment.Right;
            }

            row.Cells.Add(cell);
        }

        table.RowGroups[0].Rows.Add(row);
    }

    private static Table Totals(IEnumerable<(string Label, string? Value)> lines)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 4) };
        table.Columns.Add(new TableColumn { Width = new GridLength(4, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1.5, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1.5, GridUnitType.Star) });
        var group = new TableRowGroup();
        foreach (var (label, value) in lines.Where(l => l.Value is not null))
        {
            var row = new TableRow();
            row.Cells.Add(new TableCell());
            row.Cells.Add(Cell(label, muted: true));
            var cell = Cell(value!, bold: label is "Total" or "Outstanding" or "Balance after" or "Closing balance");
            cell.TextAlignment = TextAlignment.Right;
            row.Cells.Add(cell);
            group.Rows.Add(row);
        }

        table.RowGroups.Add(group);
        return table;
    }

    private static Paragraph Heading(string text) => new(new Bold(new Run(text))) { Margin = new Thickness(0, 10, 0, 2), FontSize = 13 };

    private static void Footer(FlowDocument document, string line, IReadOnlyList<string> signatures)
    {
        if (signatures.Count > 0)
        {
            var table = new Table { CellSpacing = 24, Margin = new Thickness(0, 48, 0, 8) };
            var group = new TableRowGroup();
            var row = new TableRow();
            foreach (var signature in signatures)
            {
                table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                var cell = new TableCell(new Paragraph(new Run(signature)) { Margin = new Thickness(0) })
                {
                    BorderBrush = Brushes.Black,
                    BorderThickness = new Thickness(0, 0.75, 0, 0),
                    Padding = new Thickness(0, 4, 0, 0),
                    TextAlignment = TextAlignment.Center,
                };
                row.Cells.Add(cell);
            }

            group.Rows.Add(row);
            table.RowGroups.Add(group);
            document.Blocks.Add(table);
        }

        document.Blocks.Add(new Paragraph(new Run(line)) { FontSize = 10, Foreground = Brushes.DimGray, Margin = new Thickness(0, 12, 0, 0) });
    }

    private static TableCell Cell(string text, bool bold = false, bool muted = false)
    {
        Inline run = new Run(text);
        if (bold)
        {
            run = new Bold(run);
        }

        var paragraph = new Paragraph(run) { Margin = new Thickness(0, 1, 0, 1) };
        if (muted)
        {
            paragraph.Foreground = Brushes.DimGray;
        }

        return new TableCell(paragraph) { Padding = new Thickness(0, 1, 6, 1) };
    }

    private static string Money(decimal? amount) => amount is { } value ? value.ToString("#,##0.00", Invariant) : "—";

    private static string Amounts(decimal amount) => "Rs " + amount.ToString("#,##0.00", Invariant);

    private static string Balance(decimal balance) => balance switch
    {
        > 0 => $"{balance.ToString("#,##0.00", Invariant)} owed",
        < 0 => $"{(-balance).ToString("#,##0.00", Invariant)} advance",
        _ => "0.00",
    };
}

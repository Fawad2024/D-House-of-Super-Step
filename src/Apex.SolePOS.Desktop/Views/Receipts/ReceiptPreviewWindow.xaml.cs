using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Desktop.Services;
using Serilog;

namespace Apex.SolePOS.Desktop.Views.Receipts;

/// <summary>
/// Shows a receipt, invoice or voucher exactly as it prints, on the paper chosen here (58 or 80 mm roll, A4 or A5). Print
/// sends it to the printer chosen here (or asks Windows) in as many copies as chosen; Save as PDF keeps the colour logo
/// and the software support link. Reprints are already written in the activity log when the receipt was loaded.
/// </summary>
public partial class ReceiptPreviewWindow
{
    private const string AskPrinter = "Choose when printing";

    private readonly ReceiptDocument _receipt;
    private readonly ReceiptSettings _settings;
    private readonly string? _receiptPrinter;
    private readonly Func<string, string?> _pickPdf;
    private readonly IReadOnlyList<string> _printers;
    private bool _ready;

    public ReceiptPreviewWindow(ReceiptDocument receipt, ReceiptSettings settings, string? receiptPrinter, IReadOnlyList<string> printers, Func<string, string?> pickPdf)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(settings);
        (_receipt, _settings, _receiptPrinter, _printers, _pickPdf) = (receipt, settings, receiptPrinter, printers, pickPdf);
        InitializeComponent();
        Title = $"{receipt.Heading} {receipt.Number} — print preview";
        Heading.Text = $"{receipt.Heading} · {receipt.Number}";
        foreach (var paper in Enum.GetValues<ReceiptPaper>())
        {
            PaperBox.Items.Add(new ComboBoxItem { Content = ReceiptSettings.Describe(paper), Tag = paper });
        }

        for (var copies = 1; copies <= ReceiptSettings.MaxCopies; copies++)
        {
            CopiesBox.Items.Add(copies);
        }

        CopiesBox.SelectedItem = settings.Copies;
        _ready = true;
        SelectPaper(ReceiptOutput.PaperFor(receipt, settings));
        Loaded += (_, _) => Fit();
    }

    /// <summary>A message for the page that opened the window (e.g. "Receipt S-… printed again."), or null.</summary>
    public string? Outcome { get; private set; }

    private ReceiptPaper Paper => PaperBox.SelectedItem is ComboBoxItem { Tag: ReceiptPaper paper } ? paper : ReceiptOutput.PaperFor(_receipt, _settings);

    private void SelectPaper(ReceiptPaper paper) =>
        PaperBox.SelectedItem = PaperBox.Items.Cast<ComboBoxItem>().First(i => (ReceiptPaper)i.Tag == paper);

    private void OnPaperChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        // The printer of this kind of paper, when one is set up for it.
        var paper = Paper;
        var printer = ReceiptOutput.DefaultPrinter(paper, _settings, _receiptPrinter);
        PrinterBox.Items.Clear();
        PrinterBox.Items.Add(AskPrinter);
        foreach (var name in _printers.Append(printer).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            PrinterBox.Items.Add(name);
        }

        PrinterBox.SelectedItem = printer is null ? AskPrinter : PrinterBox.Items.Cast<object>().First(i => string.Equals(i as string, printer, StringComparison.OrdinalIgnoreCase));
        var pages = ReceiptOutput.Pages(_receipt, _settings, paper);
        Pages.Text = ReceiptSettings.IsRoll(paper)
            ? $"{ReceiptSettings.Describe(paper)}, {pages.SizeOf(0).Height * 25.4 / 96:0} mm long{(pages.PageCount > 1 ? $" in {pages.PageCount} parts" : string.Empty)}"
            : $"{pages.PageCount} {(pages.PageCount == 1 ? "page" : "pages")} of {(paper == ReceiptPaper.A5 ? "A5" : "A4")}";
        Viewer.Document = pages.ToFixedDocument();
        Fit();
    }

    /// <summary>A roll at a size that reads like the paper; a sheet across the window.</summary>
    private void Fit()
    {
        if (ReceiptSettings.IsRoll(Paper))
        {
            Viewer.Zoom = 150;
        }
        else
        {
            Viewer.FitToWidth();
        }
    }

    private void Show(string? error, string? done)
    {
        (ErrorText.Text, ErrorPanel.Visibility) = (error ?? string.Empty, error is null ? Visibility.Collapsed : Visibility.Visible);
        (DoneText.Text, DonePanel.Visibility) = (done ?? string.Empty, done is null ? Visibility.Collapsed : Visibility.Visible);
    }

    private void Print()
    {
        var printer = PrinterBox.SelectedItem as string is { } name && name != AskPrinter ? name : null;
        var copies = CopiesBox.SelectedItem is int count ? count : 1;
        try
        {
            if (ReceiptOutput.Print(_receipt, _settings, Paper, printer, copies))
            {
                Outcome = $"{_receipt.Title.ToLowerInvariant() switch { var t => char.ToUpperInvariant(t[0]) + t[1..] }} {_receipt.Number} printed{(copies > 1 ? $" ({copies} copies)" : string.Empty)}.";
                Show(null, Outcome);
            }
        }
        catch (AppValidationException ex)
        {
            Show(ex.Message, null);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Printing.PrintSystemException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "{Title} {Number} did not print", _receipt.Title, _receipt.Number);
            Show($"It did not print: {ex.Message} Check the printer, or choose another one, and try again.", null);
        }
    }

    private void OnPrint(object sender, RoutedEventArgs e) => Print();

    private void OnPrintCommand(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        Print();
    }

    private void OnPdf(object sender, RoutedEventArgs e)
    {
        if (_pickPdf(ReceiptOutput.FileName(_receipt)) is not { } path)
        {
            return;
        }

        try
        {
            File.WriteAllBytes(path, ReceiptOutput.Pdf(_receipt, _settings, Paper));
            Outcome = $"Saved as {Path.GetFileName(path)}.";
            Show(null, Outcome);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "The PDF of {Number} could not be saved", _receipt.Number);
            Show("The PDF could not be saved there. Choose another folder, or close the file if it is open in another program.", null);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

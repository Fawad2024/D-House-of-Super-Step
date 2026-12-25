using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Hardware;
using Apex.SolePOS.Application.Labels;
using Apex.SolePOS.Hardware.Printing;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Device checks offered in setup and Settings: test prints through the Windows driver, an optional ESC/POS test,
/// a test label, and opening the cash drawer. Each throws <see cref="IOException"/> with a plain message when the
/// device is missing or not ready; nothing else depends on them.
/// </summary>
public sealed class DeviceTester(DisplayTimeZone displayTimeZone, TimeProvider timeProvider)
{
    /// <summary>Prints a short test page (logo, shop name, date and time) on <paramref name="printerName"/>.</summary>
    /// <param name="narrow">True for receipt and label printers (about 72 mm printable width), false for A4.</param>
    public void PrintTestPage(string printerName, string businessName, bool narrow)
    {
        using var server = new LocalPrintServer();
        using var queue = PrintQueues.Find(server, printerName)
            ?? throw new IOException($"The printer '{printerName}' is not installed on this computer any more.");

        // 72 mm at 96 dpi is about 272 device-independent pixels.
        var width = narrow ? 272.0 : 700.0;
        var document = new FlowDocument
        {
            PageWidth = width + 8,
            ColumnWidth = width,
            PagePadding = new Thickness(narrow ? 4 : 48),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = narrow ? 11 : 13,
            TextAlignment = TextAlignment.Center,
        };
        if (System.Windows.Application.Current.Resources[LogoResources.BusinessLogoKey] is ImageSource logo)
        {
            var logoWidth = narrow ? 160 : 220;
            document.Blocks.Add(new BlockUIContainer(new Image { Source = logo, Width = logoWidth, Stretch = Stretch.Uniform }));
        }

        document.Blocks.Add(new Paragraph(new Bold(new Run(businessName))) { FontSize = narrow ? 14 : 18, Margin = new Thickness(0, 8, 0, 4) });
        document.Blocks.Add(new Paragraph(new Run("Printer test page")) { Margin = new Thickness(0) });
        document.Blocks.Add(new Paragraph(new Run(printerName)) { Margin = new Thickness(0, 2, 0, 2) });
        document.Blocks.Add(new Paragraph(new Run(displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).ToString("dd-MMM-yyyy, hh:mm tt")))
            { Margin = new Thickness(0, 0, 0, 8) });
        document.Blocks.Add(new Paragraph(new Run("If you can read this, the printer works.")) { Margin = new Thickness(0, 0, 0, 12) });

        var dialog = new PrintDialog { PrintQueue = queue };
        WindowsShell.PrintPages(dialog, ((IDocumentPaginatorSource)document).DocumentPaginator, $"{ProductInfo.EngineName} test page");
    }

    /// <summary>Opens the cash drawer connected to the receipt printer, with the chosen command.</summary>
    public static void OpenCashDrawer(string receiptPrinterName, CashDrawerCommand command = CashDrawerCommand.Pin2) =>
        RawPrinter.Send(receiptPrinterName, EscPos.OpenDrawer(command), "Open cash drawer");

    /// <summary>A few lines in plain ESC/POS, then a cut: shows whether the printer understands ESC/POS.</summary>
    public void PrintEscPosTest(string printerName, string businessName) =>
        RawPrinter.Send(printerName, EscPos.TestPage(businessName,
            displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime).ToString("dd-MMM-yyyy, hh:mm tt", System.Globalization.CultureInfo.InvariantCulture)),
            "ESC/POS test");

    /// <summary>One sample label (article TEST, size 38) with the shop's label setup, barcode included.</summary>
    public static void PrintTestLabel(string printerName, LabelSettings settings, string businessName)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var sample = new LabelItem(Guid.Empty, Guid.Empty, "TEST", "Label printer test", "38", "Black", 0m, "TEST-LABEL-38", null, null, 0);
        var single = settings with { Stock = LabelStock.Roll, Code = settings.Code == LabelCode.None ? LabelCode.Barcode : settings.Code, SkuAsBarcode = true };
        LabelOutput.Print(LabelOutput.Pages([sample], single, businessName), printerName, "Label printer test");
    }
}

using System.IO;
using System.Printing;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Hardware.Printing;
using Apex.SolePOS.Reporting.Branding;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Prints receipts, invoices and vouchers, and makes their PDF files. A receipt roll goes to the receipt printer of the
/// till; an A4 or A5 invoice to the invoice printer chosen in Settings; when none is chosen the Windows print dialog asks.
/// Printing always happens after the document is saved: a missing or failing printer never stops a sale.
/// </summary>
public sealed class ReceiptOutput(DisplayTimeZone displayTimeZone, WindowsPrinterCatalog printers, UiLanguage language)
{
    private static readonly Lazy<BitmapSource> OfficialLogo = new(() =>
    {
        // The official logo, only scaled down for printing (never cropped or recoloured).
        using var stream = BrandLogo.OpenRead();
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.DecodePixelWidth = 900;
        image.EndInit();
        image.Freeze();
        return image;
    });

    public string Time(DateTime utc) => displayTimeZone.Format(utc, Domain.Common.DateFormats.DateTime);

    public ReceiptDocument Sale(ReceiptData receipt) => Localize(ReceiptComposer.Sale(receipt, Time));

    public ReceiptDocument Return(ReturnReceiptData receipt) => Localize(ReceiptComposer.Return(receipt, Time));

    public ReceiptDocument CustomerPayment(CustomerPaymentReceipt receipt) => Localize(ReceiptComposer.CustomerPayment(receipt, Time));

    public ReceiptDocument SupplierPayment(PaymentVoucher voucher, bool isReprint) => Localize(ReceiptComposer.SupplierPayment(voucher, Time, isReprint));

    /// <summary>With Urdu on, the title and main labels are printed in English and Urdu (the receipt is drawn as a picture, so Urdu prints on any printer).</summary>
    private ReceiptDocument Localize(ReceiptDocument receipt) => language.IsUrdu ? Application.Localization.UrduText.Bilingual(receipt) : receipt;

    /// <summary>The paper a document prints on by default: the receipt paper, but a supplier's voucher always on a sheet.</summary>
    public static ReceiptPaper PaperFor(ReceiptDocument receipt, ReceiptSettings settings)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(settings);
        return receipt.Kind == ReceiptKind.SupplierPayment && ReceiptSettings.IsRoll(settings.Paper) ? ReceiptPaper.A4 : settings.Paper;
    }

    /// <summary>The shop's logo: the owner's own when one was chosen, otherwise the official logo in full quality.</summary>
    public static ImageSource Logo()
    {
        var resources = System.Windows.Application.Current?.Resources;
        var current = resources?[LogoResources.BusinessLogoKey] as ImageSource;
        return current is null || ReferenceEquals(current, resources![LogoResources.OfficialLogoKey]) ? OfficialLogo.Value : current;
    }

    public static ReceiptPages Pages(ReceiptDocument receipt, ReceiptSettings settings, ReceiptPaper paper, bool forPdf = false) =>
        new(receipt, paper, settings, Logo(), forPdf);

    public IReadOnlyList<string> Printers()
    {
        try
        {
            return [.. printers.GetInstalledPrinters().Select(p => p.Name)];
        }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Serilog.Log.Warning(ex, "The list of printers could not be read");
            return [];
        }
    }

    /// <summary>The printer a paper goes to when nobody chooses: the till's receipt printer or the invoice printer.</summary>
    public static string? DefaultPrinter(ReceiptPaper paper, ReceiptSettings settings, string? receiptPrinter)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ReceiptSettings.IsRoll(paper) ? receiptPrinter : settings.DocumentPrinter;
    }

    /// <summary>
    /// Prints the copies chosen in Settings on the default printer of the paper. Returns false when the Windows print
    /// dialog was closed. Throws <see cref="IOException"/> when the printer is missing or not ready.
    /// </summary>
    public static bool Print(ReceiptDocument receipt, ReceiptSettings settings, string? receiptPrinter)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var paper = PaperFor(receipt, settings);
        return Print(receipt, settings, paper, DefaultPrinter(paper, settings, receiptPrinter), settings.Copies);
    }

    /// <summary>Prints on the paper and printer given; with no printer the Windows print dialog asks once for all copies.</summary>
    public static bool Print(ReceiptDocument receipt, ReceiptSettings settings, ReceiptPaper paper, string? printer, int copies)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(settings);
        if (copies is < 1 or > ReceiptSettings.MaxCopies)
        {
            throw new AppValidationException($"Print from 1 to {ReceiptSettings.MaxCopies} copies.");
        }

        var pages = Pages(receipt, settings, paper);
        PrintDialog dialog;
        LocalPrintServer? server = null;
        PrintQueue? queue = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(printer))
            {
                server = new LocalPrintServer();
                queue = PrintQueues.Find(server, printer)
                    ?? throw new IOException($"The printer '{printer}' is not installed on this computer any more. Choose it again in Settings.");
                if (queue.IsOffline || queue.IsInError || queue.IsPaperJammed || queue.IsOutOfPaper)
                {
                    throw new IOException($"The printer '{printer}' is not ready (offline, out of paper or jammed).");
                }

                dialog = new PrintDialog { PrintQueue = queue };
            }
            else
            {
                dialog = new PrintDialog();
                if (!ReceiptSettings.IsRoll(paper))
                {
                    dialog.PrintTicket.PageMediaSize = new PageMediaSize(paper == ReceiptPaper.A5 ? PageMediaSizeName.ISOA5 : PageMediaSizeName.ISOA4);
                }

                if (WindowsShell.ShowPrintDialog(dialog) != true)
                {
                    return false;
                }
            }

            if (!ReceiptSettings.IsRoll(paper))
            {
                dialog.PrintTicket.PageMediaSize = new PageMediaSize(paper == ReceiptPaper.A5 ? PageMediaSizeName.ISOA5 : PageMediaSizeName.ISOA4);
                dialog.PrintTicket.PageOrientation = PageOrientation.Portrait;
            }

            // Each copy is its own print job, so a receipt printer cuts the paper between them.
            for (var copy = 1; copy <= copies; copy++)
            {
                WindowsShell.PrintPages(dialog, pages, copies == 1 ? $"{receipt.Title} {receipt.Number}" : $"{receipt.Title} {receipt.Number} ({copy} of {copies})");
            }

            return true;
        }
        finally
        {
            queue?.Dispose();
            server?.Dispose();
        }
    }

    /// <summary>The document as a PDF file: the logo in colour and a link to software support.</summary>
    public static byte[] Pdf(ReceiptDocument receipt, ReceiptSettings settings, ReceiptPaper paper) => PdfFiles.Receipt(Pages(receipt, settings, paper, forPdf: true));

    /// <summary>A file name for the PDF: "Sale receipt S-2612-000001.pdf".</summary>
    public static string FileName(ReceiptDocument receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var title = receipt.Title.Length > 1 ? receipt.Title[0] + receipt.Title[1..].ToLowerInvariant() : receipt.Title;
        var name = $"{title} {receipt.Number}.pdf";
        return string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
    }
}

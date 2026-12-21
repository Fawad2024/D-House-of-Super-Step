using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>One page of a PDF as a picture: its size on paper in points (1/72 inch) and its pixels as red, green, blue.</summary>
public sealed record PdfPage(double WidthPoints, double HeightPoints, int PixelWidth, int PixelHeight, byte[] Rgb)
{
    /// <summary>Clickable web links: areas in points from the top-left corner of the page.</summary>
    public IReadOnlyList<(Rect Area, string Uri)> Links { get; init; } = [];
}

/// <summary>
/// Saves the documents the application prints (receipts, statements) as PDF files that look exactly like the printed
/// paper, the logo included. Each page is a sharp picture, so no PDF library and no fonts are needed.
/// </summary>
public static class PdfFiles
{
    private const double DipPerInch = 96;
    private const double ReceiptDpi = 220;
    private const double PageDpi = 160;

    /// <summary>The longest receipt on one page, in device-independent pixels (about 1 metre of paper).</summary>
    private const double LongestReceipt = 4_000;

    /// <summary>White paper left below the last line of a receipt.</summary>
    private const double ReceiptMargin = 12;

    /// <summary>A receipt: one long page (more only when it is longer than a metre), cut where the text ends.</summary>
    public static byte[] Receipt(FlowDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.PageHeight = LongestReceipt;
        return Write(document, ReceiptDpi, cut: true);
    }

    /// <summary>An A4 document.</summary>
    public static byte[] Document(FlowDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Write(document, PageDpi, cut: false);
    }

    /// <summary>
    /// A receipt or invoice drawn by <see cref="ReceiptPages"/>: a receipt roll sharper (it is narrow), a sheet like a
    /// document. The software support line is a link that opens WhatsApp.
    /// </summary>
    public static byte[] Receipt(ReceiptPages pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        return Write(pages, Application.Receipts.ReceiptSettings.IsRoll(pages.Paper) ? ReceiptDpi : PageDpi, cut: false);
    }

    /// <summary>Pages made by a paginator of their own (a report with its heading and footer on every page).</summary>
    public static byte[] Document(DocumentPaginator paginator)
    {
        ArgumentNullException.ThrowIfNull(paginator);
        return Write(paginator, PageDpi, cut: false);
    }

    private static byte[] Write(FlowDocument document, double dpi, bool cut)
    {
        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        paginator.PageSize = new Size(document.PageWidth, document.PageHeight);
        return Write(paginator, dpi, cut);
    }

    private static byte[] Write(DocumentPaginator paginator, double dpi, bool cut)
    {
        paginator.ComputePageCount();
        var pages = new List<PdfPage>();
        for (var i = 0; i < paginator.PageCount; i++)
        {
            using var page = paginator.GetPage(i);
            var drawn = Draw(page.Visual, page.Size.Width, page.Size.Height, dpi);
            if (paginator is IPageLinks linked)
            {
                const double PointsPerDip = 72 / DipPerInch;
                drawn = drawn with
                {
                    Links = [.. linked.LinksOn(i).Select(l => (new Rect(l.Area.X * PointsPerDip, l.Area.Y * PointsPerDip, l.Area.Width * PointsPerDip, l.Area.Height * PointsPerDip), l.Uri))],
                };
            }

            pages.Add(cut ? Cut(drawn, (int)Math.Ceiling(ReceiptMargin * dpi / DipPerInch)) : drawn);
        }

        using var file = new MemoryStream();
        Write(file, pages);
        return file.ToArray();
    }

    private static PdfPage Draw(Visual visual, double width, double height, double dpi)
    {
        var scale = dpi / DipPerInch;
        var (pixelWidth, pixelHeight) = ((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale));
        var paper = new DrawingVisual();
        using (var drawing = paper.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
        }

        var picture = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);
        picture.Render(paper);
        picture.Render(visual);
        var rgb = new FormatConvertedBitmap(picture, PixelFormats.Rgb24, null, 0);
        var bytes = new byte[pixelWidth * 3 * pixelHeight];
        rgb.CopyPixels(bytes, pixelWidth * 3, 0);
        return new PdfPage(width * 72 / DipPerInch, height * 72 / DipPerInch, pixelWidth, pixelHeight, bytes);
    }

    /// <summary>The page without the white paper below the last line, except a margin.</summary>
    public static PdfPage Cut(PdfPage page, int marginPixels)
    {
        ArgumentNullException.ThrowIfNull(page);
        var last = page.Rgb.AsSpan().LastIndexOfAnyExceptInRange((byte)250, (byte)255);
        var rows = Math.Min(page.PixelHeight, (last < 0 ? 0 : (last / (page.PixelWidth * 3)) + 1) + marginPixels);
        return page with { HeightPoints = page.HeightPoints * rows / page.PixelHeight, PixelHeight = rows, Rgb = page.Rgb[..(rows * page.PixelWidth * 3)] };
    }

    /// <summary>Writes a PDF 1.4 file with one picture on each page.</summary>
    public static void Write(Stream destination, IReadOnlyList<PdfPage> pages)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentOutOfRangeException.ThrowIfZero(pages.Count);
        var offsets = new List<long>();
        long position = 0;

        void Raw(ReadOnlySpan<byte> bytes)
        {
            destination.Write(bytes);
            position += bytes.Length;
        }

        void Text(FormattableString text) => Raw(Encoding.Latin1.GetBytes(text.ToString(CultureInfo.InvariantCulture)));

        void Object(FormattableString dictionary, byte[]? stream = null)
        {
            offsets.Add(position);
            Text($"{offsets.Count} 0 obj\n");
            Text(dictionary);
            if (stream is not null)
            {
                Text($"\nstream\n");
                Raw(stream);
                Text($"\nendstream");
            }

            Text($"\nendobj\n");
        }

        // 1 = catalogue, 2 = list of pages, then for each page: the page, its drawing, its picture and one object per link.
        var firsts = new int[pages.Count];
        for (int i = 0, next = 3; i < pages.Count; next += 3 + pages[i].Links.Count, i++)
        {
            firsts[i] = next;
        }

        Text($"%PDF-1.4\n");
        Raw([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        Object($"<< /Type /Catalog /Pages 2 0 R >>");
        Object($"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(' ', firsts.Select(f => $"{f} 0 R"))}] >>");
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            if (page.Rgb.Length != page.PixelWidth * page.PixelHeight * 3)
            {
                throw new ArgumentException("The picture does not have the size it says.", nameof(pages));
            }

            var first = firsts[i];
            var annotations = page.Links.Count == 0
                ? string.Empty
                : $" /Annots [{string.Join(' ', page.Links.Select((_, k) => $"{first + 3 + k} 0 R"))}]";
            Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {page.WidthPoints:0.##} {page.HeightPoints:0.##}] /Resources << /XObject << /P {first + 2} 0 R >> >> /Contents {first + 1} 0 R{annotations} >>");
            var drawing = Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture, $"q {page.WidthPoints:0.##} 0 0 {page.HeightPoints:0.##} 0 0 cm /P Do Q"));
            Object($"<< /Length {drawing.Length} >>", drawing);
            var picture = Compress(page.Rgb);
            Object($"<< /Type /XObject /Subtype /Image /Width {page.PixelWidth} /Height {page.PixelHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {picture.Length} >>",
                picture);
            foreach (var (area, uri) in page.Links)
            {
                // PDF measures from the bottom-left corner.
                var bottom = page.HeightPoints - area.Bottom;
                Object($"<< /Type /Annot /Subtype /Link /Rect [{area.Left:0.##} {bottom:0.##} {area.Right:0.##} {bottom + area.Height:0.##}] /Border [0 0 0] /A << /S /URI /URI ({PdfString(uri)}) >> >>");
            }
        }

        var table = position;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Text($"{offset:0000000000} 00000 n \n");
        }

        Text($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
    }

    /// <summary>Text inside a PDF string: brackets and backslashes escaped, only printable ASCII.</summary>
    private static string PdfString(string text) =>
        string.Concat(text.Where(c => c is >= ' ' and <= '~').Select(c => c is '(' or ')' or '\\' ? "\\" + c : c.ToString()));

    private static byte[] Compress(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return buffer.ToArray();
    }
}

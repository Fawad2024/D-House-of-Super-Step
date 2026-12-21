using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Apex.SolePOS.Application.Labels;
using Size = System.Windows.Size;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Shoe box labels drawn for the preview and the printer: one label per page on a roll, or a grid of labels on A4 sheets.
/// Article number and size are the largest text. Bars and QR modules are whole printer dots (from the setup's dots per
/// inch), so a 203 dpi thermal head prints every bar the same width and scanners read them. Text and bars are black;
/// the logo is in colour on sheets and turned into black dots on rolls (the stored logo is never changed).
/// </summary>
public sealed class LabelPages : DocumentPaginator
{
    private const double DipPerMm = 96 / 25.4;
    private static readonly Brush Black = Brushes.Black;
    private static readonly Typeface Regular = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface Digits = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Pen Outline = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), 0.5));

    private readonly IReadOnlyList<(LabelContent Content, int Copies)> _labels;
    private readonly int[] _firstLabel;
    private readonly LabelSettings _settings;
    private readonly ImageSource? _logo;
    private readonly bool _outline;
    private readonly LabelSheetGrid _grid;
    private readonly Dictionary<int, Drawing> _drawn = [];

    /// <param name="labels">Each label's content and how many of it to print, in printing order.</param>
    /// <param name="outline">Draw the edge of each label (for the preview only: sheets are already cut).</param>
    public LabelPages(IReadOnlyList<(LabelContent Content, int Copies)> labels, LabelSettings settings, ImageSource? logo, bool outline = false)
    {
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(settings);
        (_labels, _settings, _outline) = (labels, settings, outline);
        _grid = settings.Grid();
        _logo = logo is null || !settings.ShowLogo ? null
            : settings.Stock == LabelStock.Roll ? ReceiptPages.ThermalLogo(logo, (double)Math.Min(settings.WidthMm, settings.HeightMm) * 0.3 * DipPerMm) : logo;
        _firstLabel = new int[labels.Count + 1];
        for (var i = 0; i < labels.Count; i++)
        {
            _firstLabel[i + 1] = _firstLabel[i] + Math.Max(0, labels[i].Copies);
        }
    }

    /// <summary>All labels, copies included.</summary>
    public int LabelCount => _firstLabel[^1];

    public LabelSettings Settings => _settings;

    public override bool IsPageCountValid => true;

    public override int PageCount => _settings.Stock == LabelStock.Roll ? LabelCount
        : _grid.PerSheet == 0 ? 0 : (LabelCount + _grid.PerSheet - 1) / _grid.PerSheet;

    public override Size PageSize
    {
        get => PageSizeOf();
        set { }
    }

    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        if (pageNumber < 0 || pageNumber >= PageCount)
        {
            return DocumentPage.Missing;
        }

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, _settings.Stock == LabelStock.Roll ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        RenderOptions.SetEdgeMode(visual, EdgeMode.Aliased);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawDrawing(DrawPage(pageNumber));
        }

        var box = new Rect(PageSizeOf());
        return new DocumentPage(visual, box.Size, box, box);
    }

    /// <summary>The pages for the preview (at most <paramref name="maxPages"/>, so a long job opens quickly).</summary>
    public FixedDocument ToFixedDocument(int maxPages = 60)
    {
        var document = new FixedDocument();
        var size = PageSizeOf();
        for (var i = 0; i < Math.Min(PageCount, maxPages); i++)
        {
            var page = new FixedPage { Width = size.Width, Height = size.Height, Background = Brushes.White };
            var image = new DrawingImage(DrawPage(i));
            image.Freeze();
            var picture = new Image { Source = image, Width = size.Width, Height = size.Height, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
            RenderOptions.SetEdgeMode(picture, EdgeMode.Aliased);
            page.Children.Add(picture);
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }

        return document;
    }

    /// <summary>One label drawn at its own size, for the preview of the chosen item.</summary>
    public static Drawing DrawSingle(LabelContent content, LabelSettings settings, ImageSource? logo, bool outline = true) =>
        new LabelPages([(content, 1)], settings with { Stock = LabelStock.Roll }, logo, outline).DrawLabel(0, 0, 0);

    /// <summary>Plain-language warnings for the setup: codes that do not fit on the label or are too thin to scan well.</summary>
    public static IReadOnlyList<string> Warnings(IEnumerable<LabelContent> contents, LabelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(settings);
        var warnings = new List<string>();
        var innerWidth = settings.WidthMm - (2 * settings.MarginMm);
        foreach (var content in contents.Where(c => c.Symbol is not null).DistinctBy(c => c.CodeValue))
        {
            var dots = settings.ModuleDots(content.Symbol!.TotalModules, innerWidth);
            if (dots == 0)
            {
                warnings.Add($"The barcode {content.CodeValue} is too long for a {LabelSettings.Mm(settings.WidthMm)} mm label at {settings.Dpi} dpi: only its text is printed. "
                             + "Use a wider label, a QR code or a shorter code.");
            }
            else if (settings.DotsToMm(dots) < LabelSettings.MinReadableModuleMm)
            {
                warnings.Add($"The bars of {content.CodeValue} are very thin ({settings.DotsToMm(dots):0.00} mm) and may be hard to scan. Use a wider label or a QR code.");
            }
        }

        return warnings.Count > 3 ? [.. warnings.Take(3), $"…and {warnings.Count - 3} more codes like these."] : warnings;
    }

    private Size PageSizeOf() => _settings.Stock == LabelStock.Roll
        ? new Size(Dip(_settings.WidthMm), Dip(_settings.HeightMm))
        : new Size(Dip(LabelSettings.A4WidthMm), Dip(LabelSettings.A4HeightMm));

    private Drawing DrawPage(int page)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            var size = PageSizeOf();
            dc.DrawRectangle(Brushes.White, null, new Rect(size)); // the page keeps its size even when a label is empty
            if (_settings.Stock == LabelStock.Roll)
            {
                dc.DrawDrawing(DrawLabel(page, 0, 0));
            }
            else
            {
                var first = page * _grid.PerSheet;
                for (var slot = 0; slot < _grid.PerSheet && first + slot < LabelCount; slot++)
                {
                    var (column, row) = (slot % _grid.Columns, slot / _grid.Columns);
                    var x = Dip(_grid.LeftMm + (column * (_settings.WidthMm + _settings.GapMm)));
                    var y = Dip(_grid.TopMm + (row * (_settings.HeightMm + _settings.GapMm)));
                    dc.DrawDrawing(DrawLabel(first + slot, Snap(x), Snap(y)));
                }
            }
        }

        group.Freeze();
        return group;
    }

    /// <summary>The label with the given number (copies counted), drawn with its top-left corner at x, y.</summary>
    private Drawing DrawLabel(int label, double x, double y)
    {
        var index = Array.BinarySearch(_firstLabel, label);
        index = index >= 0 ? index : ~index - 1;
        while (index + 1 < _firstLabel.Length && _firstLabel[index + 1] <= label)
        {
            index++;
        }

        if (!_drawn.TryGetValue(index, out var drawing))
        {
            drawing = Layout(_labels[index].Content);
            _drawn[index] = drawing;
        }

        var placed = new DrawingGroup { Transform = new TranslateTransform(x, y) };
        placed.Children.Add(drawing);
        placed.Freeze();
        return placed;
    }

    // ---- One label ---------------------------------------------------------------------------------------------------

    private Drawing Layout(LabelContent c)
    {
        var group = new DrawingGroup();
        var (w, h, m) = ((double)_settings.WidthMm, (double)_settings.HeightMm, (double)_settings.MarginMm);
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.White, _outline ? Outline : null, new Rect(0, 0, Dip(w), Dip(h)));
            var left = Snap(Dip(m));
            var top = Snap(Dip(m));
            var width = Dip(w - (2 * m));
            var height = Dip(h - (2 * m));

            // The code takes the bottom (barcode) or the right side (QR code).
            var textWidth = width;
            var textHeight = height;
            if (c.Code == LabelCode.Barcode && c.Symbol is not null)
            {
                var codeHeight = Math.Max(Dip(7), height * 0.32);
                DrawBarcode(dc, c, left, top + height - codeHeight, width, codeHeight);
                textHeight = height - codeHeight - Dip(0.6);
            }
            else if (c.Code == LabelCode.QrCode && c.Qr is not null)
            {
                var side = Math.Min(height, width * 0.38);
                DrawQr(dc, c, left + width - side, top + ((height - side) / 2), side);
                textWidth = width - side - Dip(1);
            }

            DrawText(dc, c, left, top, textWidth, textHeight);
        }

        group.Freeze();
        return group;
    }

    private sealed record Row(double Weight, Action<DrawingContext, double, double, double, double> Paint);

    private void DrawText(DrawingContext dc, LabelContent c, double left, double top, double width, double height)
    {
        var rows = new List<Row>();
        var tall = height >= Dip(22);
        var withLogo = _logo is not null && height >= Dip(17);
        rows.Add(new Row(withLogo ? 1.5 : 1.0, (d, x, y, wd, ht) =>
        {
            var textLeft = x;
            if (withLogo)
            {
                var logoSize = Fit(_logo!, ht, ht);
                d.DrawImage(_logo, new Rect(x, y + ((ht - logoSize.Height) / 2), logoSize.Width, logoSize.Height));
                textLeft = x + logoSize.Width + Dip(1);
            }

            Line(d, c.Shop, Bold, textLeft, y, x + wd - textLeft, ht, TextAlignment.Left);
        }));

        var size = c.Size ?? "—";
        if (tall)
        {
            rows.Add(new Row(1.75, (d, x, y, wd, ht) => Line(d, $"ARTICLE: {c.Article}", Bold, x, y, wd, ht, TextAlignment.Left)));
            rows.Add(new Row(1.75, (d, x, y, wd, ht) => Line(d, $"SIZE: {size}", Bold, x, y, wd, ht, TextAlignment.Left)));
        }
        else
        {
            rows.Add(new Row(2.0, (d, x, y, wd, ht) =>
            {
                // Article and size on one line: the size keeps its space, the article number shrinks first.
                var sizeText = Text($"SIZE {size}", Bold, ht / 1.3);
                var sizeWidth = Math.Min(sizeText.WidthIncludingTrailingWhitespace, wd * 0.42);
                Line(d, $"SIZE {size}", Bold, x + wd - sizeWidth, y, sizeWidth, ht, TextAlignment.Right);
                Line(d, $"ART {c.Article}", Bold, x, y, wd - sizeWidth - Dip(1.5), ht, TextAlignment.Left);
            }));
        }

        if (c.Colour is not null)
        {
            rows.Add(new Row(1.0, (d, x, y, wd, ht) => Line(d, $"COLOUR: {c.Colour}", Regular, x, y, wd, ht, TextAlignment.Left)));
        }

        if (c.Name is not null)
        {
            rows.Add(new Row(0.9, (d, x, y, wd, ht) => Line(d, c.Name, Regular, x, y, wd, ht, TextAlignment.Left)));
        }

        rows.Add(new Row(1.35, (d, x, y, wd, ht) => Line(d, $"PRICE: {c.Price}", Bold, x, y, wd, ht, TextAlignment.Left)));

        var unit = height / rows.Sum(r => r.Weight);
        var cursor = top;
        foreach (var row in rows)
        {
            row.Paint(dc, left, cursor, width, unit * row.Weight);
            cursor += unit * row.Weight;
        }
    }

    /// <summary>One line of text as large as its row allows, made smaller (never wrapped) when it is too wide.</summary>
    private static void Line(DrawingContext dc, string text, Typeface face, double x, double y, double width, double height, TextAlignment align)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var em = height / 1.33;
        var formatted = Text(text, face, em);
        if (formatted.WidthIncludingTrailingWhitespace > width)
        {
            em *= width / formatted.WidthIncludingTrailingWhitespace;
            formatted = Text(text, face, em);
        }

        var dx = align switch
        {
            TextAlignment.Right => width - formatted.WidthIncludingTrailingWhitespace,
            TextAlignment.Center => (width - formatted.WidthIncludingTrailingWhitespace) / 2,
            _ => 0,
        };
        dc.DrawText(formatted, new Point(x + dx, y + ((height - formatted.Height) / 2)));
    }

    private static FormattedText Text(string text, Typeface face, double em) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Math.Max(1, em), Black, 1.0);

    private void DrawBarcode(DrawingContext dc, LabelContent c, double left, double top, double width, double height)
    {
        var symbol = c.Symbol!;
        var dot = 96.0 / _settings.Dpi;
        var moduleDots = _settings.ModuleDots(symbol.TotalModules, _settings.WidthMm - (2 * _settings.MarginMm));
        var textHeight = Math.Min(Dip(2.6), height * 0.3);
        if (moduleDots > 0)
        {
            var module = moduleDots * dot;
            var total = symbol.TotalModules * module;
            var x = Snap(left + ((width - total) / 2)) + (symbol.QuietLeft * module);
            var barTop = Snap(top);
            var barHeight = Snap(height - textHeight);
            var bars = new StreamGeometry();
            using (var g = bars.Open())
            {
                for (var i = 0; i < symbol.Modules.Count;)
                {
                    if (!symbol.Modules[i])
                    {
                        i++;
                        continue;
                    }

                    var start = i;
                    while (i < symbol.Modules.Count && symbol.Modules[i])
                    {
                        i++;
                    }

                    var bar = new Rect(x + (start * module), barTop, (i - start) * module, barHeight);
                    g.BeginFigure(bar.TopLeft, isFilled: true, isClosed: true);
                    g.LineTo(bar.TopRight, false, false);
                    g.LineTo(bar.BottomRight, false, false);
                    g.LineTo(bar.BottomLeft, false, false);
                }
            }

            bars.Freeze();
            dc.DrawGeometry(Black, null, bars);
        }

        Line(dc, c.CodeValue ?? string.Empty, Digits, left, top + height - textHeight, width, textHeight, TextAlignment.Center);
        if (moduleDots == 0)
        {
            Line(dc, "(code too long for this label)", Regular, left, top, width, (height - textHeight) * 0.5, TextAlignment.Center);
        }
    }

    private void DrawQr(DrawingContext dc, LabelContent c, double left, double top, double side)
    {
        var qr = c.Qr!;
        var dot = 96.0 / _settings.Dpi;
        var modules = qr.Size + 4; // two modules of quiet zone each side: the label edge gives the rest
        var moduleDots = (int)Math.Floor(side / dot / modules);
        if (moduleDots == 0)
        {
            return;
        }

        var module = moduleDots * dot;
        var x0 = Snap(left + ((side - (modules * module)) / 2)) + (2 * module);
        var y0 = Snap(top + ((side - (modules * module)) / 2)) + (2 * module);
        var cells = new StreamGeometry();
        using (var g = cells.Open())
        {
            for (var row = 0; row < qr.Size; row++)
            {
                for (var col = 0; col < qr.Size; col++)
                {
                    if (!qr[row, col])
                    {
                        continue;
                    }

                    var cell = new Rect(x0 + (col * module), y0 + (row * module), module, module);
                    g.BeginFigure(cell.TopLeft, isFilled: true, isClosed: true);
                    g.LineTo(cell.TopRight, false, false);
                    g.LineTo(cell.BottomRight, false, false);
                    g.LineTo(cell.BottomLeft, false, false);
                }
            }
        }

        cells.Freeze();
        dc.DrawGeometry(Black, null, cells);
    }

    private static Size Fit(ImageSource image, double maxWidth, double maxHeight)
    {
        var (width, height) = (image.Width, image.Height);
        if (width <= 0 || height <= 0)
        {
            return new Size(maxHeight, maxHeight);
        }

        var scale = Math.Min(maxWidth / width, maxHeight / height);
        return new Size(width * scale, height * scale);
    }

    /// <summary>Rounds a position to the printer's dot grid, so bars start on a dot.</summary>
    private double Snap(double dip)
    {
        var dot = 96.0 / _settings.Dpi;
        return Math.Round(dip / dot) * dot;
    }

    private static double Dip(double mm) => mm * DipPerMm;

    private static double Dip(decimal mm) => (double)mm * DipPerMm;

    private static double Dip(int mm) => mm * DipPerMm;

    private static T Freeze<T>(T value)
        where T : Freezable
    {
        value.Freeze();
        return value;
    }
}

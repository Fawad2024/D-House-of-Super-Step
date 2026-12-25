using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Reports;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// A report laid out on A4 paper: the official logo, the shop, the report's title, period, filters and who made it on the
/// first page, with the report's note; the column headings again on every page; the totals at the end; and on every page the
/// developer's footer and "Page n of N". Each page is drawn directly (no controls), so even long reports stay light.
/// The same pages are printed, previewed and saved as PDF, so all three look the same.
/// </summary>
public sealed class ReportPages : DocumentPaginator
{
    /// <summary>The most rows printed or saved as PDF; longer reports go to Excel or CSV.</summary>
    public const int MaxRows = 2_000;

    private const double A4Short = 793.7;
    private const double A4Long = 1122.5;
    private const double Margin = 44;
    private const double FooterHeight = 50;
    private const double RunningHeight = 22;
    private const double RowHeight = 18;
    private const double CellPadding = 5;
    private const double BodySize = 11.5;

    private static readonly Typeface Regular = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush Ink = Freeze(new SolidColorBrush(Color.FromRgb(0x1F, 0x24, 0x21)));
    private static readonly Brush Muted = Freeze(new SolidColorBrush(Color.FromRgb(0x5E, 0x63, 0x5F)));
    private static readonly Brush Forest = Freeze(new SolidColorBrush(Color.FromRgb(0x0F, 0x3D, 0x2E)));
    private static readonly Brush HeadingFill = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0xE8, 0xDC)));
    private static readonly Brush GroupFill = Freeze(new SolidColorBrush(Color.FromRgb(0xF6, 0xF2, 0xEA)));
    private static readonly Brush StripeFill = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xF9, 0xF5)));
    private static readonly Pen Rule = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xB9, 0xAE, 0x9C)), 0.8));
    private static readonly Pen StrongRule = Freeze(new Pen(Forest, 1.2));

    private readonly ReportResult _report;
    private readonly ReportTable _table;
    private readonly ReportBranding _branding;
    private readonly ImageSource? _logo;
    private readonly double[] _widths;
    private readonly bool[] _rightAligned;
    private readonly List<(int First, int Count, bool Totals)> _pages = [];
    private readonly double _firstHeadingHeight;
    private readonly double _noteHeight;
    private Size _pageSize;

    public ReportPages(ReportResult report, ReportTable shown, ReportBranding branding, ImageSource? logo)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(branding);
        if (shown.Rows.Count > MaxRows)
        {
            throw new AppValidationException($"This report has {shown.Rows.Count:N0} rows. Print or save as PDF up to {MaxRows:N0} rows: choose fewer days, search, or save it to Excel or CSV.");
        }

        (_report, _table, _branding, _logo) = (report, shown, branding, logo);
        _rightAligned = [.. shown.Columns.Select(c => c.Kind is not (ReportColumnKind.Text or ReportColumnKind.Date or ReportColumnKind.DateTime))];

        // Natural width of each column: its heading or its widest cell, whichever is wider.
        var natural = new double[shown.Columns.Count];
        for (var c = 0; c < natural.Length; c++)
        {
            natural[c] = Measure(shown.Columns[c].Name, Bold);
            foreach (var row in shown.Rows.Append(shown.Totals ?? []))
            {
                if (c < row.Length && row[c] is not null)
                {
                    natural[c] = Math.Max(natural[c], Measure(Cell(row, c), Regular));
                }
            }

            natural[c] = Math.Min(natural[c], 320) + 2 * CellPadding;
        }

        var needed = natural.Sum();
        Landscape = needed > A4Short - 2 * Margin;
        _pageSize = Landscape ? new Size(A4Long, A4Short) : new Size(A4Short, A4Long);
        var available = _pageSize.Width - 2 * Margin;

        // Too wide: text columns give up room first, then all columns alike; a cut cell ends with "…".
        _widths = [.. natural];
        if (needed > available)
        {
            var numbers = _widths.Where((_, c) => _rightAligned[c]).Sum();
            var texts = needed - numbers;
            var scale = texts > 0 && numbers < available ? Math.Max((available - numbers) / texts, 0.35) : 1;
            for (var c = 0; c < _widths.Length; c++)
            {
                _widths[c] *= _rightAligned[c] ? 1 : scale;
            }

            var rest = available / _widths.Sum();
            for (var c = 0; c < _widths.Length; c++)
            {
                _widths[c] *= Math.Min(rest, 1);
            }
        }
        else
        {
            var extra = (available - needed) / Math.Max(1, _widths.Length);
            for (var c = 0; c < _widths.Length; c++)
            {
                _widths[c] += Math.Min(extra, 40);
            }
        }

        _noteHeight = string.IsNullOrWhiteSpace(shown.Note) ? 0 : Math.Min(NoteText(shown.Note, _pageSize.Width - 2 * Margin).Height + 4, 120);
        _firstHeadingHeight = HeadingLines().Count * 16 + 132 + _noteHeight + 12;
        Paginate();
    }

    public bool Landscape { get; }

    public override bool IsPageCountValid => true;

    public override int PageCount => _pages.Count;

    public override Size PageSize
    {
        get => _pageSize;
        set { } // always A4; the printer is asked for A4 too
    }

    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        if (pageNumber < 0 || pageNumber >= PageCount)
        {
            return DocumentPage.Missing;
        }

        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawDrawing(Draw(pageNumber));
        }

        var box = new Rect(_pageSize);
        return new DocumentPage(visual, _pageSize, box, box);
    }

    /// <summary>The pages as a document for the preview window.</summary>
    public FixedDocument ToFixedDocument()
    {
        var document = new FixedDocument();
        document.DocumentPaginator.PageSize = _pageSize;
        for (var i = 0; i < PageCount; i++)
        {
            var page = new FixedPage { Width = _pageSize.Width, Height = _pageSize.Height, Background = Brushes.White };
            var image = new DrawingImage(Draw(i));
            image.Freeze();
            page.Children.Add(new Image { Source = image, Width = _pageSize.Width, Height = _pageSize.Height, Stretch = Stretch.Fill });
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }

        return document;
    }

    /// <summary>Shows the print dialog (A4, turned when the report is wide) and prints; false when cancelled.</summary>
    public bool Print(Window? owner)
    {
        var dialog = new PrintDialog { UserPageRangeEnabled = true };
        dialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);
        dialog.PrintTicket.PageOrientation = Landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        _ = owner;
        if (WindowsShell.ShowPrintDialog(dialog) != true)
        {
            return false;
        }

        WindowsShell.PrintPages(dialog, this, _table.Title);
        return true;
    }

    // ------------------------------------------------------------------ layout

    private double BodyTop(int page) => Margin + RunningHeight + (page == 0 ? _firstHeadingHeight : 0);

    private double BodyBottom => _pageSize.Height - Margin - FooterHeight;

    private void Paginate()
    {
        var rows = _table.Rows.Count;
        var (next, page, totalsDone) = (0, 0, _table.Totals is null || rows == 0);
        while (true)
        {
            var space = BodyBottom - BodyTop(page) - RowHeight; // less the column headings
            var count = Math.Min(Math.Max(0, (int)Math.Floor(space / RowHeight)), rows - next);
            var totals = false;
            if (next + count == rows && !totalsDone && space - (count * RowHeight) >= RowHeight + 6)
            {
                (totals, totalsDone) = (true, true);
            }

            _pages.Add((next, count, totals));
            next += count;
            if (next >= rows && totalsDone)
            {
                break;
            }

            page++;
        }
    }

    private DrawingGroup Draw(int page)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(_pageSize));
            var width = _pageSize.Width - 2 * Margin;

            // Running heading on every page.
            Text(dc, _branding.ShopName, Margin, Margin, 10.5, Bold, Forest);
            Text(dc, $"{_table.Title} · {_report.PeriodText}", Margin + width, Margin, 10.5, Regular, Muted, right: true, maxWidth: width * 0.65);
            dc.DrawLine(Rule, new Point(Margin, Margin + RunningHeight - 6), new Point(Margin + width, Margin + RunningHeight - 6));

            if (page == 0)
            {
                DrawFirstHeading(dc, Margin + RunningHeight, width);
            }

            var (first, count, totals) = _pages[page];
            var y = BodyTop(page);
            if (_table.Rows.Count == 0)
            {
                Text(dc, "There is nothing to show for this period and these filters.", Margin, y, 12, Regular, Muted);
            }
            else if (count > 0 || totals)
            {
                DrawRow(dc, [.. _table.Columns.Select(c => (object?)c.Name)], y, header: true, fill: HeadingFill);
                y += RowHeight;
                for (var i = 0; i < count; i++)
                {
                    var index = first + i;
                    var bold = _table.BoldRows?.Contains(index) == true;
                    DrawRow(dc, _table.Rows[index], y, bold, bold ? GroupFill : index % 2 == 1 ? StripeFill : null);
                    y += RowHeight;
                }

                dc.DrawLine(Rule, new Point(Margin, y), new Point(Margin + _widths.Sum(), y));
                if (totals && _table.Totals is { } total)
                {
                    y += 2;
                    dc.DrawLine(StrongRule, new Point(Margin, y), new Point(Margin + _widths.Sum(), y));
                    DrawRow(dc, total, y, header: true, fill: null);
                }
            }

            DrawFooter(dc, page, width);
        }

        group.Freeze();
        return group;
    }

    private List<string> HeadingLines() =>
    [
        "Period: " + _report.PeriodText,
        .. _report.FilterText is { } filters ? ["Filters: " + filters] : Array.Empty<string>(),
        .. string.IsNullOrWhiteSpace(_table.Subtitle) || _table.Subtitle == _report.PeriodText ? Array.Empty<string>() : [_table.Subtitle],
        $"Generated by {_report.GeneratedBy} on {_report.GeneratedAtText}",
    ];

    private void DrawFirstHeading(DrawingContext dc, double top, double width)
    {
        // The official logo, scaled to fit its box and never stretched or cut.
        const double logoBox = 78;
        var textLeft = Margin;
        if (_logo is { Width: > 0, Height: > 0 } logo)
        {
            var scale = Math.Min(logoBox * 1.6 / logo.Width, logoBox / logo.Height);
            var size = new Size(logo.Width * scale, logo.Height * scale);
            dc.DrawImage(logo, new Rect(new Point(Margin, top + 4), size));
            textLeft = Margin + size.Width + 16;
        }

        Text(dc, _branding.ShopName, textLeft, top + 14, 22, Bold, Forest);
        Text(dc, _branding.ShopAddress, textLeft, top + 46, 12.5, Regular, Muted);

        var titleTop = top + logoBox + 14;
        dc.DrawLine(StrongRule, new Point(Margin, titleTop), new Point(Margin + width, titleTop));
        Text(dc, _table.Title, Margin + width / 2, titleTop + 5, 17, Bold, Ink, center: true);
        dc.DrawLine(StrongRule, new Point(Margin, titleTop + 32), new Point(Margin + width, titleTop + 32));
        var y = titleTop + 40;
        foreach (var line in HeadingLines())
        {
            Text(dc, line, Margin, y, 11.5, Regular, Muted, maxWidth: width);
            y += 16;
        }

        if (_noteHeight > 0)
        {
            var note = NoteText(_table.Note!, width);
            note.MaxTextHeight = _noteHeight;
            note.Trimming = TextTrimming.WordEllipsis;
            dc.DrawText(note, new Point(Margin, y + 2));
        }
    }

    private void DrawFooter(DrawingContext dc, int page, double width)
    {
        var top = _pageSize.Height - Margin - FooterHeight + 10;
        dc.DrawLine(Rule, new Point(Margin, top), new Point(Margin + width, top));
        var y = top + 5;
        foreach (var line in _branding.Footer)
        {
            Text(dc, line, Margin, y, 9.5, Regular, Muted);
            y += 12.5;
        }

        Text(dc, $"Page {page + 1} of {PageCount}", Margin + width, top + 5, 10.5, Bold, Ink, right: true);
        Text(dc, $"Generated {_report.GeneratedAtText}", Margin + width, top + 21, 9.5, Regular, Muted, right: true);
    }

    private void DrawRow(DrawingContext dc, object?[] values, double y, bool header, Brush? fill)
    {
        if (fill is not null)
        {
            dc.DrawRectangle(fill, null, new Rect(Margin, y, _widths.Sum(), RowHeight));
        }

        var x = Margin;
        for (var c = 0; c < _widths.Length; c++)
        {
            var text = Cell(values, c);
            if (text.Length > 0)
            {
                var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, header ? Bold : Regular, BodySize, Ink, 1.0)
                {
                    MaxTextWidth = Math.Max(1, _widths[c] - 2 * CellPadding),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = _rightAligned[c] ? TextAlignment.Right : TextAlignment.Left,
                };
                dc.DrawText(formatted, new Point(x + CellPadding, y + (RowHeight - formatted.Height) / 2));
            }

            x += _widths[c];
        }
    }

    private string Cell(object?[] row, int column) =>
        column < row.Length ? ReportShaping.Format(row[column], _table.Columns[column].Kind) : string.Empty;

    private static FormattedText NoteText(string note, double width) =>
        new(note, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Regular, 11, Muted, 1.0) { MaxTextWidth = Math.Max(1, width) };

    private static double Measure(string text, Typeface typeface) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, BodySize, Ink, 1.0).WidthIncludingTrailingWhitespace;

    private static void Text(DrawingContext dc, string text, double x, double y, double size, Typeface typeface, Brush brush, bool right = false, bool center = false,
        double maxWidth = 0)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush, 1.0);
        if (maxWidth > 0)
        {
            (formatted.MaxTextWidth, formatted.MaxLineCount, formatted.Trimming) = (maxWidth, 1, TextTrimming.CharacterEllipsis);
        }

        var width = maxWidth > 0 ? Math.Min(formatted.WidthIncludingTrailingWhitespace, maxWidth) : formatted.WidthIncludingTrailingWhitespace;
        if (right)
        {
            formatted.TextAlignment = TextAlignment.Right;
            dc.DrawText(formatted, new Point(maxWidth > 0 ? x - maxWidth : x, y));
            return;
        }

        dc.DrawText(formatted, new Point(center ? x - width / 2 : x, y));
    }

    private static T Freeze<T>(T value)
        where T : Freezable
    {
        value.Freeze();
        return value;
    }
}

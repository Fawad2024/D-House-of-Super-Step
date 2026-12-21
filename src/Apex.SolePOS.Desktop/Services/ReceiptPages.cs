using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Apex.SolePOS.Application.Receipts;
using Code128 = Apex.SolePOS.Domain.Catalog.Code128;
using Size = System.Windows.Size;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>Clickable areas of the pages (in device-independent pixels from the top-left corner), kept as links in a PDF.</summary>
public interface IPageLinks
{
    IReadOnlyList<(Rect Area, string Uri)> LinksOn(int page);
}

/// <summary>
/// A receipt, invoice or voucher drawn for one paper: the 58 and 80 mm receipt rolls (one long strip, black only, the logo
/// turned into black dots for the thermal head) or A4 and A5 sheets (in colour, a table of items with its heading again on
/// every page, the developer's footer and "Page n of N" on every page). Every paper shows the same facts from the
/// <see cref="ReceiptDocument"/>; preview, printing and PDF use the same pages, so they look the same.
/// </summary>
public sealed class ReceiptPages : DocumentPaginator, IPageLinks
{
    private const double DipPerMm = 96 / 25.4;

    /// <summary>Longest strip of a receipt roll on one page (about one metre); a longer receipt continues on the next.</summary>
    private const double LongestStrip = 3_780;

    private static readonly Typeface Regular = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface Mono = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Brush Black = Brushes.Black;
    private static readonly Brush Forest = Freeze(new SolidColorBrush(Color.FromRgb(0x0F, 0x3D, 0x2E)));
    private static readonly Brush Muted = Freeze(new SolidColorBrush(Color.FromRgb(0x5E, 0x63, 0x5F)));
    private static readonly Brush HeadingFill = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0xE8, 0xDC)));
    private static readonly Brush GroupFill = Freeze(new SolidColorBrush(Color.FromRgb(0xF6, 0xF2, 0xEA)));
    private static readonly Brush StripeFill = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xF9, 0xF5)));

    private readonly ReceiptDocument _receipt;
    private readonly ReceiptSettings _settings;
    private readonly bool _roll;
    private readonly bool _blackOnly;
    private readonly bool _forPdf;
    private readonly double _width;
    private readonly double _sheetHeight;
    private readonly double _margin;
    private readonly double _content;
    private readonly double _f;
    private readonly ImageSource? _logo;
    private readonly Brush _accent;
    private readonly Brush _muted;
    private readonly Pen _rule;
    private readonly Pen _strongRule;
    private readonly List<Block> _blocks = [];
    private readonly List<List<(Block Block, double Y)>> _pages = [];
    private readonly double _footerHeight;
    private readonly double _runningHeight;

    /// <param name="receipt">What is printed.</param>
    /// <param name="paper">The paper; the letter size, margins and code come from <paramref name="settings"/>.</param>
    /// <param name="logo">The shop's logo in full colour; for a roll printed on a thermal printer a black-dot copy is made.</param>
    /// <param name="forPdf">For a PDF file: the logo stays in colour and the software support line is a link.</param>
    public ReceiptPages(ReceiptDocument receipt, ReceiptPaper paper, ReceiptSettings settings, ImageSource? logo, bool forPdf = false)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(settings);
        (_receipt, _settings, Paper, _forPdf) = (receipt, settings, paper, forPdf);
        _roll = ReceiptSettings.IsRoll(paper);
        _blackOnly = _roll;
        _f = (double)settings.FontSize * 96 / 72;
        if (_roll)
        {
            _width = (double)ReceiptSettings.PrintableRollWidthMm(paper) * DipPerMm;
            _margin = (double)settings.RollMarginMm * DipPerMm;
        }
        else
        {
            var (width, height) = ReceiptSettings.PaperSize(paper);
            (_width, _sheetHeight) = ((double)width * DipPerMm, (double)height!.Value * DipPerMm);
            _margin = (double)settings.SheetMarginMm * DipPerMm;
        }

        _content = _width - (2 * _margin);
        _accent = _blackOnly ? Black : Forest;
        _muted = _blackOnly ? Black : Muted;
        _rule = Freeze(new Pen(_blackOnly ? Black : new SolidColorBrush(Color.FromRgb(0xB9, 0xAE, 0x9C)), _blackOnly ? 1 : 0.8));
        _strongRule = Freeze(new Pen(_accent, _blackOnly ? 1.6 : 1.4));
        _logo = logo is null ? null : _roll && !forPdf ? ThermalLogo(logo, LogoBox().Width) : logo;
        _footerHeight = _roll ? 0 : (3 * Line(0.8)) + 14;
        _runningHeight = _roll ? 0 : Line(0.85) + 10;
        if (_roll)
        {
            BuildRoll();
        }
        else
        {
            BuildSheet();
        }

        Paginate();
    }

    public ReceiptPaper Paper { get; }

    public override bool IsPageCountValid => true;

    public override int PageCount => _pages.Count;

    public override Size PageSize
    {
        get => new(_width, _roll ? StripHeight(0) : _sheetHeight);
        set { } // the paper decides
    }

    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        if (pageNumber < 0 || pageNumber >= PageCount)
        {
            return DocumentPage.Missing;
        }

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, _blackOnly ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawDrawing(Draw(pageNumber, []));
        }

        var box = new Rect(SizeOf(pageNumber));
        return new DocumentPage(visual, box.Size, box, box);
    }

    public IReadOnlyList<(Rect Area, string Uri)> LinksOn(int page)
    {
        var links = new List<(Rect, string)>();
        if (page >= 0 && page < PageCount)
        {
            Draw(page, links);
        }

        return links;
    }

    public Size SizeOf(int page) => new(_width, _roll ? StripHeight(page) : _sheetHeight);

    /// <summary>The pages as a document for the preview window.</summary>
    public FixedDocument ToFixedDocument()
    {
        var document = new FixedDocument();
        for (var i = 0; i < PageCount; i++)
        {
            var size = SizeOf(i);
            var page = new FixedPage { Width = size.Width, Height = size.Height, Background = Brushes.White };
            var image = new DrawingImage(Draw(i, []));
            image.Freeze();
            var picture = new Image { Source = image, Width = size.Width, Height = size.Height, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(picture, _blackOnly ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            page.Children.Add(picture);
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }

        return document;
    }

    // ---- Layout -----------------------------------------------------------------------------------------------------

    /// <summary>A piece of the receipt that is never split: a heading, an item, a row of totals.</summary>
    private sealed record Block(double Height, Action<DrawingContext, double, double, List<(Rect, string)>> Paint)
    {
        /// <summary>The table heading drawn again above this row when it starts a new page.</summary>
        public Block? Header { get; init; }

        /// <summary>Kept on the same page as the block after it (a table heading, a group heading).</summary>
        public bool KeepWithNext { get; init; }
    }

    private double Line(double scale) => Math.Ceiling(_f * scale * 1.32);

    private void Add(double height, Action<DrawingContext, double, double> paint, bool keepWithNext = false) =>
        _blocks.Add(new Block(height, (dc, x, y, _) => paint(dc, x, y)) { KeepWithNext = keepWithNext });

    private void Space(double height) => Add(height, (_, _, _) => { });

    private (double Width, double Height) LogoBox()
    {
        if (_roll)
        {
            return (_content * 0.62, _f * 7);
        }

        return (_content * 0.24, Paper == ReceiptPaper.A5 ? 66 : 92);
    }

    private void BuildRoll()
    {
        var receipt = _receipt;
        if (_logo is not null)
        {
            var (maxWidth, maxHeight) = LogoBox();
            var size = Fit(_logo, maxWidth, maxHeight);
            Add(size.Height + 6, (dc, x, y) => dc.DrawImage(_logo, new Rect(x + ((_content - size.Width) / 2), y, size.Width, size.Height)));
        }

        Centred(receipt.Shop.Name, 1.45, Bold);
        Centred(receipt.Shop.Address, 0.95, Regular);
        if (receipt.Shop.Contact is { } contact)
        {
            Centred(contact, 0.9, Regular);
        }

        if (receipt.Shop.TaxLine is { } tax)
        {
            Centred(tax, 0.85, Regular);
        }

        Space(4);
        var title = Text(receipt.Heading, 1.15, Bold, _content, TextAlignment.Center);
        Add(title.Height + 10, (dc, x, y) =>
        {
            dc.DrawLine(_strongRule, new Point(x, y + 1), new Point(x + _content, y + 1));
            dc.DrawText(Text(receipt.Heading, 1.15, Bold, _content, TextAlignment.Center), new Point(x, y + 5));
            dc.DrawLine(_strongRule, new Point(x, y + title.Height + 9), new Point(x + _content, y + title.Height + 9));
        });
        Space(3);
        foreach (var field in receipt.Details)
        {
            Pair(field.Label, field.Value, field.Style == ReceiptLineStyle.Normal ? 0.92 : 1, field.Style != ReceiptLineStyle.Normal, Paper == ReceiptPaper.Thermal58 ? 0.3 : 0.36);
        }

        foreach (var group in receipt.Groups)
        {
            RuleBlock(_rule, 6);
            if (group.Heading is { } heading)
            {
                Centred(heading, 1, Bold, keepWithNext: true);
                Space(2);
            }

            foreach (var item in group.Items)
            {
                RollItem(item);
            }

            if (group.Totals.Count > 0)
            {
                RuleBlock(_rule, 4);
                foreach (var total in group.Totals)
                {
                    Total(total);
                }
            }
        }

        if (receipt.Totals.Count > 0)
        {
            RuleBlock(_rule, 6);
            foreach (var total in receipt.Totals)
            {
                Total(total);
            }
        }

        Closing();
    }

    private void RollItem(ReceiptItem item)
    {
        var article = Text(item.ArticleNumber, 1.2, Bold, _content);
        var description = Text(item.Description, 0.98, Regular, _content);
        var variant = string.Join("   ", new[] { item.Size is { } size ? "Size " + size : null, item.Colour is { } colour ? "Colour " + colour : null }.OfType<string>());
        var variantText = variant.Length > 0 ? Text(variant, 0.9, Regular, _content) : null;
        var quantity = item.UnitPrice is { } price ? $"{item.Quantity} × {ReceiptComposer.Money(price)}" : $"{item.Quantity} {(item.Quantity == 1 ? "piece" : "pieces")}";
        var amount = Text(ReceiptComposer.Money(item.Total), 1, Bold, _content * 0.45, TextAlignment.Right);
        var quantityText = Text(quantity, 0.95, Regular, _content * 0.55);
        var notes = item.Notes.Select(n => (Label: Text("  " + n.Label, 0.86, Regular, n.Value.Length > 0 ? _content * 0.68 : _content), Value: n.Value)).ToList();
        var height = article.Height + description.Height + (variantText?.Height ?? 0) + Math.Max(quantityText.Height, amount.Height) + notes.Sum(n => n.Label.Height) + 6;
        Add(height, (dc, x, y) =>
        {
            dc.DrawText(Text(item.ArticleNumber, 1.2, Bold, _content), new Point(x, y));
            y += article.Height;
            dc.DrawText(Text(item.Description, 0.98, Regular, _content), new Point(x, y));
            y += description.Height;
            if (variantText is not null)
            {
                dc.DrawText(Text(variant, 0.9, Regular, _content), new Point(x, y));
                y += variantText.Height;
            }

            dc.DrawText(Text(quantity, 0.95, Regular, _content * 0.55), new Point(x, y));
            dc.DrawText(Text(ReceiptComposer.Money(item.Total), 1, Bold, _content * 0.45, TextAlignment.Right), new Point(x + (_content * 0.55), y));
            y += Math.Max(quantityText.Height, amount.Height);
            foreach (var (label, value) in notes)
            {
                dc.DrawText(Text(label.Text, 0.86, Regular, value.Length > 0 ? _content * 0.68 : _content), new Point(x, y));
                if (value.Length > 0)
                {
                    dc.DrawText(Text(value, 0.86, Regular, _content * 0.32, TextAlignment.Right), new Point(x + (_content * 0.68), y));
                }

                y += label.Height;
            }
        });
    }

    private void BuildSheet()
    {
        var receipt = _receipt;
        SheetHeader();
        Space(8);

        // Details in two columns.
        var half = (_content - 24) / 2;
        for (var i = 0; i < receipt.Details.Count; i += 2)
        {
            var left = receipt.Details[i];
            var right = i + 1 < receipt.Details.Count ? receipt.Details[i + 1] : null;
            var height = Math.Max(DetailHeight(left, half), right is null ? 0 : DetailHeight(right, half)) + 3;
            Add(height, (dc, x, y) =>
            {
                Detail(dc, left, x, y, half);
                if (right is not null)
                {
                    Detail(dc, right, x + half + 24, y, half);
                }
            });
        }

        Space(10);
        foreach (var group in receipt.Groups)
        {
            SheetTable(group);
            Space(10);
        }

        // The totals on the right with the code of the document beside them on the left.
        var start = _blocks.Count;
        foreach (var total in receipt.Totals)
        {
            SheetTotal(total);
        }

        var totals = _blocks.GetRange(start, _blocks.Count - start);
        _blocks.RemoveRange(start, totals.Count);
        Block? code = null;
        if (_settings.Code != ReceiptCode.None && receipt.CodeValue.Length > 0)
        {
            Code(receipt.CodeValue);
            if (_blocks.Count > start)
            {
                code = _blocks[^1];
                _blocks.RemoveAt(_blocks.Count - 1);
            }
        }

        var panel = Math.Max(totals.Sum(b => b.Height), code?.Height ?? 0);
        if (panel > 0)
        {
            _blocks.Add(new Block(panel + 8, (dc, x, y, links) =>
            {
                code?.Paint(dc, x, y + 4, links);
                foreach (var block in totals)
                {
                    block.Paint(dc, x, y, links);
                    y += block.Height;
                }
            }));
        }

        Closing(withCode: false);
    }

    private void SheetHeader()
    {
        var receipt = _receipt;
        var (logoWidth, logoHeight) = LogoBox();
        var logoSize = _logo is null ? new Size(0, 0) : Fit(_logo, logoWidth, logoHeight);
        var textLeft = logoSize.Width > 0 ? logoSize.Width + 16 : 0;
        var titleWidth = _content * 0.34;
        var textWidth = _content - textLeft - titleWidth - 12;
        var lines = new List<(string Text, double Scale, Typeface Face, Brush Brush)>
        {
            (receipt.Shop.Name, 1.6, Bold, _accent),
            (receipt.Shop.Address, 0.98, Regular, Black),
        };
        if (receipt.Shop.Contact is { } contact)
        {
            lines.Add((contact, 0.9, Regular, _muted));
        }

        if (receipt.Shop.TaxLine is { } tax)
        {
            lines.Add((tax, 0.9, Regular, _muted));
        }

        var textHeight = lines.Sum(l => Text(l.Text, l.Scale, l.Face, textWidth).Height + 1);
        var title = Text(receipt.Heading, 1.35, Bold, titleWidth, TextAlignment.Right);
        var number = Text(receipt.Number, 1.1, Bold, titleWidth, TextAlignment.Right);
        var height = Math.Max(Math.Max(logoSize.Height, textHeight), title.Height + number.Height + 4) + 8;
        Add(height, (dc, x, y) =>
        {
            if (_logo is not null)
            {
                dc.DrawImage(_logo, new Rect(x, y, logoSize.Width, logoSize.Height));
            }

            var top = y + Math.Max(0, (Math.Max(logoSize.Height, textHeight) - textHeight) / 2);
            foreach (var (text, scale, face, brush) in lines)
            {
                var formatted = Text(text, scale, face, textWidth, brush: brush);
                dc.DrawText(formatted, new Point(x + textLeft, top));
                top += formatted.Height + 1;
            }

            dc.DrawText(Text(receipt.Heading, 1.35, Bold, titleWidth, TextAlignment.Right, _accent), new Point(x + _content - titleWidth, y));
            dc.DrawText(Text(receipt.Number, 1.1, Bold, titleWidth, TextAlignment.Right), new Point(x + _content - titleWidth, y + title.Height + 4));
            dc.DrawLine(_strongRule, new Point(x, y + height - 2), new Point(x + _content, y + height - 2));
        });
    }

    private double DetailHeight(ReceiptField field, double width) =>
        Math.Max(Text(field.Label, 0.9, Regular, width * 0.34).Height, Text(field.Value, 0.98, field.Style == ReceiptLineStyle.Normal ? Regular : Bold, width * 0.66).Height);

    private void Detail(DrawingContext dc, ReceiptField field, double x, double y, double width)
    {
        dc.DrawText(Text(field.Label, 0.9, Regular, width * 0.34, brush: _muted), new Point(x, y + 1));
        dc.DrawText(Text(field.Value, 0.98, field.Style == ReceiptLineStyle.Normal ? Regular : Bold, width * 0.66), new Point(x + (width * 0.34), y));
    }

    private static readonly (string Name, double Share, bool Right)[] Columns =
    [
        ("#", 0.04, false), ("Article No.", 0.19, false), ("Description", 0.22, false), ("Size", 0.09, false), ("Colour", 0.11, false),
        ("Qty", 0.07, true), ("Unit price", 0.13, true), ("Total", 0.15, true),
    ];

    private void SheetTable(ReceiptItemGroup group)
    {
        const double Pad = 5;
        var widths = Columns.Select(c => c.Share * _content).ToArray();
        var headerHeight = Line(0.9) + 8;
        var header = new Block(headerHeight, (dc, x, y, _) =>
        {
            dc.DrawRectangle(_blackOnly ? null : HeadingFill, null, new Rect(x, y, _content, headerHeight));
            dc.DrawLine(_strongRule, new Point(x, y + headerHeight), new Point(x + _content, y + headerHeight));
            var left = x;
            for (var c = 0; c < Columns.Length; c++)
            {
                var name = Paper == ReceiptPaper.A5 && c == 6 ? "Price" : Columns[c].Name;
                dc.DrawText(Text(name, 0.9, Bold, widths[c] - (2 * Pad), Columns[c].Right ? TextAlignment.Right : TextAlignment.Left, _accent),
                    new Point(left + Pad, y + 4));
                left += widths[c];
            }
        })
        { KeepWithNext = true };
        if (group.Heading is { } heading)
        {
            var text = Text(heading, 1.02, Bold, _content - 8);
            Add(text.Height + 8, (dc, x, y) =>
            {
                dc.DrawRectangle(_blackOnly ? null : GroupFill, null, new Rect(x, y, _content, text.Height + 6));
                dc.DrawText(Text(heading, 1.02, Bold, _content - 8, brush: _accent), new Point(x + 4, y + 3));
            }, keepWithNext: true);
        }

        _blocks.Add(header);
        for (var i = 0; i < group.Items.Count; i++)
        {
            var item = group.Items[i];
            var number = i + 1;
            var cells = new (string Text, Typeface Face, double Scale)[]
            {
                (number.ToString(CultureInfo.InvariantCulture), Regular, 0.92),
                (item.ArticleNumber, Bold, 1.05),
                (item.Description, Regular, 0.98),
                (item.Size ?? string.Empty, Regular, 0.98),
                (item.Colour ?? string.Empty, Regular, 0.98),
                (item.Quantity.ToString(CultureInfo.InvariantCulture), Regular, 0.98),
                (item.UnitPrice is { } price ? ReceiptComposer.Money(price) : string.Empty, Regular, 0.98),
                (ReceiptComposer.Money(item.Total), Bold, 0.98),
            };
            var notes = item.Notes.Select(n => n.Value.Length > 0 ? $"{n.Label}  {n.Value}" : n.Label).ToList();
            var descriptionWidth = widths[2] - (2 * Pad);
            var noteHeight = notes.Sum(n => Text(n, 0.85, Regular, descriptionWidth).Height);
            var height = cells.Select((c, k) => Text(c.Text, c.Scale, c.Face, widths[k] - (2 * Pad)).Height + (k == 2 ? noteHeight : 0)).Max() + 8;
            var stripe = i % 2 == 1;
            _blocks.Add(new Block(height, (dc, x, y, _) =>
            {
                if (stripe && !_blackOnly)
                {
                    dc.DrawRectangle(StripeFill, null, new Rect(x, y, _content, height));
                }

                var left = x;
                for (var c = 0; c < cells.Length; c++)
                {
                    dc.DrawText(Text(cells[c].Text, cells[c].Scale, cells[c].Face, widths[c] - (2 * Pad), Columns[c].Right ? TextAlignment.Right : TextAlignment.Left),
                        new Point(left + Pad, y + 4));
                    if (c == 2)
                    {
                        var top = y + 4 + Text(cells[c].Text, cells[c].Scale, cells[c].Face, descriptionWidth).Height;
                        foreach (var note in notes)
                        {
                            var formatted = Text(note, 0.85, Regular, descriptionWidth, brush: _muted);
                            dc.DrawText(formatted, new Point(left + Pad, top));
                            top += formatted.Height;
                        }
                    }

                    left += widths[c];
                }

                dc.DrawLine(_rule, new Point(x, y + height), new Point(x + _content, y + height));
            })
            { Header = header });
        }

        foreach (var total in group.Totals)
        {
            SheetTotal(total);
        }
    }

    private void SheetTotal(ReceiptField total)
    {
        var width = Math.Min(_content * 0.5, 360);
        var scale = total.Style == ReceiptLineStyle.Grand ? 1.25 : 1;
        var face = total.Style == ReceiptLineStyle.Normal ? Regular : Bold;
        var label = Text(total.Label, scale, face, (width * 0.6) - 8);
        var value = Text(total.Value, scale, face, width * 0.4, TextAlignment.Right);
        var height = Math.Max(label.Height, value.Height) + (total.Style == ReceiptLineStyle.Grand ? 10 : 3);
        Add(height, (dc, x, y) =>
        {
            var left = x + _content - width;
            if (total.Style == ReceiptLineStyle.Grand)
            {
                dc.DrawRectangle(_blackOnly ? null : HeadingFill, _blackOnly ? _strongRule : null, new Rect(left - 6, y + 1, width + 6, height - 2));
                y += 4;
            }

            dc.DrawText(Text(total.Label, scale, face, (width * 0.6) - 8, brush: total.Style == ReceiptLineStyle.Grand ? _accent : Black), new Point(left, y));
            dc.DrawText(Text(total.Value, scale, face, width * 0.4, TextAlignment.Right, total.Style == ReceiptLineStyle.Grand ? _accent : Black), new Point(left + (width * 0.6), y));
        });
    }

    /// <summary>Notes, exchange policy, signatures, closing words, code and (on a roll) the developer's footer.</summary>
    private void Closing(bool withCode = true)
    {
        var receipt = _receipt;
        foreach (var note in receipt.Notes)
        {
            Space(4);
            Paragraph(note, 0.9, Regular, _roll ? TextAlignment.Left : TextAlignment.Left);
        }

        if (!string.IsNullOrWhiteSpace(receipt.Policy))
        {
            Space(6);
            if (_roll)
            {
                RuleBlock(_rule, 4);
            }

            Paragraph("Exchange policy", 0.88, Bold, _roll ? TextAlignment.Center : TextAlignment.Left, keepWithNext: true);
            Paragraph(receipt.Policy, 0.86, Regular, _roll ? TextAlignment.Center : TextAlignment.Left);
        }

        if (receipt.Signatures.Count > 0)
        {
            Signatures(receipt.Signatures);
        }

        if (receipt.ClosingLines.Count > 0)
        {
            Space(8);
            foreach (var line in receipt.ClosingLines)
            {
                Centred(line, line == ReceiptBranding.Thanks ? 1.1 : 0.95, line == ReceiptBranding.Thanks ? Bold : Regular);
            }
        }

        if (withCode && _settings.Code != ReceiptCode.None && receipt.CodeValue.Length > 0)
        {
            Space(8);
            Code(receipt.CodeValue);
        }

        if (_roll)
        {
            Space(6);
            RuleBlock(_rule, 4);
            DeveloperLines();
        }
    }

    private void DeveloperLines()
    {
        Centred(ReceiptBranding.PoweredBy, 0.82, Regular);
        Centred(ReceiptBranding.DevelopedBy, 0.82, Regular);
        // The support number on one line where the roll allows it: smaller letters rather than a broken number.
        var natural = Text(ReceiptBranding.SupportLine, 0.95, Bold, 10_000).WidthIncludingTrailingWhitespace;
        var scale = natural <= _content ? 0.95 : 0.95 * _content / natural * 0.98;
        var line = ReceiptBranding.SupportLine;
        if (scale < 0.75)
        {
            // Too narrow (58 mm): the number goes whole on a line of its own.
            (scale, line) = (0.95, line.Replace(": ", ":\n", StringComparison.Ordinal));
        }

        var support = Text(line, scale, Bold, _content, TextAlignment.Center);
        _blocks.Add(new Block(support.Height + 2, (dc, x, y, links) =>
        {
            var text = Text(line, scale, Bold, _content, TextAlignment.Center);
            dc.DrawText(text, new Point(x, y));
            links.Add((new Rect(x + ((_content - text.Width) / 2), y, text.Width, text.Height), ReceiptBranding.SupportUrl));
        }));
        if (_forPdf)
        {
            var url = Text(ReceiptBranding.SupportUrl, 0.8, Regular, _content, TextAlignment.Center);
            _blocks.Add(new Block(url.Height, (dc, x, y, links) =>
            {
                var text = Text(ReceiptBranding.SupportUrl, 0.8, Regular, _content, TextAlignment.Center, _forPdf ? Brushes.Navy : Black);
                dc.DrawText(text, new Point(x, y));
                links.Add((new Rect(x + ((_content - text.Width) / 2), y, text.Width, text.Height), ReceiptBranding.SupportUrl));
            }));
        }
    }

    private void Signatures(IReadOnlyList<string> names)
    {
        Space(10);
        var perRow = _roll ? 1 : names.Count;
        var gap = 24.0;
        var width = (_content - ((perRow - 1) * gap)) / perRow;
        for (var i = 0; i < names.Count; i += perRow)
        {
            var row = names.Skip(i).Take(perRow).ToList();
            var label = Line(0.85);
            Add(_f * 2.6 + label, (dc, x, y) =>
            {
                for (var k = 0; k < row.Count; k++)
                {
                    var left = x + (k * (width + gap));
                    dc.DrawLine(new Pen(Black, 0.8), new Point(left, y + (_f * 2.4)), new Point(left + width, y + (_f * 2.4)));
                    dc.DrawText(Text(row[k], 0.85, Regular, width, TextAlignment.Center, _muted), new Point(left, y + (_f * 2.5)));
                }
            });
        }
    }

    private void Code(string value)
    {
        if (_settings.Code == ReceiptCode.QrCode)
        {
            QrCode code;
            try
            {
                code = QrCode.Encode(value);
            }
            catch (ArgumentException)
            {
                return;
            }

            var side = Math.Min(_roll ? _content * 0.5 : 96, 130);
            var module = side / (code.Size + 4);
            var label = Text(value, 0.85, Mono, _content, TextAlignment.Center);
            Add(side + label.Height + 2, (dc, x, y) =>
            {
                var left = _roll ? x + ((_content - side) / 2) : x;
                var geometry = new StreamGeometry();
                using (var context = geometry.Open())
                {
                    for (var r = 0; r < code.Size; r++)
                    {
                        for (var c = 0; c < code.Size; c++)
                        {
                            if (code[r, c])
                            {
                                var cell = new Rect(left + ((c + 2) * module), y + ((r + 2) * module), module, module);
                                context.BeginFigure(cell.TopLeft, true, true);
                                context.PolyLineTo([cell.TopRight, cell.BottomRight, cell.BottomLeft], false, false);
                            }
                        }
                    }
                }

                geometry.Freeze();
                dc.DrawGeometry(Black, null, geometry);
                dc.DrawText(Text(value, 0.85, Mono, _roll ? _content : side, _roll ? TextAlignment.Center : TextAlignment.Center), new Point(_roll ? x : left, y + side + 2));
            });
            return;
        }

        IReadOnlyList<int> widths;
        try
        {
            widths = Code128.Encode(value);
        }
        catch (Domain.Common.DomainException)
        {
            return;
        }

        var modules = widths.Sum() + 20;
        var available = _roll ? _content : Math.Min(_content * 0.45, 260);
        var moduleWidth = Math.Min(available / modules, 2.2);
        var barcodeWidth = modules * moduleWidth;
        var barHeight = Math.Max(_f * 3.2, 34);
        var text = Text(value, 0.9, Mono, barcodeWidth, TextAlignment.Center);
        Add(barHeight + text.Height + 4, (dc, x, y) =>
        {
            var left = _roll ? x + ((_content - barcodeWidth) / 2) : x;
            var bar = left + (10 * moduleWidth);
            for (var i = 0; i < widths.Count; i++)
            {
                var width = widths[i] * moduleWidth;
                if (i % 2 == 0)
                {
                    dc.DrawRectangle(Black, null, new Rect(bar, y, width, barHeight));
                }

                bar += width;
            }

            dc.DrawText(Text(value, 0.9, Mono, barcodeWidth, TextAlignment.Center), new Point(left, y + barHeight + 2));
        });
    }

    private void Centred(string text, double scale, Typeface face, bool keepWithNext = false) =>
        Paragraph(text, scale, face, TextAlignment.Center, keepWithNext);

    private void Paragraph(string text, double scale, Typeface face, TextAlignment alignment, bool keepWithNext = false)
    {
        var formatted = Text(text, scale, face, _content, alignment);
        Add(formatted.Height + 1, (dc, x, y) => dc.DrawText(Text(text, scale, face, _content, alignment), new Point(x, y)), keepWithNext);
    }

    private void Pair(string label, string value, double scale, bool bold, double labelShare)
    {
        var labelWidth = _content * labelShare;
        var valueWidth = _content - labelWidth;
        var face = bold ? Bold : Regular;
        var height = Math.Max(Text(label, scale, Regular, labelWidth).Height, Text(value, scale, face, valueWidth, TextAlignment.Right).Height) + 1;
        Add(height, (dc, x, y) =>
        {
            dc.DrawText(Text(label, scale, Regular, labelWidth), new Point(x, y));
            dc.DrawText(Text(value, scale, face, valueWidth, TextAlignment.Right), new Point(x + labelWidth, y));
        });
    }

    private void Total(ReceiptField total)
    {
        if (total.Style == ReceiptLineStyle.Grand)
        {
            var g = Paper == ReceiptPaper.Thermal58 ? 1.1 : 1.3;
            var share = _content * (Paper == ReceiptPaper.Thermal58 ? 0.42 : 0.5);
            var height = Math.Max(Text(total.Label, g, Bold, share).Height, Text(total.Value, g, Bold, _content - share, TextAlignment.Right).Height) + 8;
            Add(height, (dc, x, y) =>
            {
                dc.DrawLine(_strongRule, new Point(x, y + 1), new Point(x + _content, y + 1));
                dc.DrawText(Text(total.Label, g, Bold, share), new Point(x, y + 4));
                dc.DrawText(Text(total.Value, g, Bold, _content - share, TextAlignment.Right), new Point(x + share, y + 4));
                dc.DrawLine(_strongRule, new Point(x, y + height - 1), new Point(x + _content, y + height - 1));
            });
            return;
        }

        Pair(total.Label, total.Value, total.Style == ReceiptLineStyle.Strong ? 1 : 0.94, total.Style == ReceiptLineStyle.Strong, 0.62);
    }

    private void RuleBlock(Pen pen, double height) =>
        Add(height, (dc, x, y) => dc.DrawLine(pen, new Point(x, y + (height / 2)), new Point(x + _content, y + (height / 2))));

    private FormattedText Text(string text, double scale, Typeface face, double width, TextAlignment alignment = TextAlignment.Left, Brush? brush = null)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, _f * scale, brush ?? Black, 1.0)
        {
            MaxTextWidth = Math.Max(1, width),
            TextAlignment = alignment,
            Trimming = TextTrimming.None,
        };
        return formatted;
    }

    // ---- Pages ------------------------------------------------------------------------------------------------------

    private void Paginate()
    {
        var available = _roll ? LongestStrip - (2 * _margin) : _sheetHeight - (2 * _margin) - _footerHeight;
        var page = new List<(Block, double)>();
        var y = 0.0;
        var top = 0.0;
        for (var i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];

            // A heading stays with the block after it.
            var needed = block.Height;
            for (var k = i; k < _blocks.Count - 1 && _blocks[k].KeepWithNext; k++)
            {
                needed += _blocks[k + 1].Height;
            }

            if (page.Count > 0 && y + needed > available)
            {
                _pages.Add(page);
                page = [];
                top = _roll ? 0 : _runningHeight;
                y = top;
                if (block.Header is { } header && !ReferenceEquals(header, block))
                {
                    page.Add((header, y));
                    y += header.Height;
                }
            }

            page.Add((block, y));
            y += block.Height;
        }

        if (page.Count > 0)
        {
            _pages.Add(page);
        }

        _ = top;
    }

    private double StripHeight(int page)
    {
        var blocks = _pages[Math.Clamp(page, 0, _pages.Count - 1)];
        var (last, y) = blocks[^1];
        var partLabel = _pages.Count > 1 ? Line(0.8) + 4 : 0;
        return Math.Ceiling(y + last.Height + (2 * _margin) + 6 + partLabel);
    }

    private Drawing Draw(int page, List<(Rect, string)> links)
    {
        var size = SizeOf(page);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));
            foreach (var (block, y) in _pages[page])
            {
                block.Paint(dc, _margin, _margin + y, links);
            }

            if (!_roll)
            {
                if (page > 0)
                {
                    dc.DrawText(Text($"{_receipt.Title} {_receipt.Number} (continued)", 0.85, Regular, _content, brush: _muted), new Point(_margin, _margin));
                }

                SheetFooter(dc, page, links);
            }
            else if (PageCount > 1)
            {
                dc.DrawText(Text($"Part {page + 1} of {PageCount}", 0.8, Regular, _content, TextAlignment.Right), new Point(_margin, size.Height - _margin - Line(0.8)));
            }
        }

        return visual.Drawing;
    }

    private void SheetFooter(DrawingContext dc, int page, List<(Rect, string)> links)
    {
        var y = _sheetHeight - _margin - _footerHeight + 6;
        dc.DrawLine(_rule, new Point(_margin, y), new Point(_margin + _content, y));
        y += 4;
        var developer = $"{ReceiptBranding.PoweredBy} · {ReceiptBranding.DevelopedBy}";
        var pageText = $"Page {page + 1} of {PageCount}";
        var pageWidth = Text(pageText, 0.8, Regular, _content).WidthIncludingTrailingWhitespace + 4;
        dc.DrawText(Text(developer, 0.8, Regular, _content - pageWidth, brush: _muted), new Point(_margin, y));
        dc.DrawText(Text(pageText, 0.8, Regular, pageWidth, TextAlignment.Right, _muted), new Point(_margin + _content - pageWidth, y));
        y += Line(0.8);
        var support = Text(ReceiptBranding.SupportLine, 0.85, Bold, _content - pageWidth, brush: _accent);
        dc.DrawText(support, new Point(_margin, y));
        links.Add((new Rect(_margin, y, support.WidthIncludingTrailingWhitespace, support.Height), ReceiptBranding.SupportUrl));
        if (_forPdf)
        {
            var url = Text("  " + ReceiptBranding.SupportUrl, 0.8, Regular, _content - pageWidth - support.WidthIncludingTrailingWhitespace, brush: Brushes.Navy);
            var left = _margin + support.WidthIncludingTrailingWhitespace;
            dc.DrawText(url, new Point(left, y + 1));
            links.Add((new Rect(left, y, url.WidthIncludingTrailingWhitespace, url.Height), ReceiptBranding.SupportUrl));
        }
    }

    // ---- Logo -------------------------------------------------------------------------------------------------------

    private static Size Fit(ImageSource image, double maxWidth, double maxHeight)
    {
        var (width, height) = image is BitmapSource bitmap ? (bitmap.PixelWidth, (double)bitmap.PixelHeight) : (image.Width, image.Height);
        if (width <= 0 || height <= 0)
        {
            return new Size(0, 0);
        }

        var scale = Math.Min(maxWidth / width, maxHeight / height);
        return new Size(width * scale, height * scale);
    }

    private static readonly Dictionary<(ImageSource, int), BitmapSource> ThermalCache = [];

    /// <summary>
    /// A black-and-white copy of the logo in printer dots (203 dots per inch, the usual thermal head). The logo is only
    /// scaled; its own pixels are never changed.
    /// </summary>
    public static BitmapSource? ThermalLogo(ImageSource logo, double widthDip)
    {
        ArgumentNullException.ThrowIfNull(logo);
        if (logo is not BitmapSource source || source.PixelWidth == 0)
        {
            return null;
        }

        var dots = Math.Max(16, (int)Math.Round(widthDip / 96 * 203));
        lock (ThermalCache)
        {
            if (ThermalCache.TryGetValue((logo, dots), out var cached))
            {
                return cached;
            }
        }

        var scale = (double)dots / source.PixelWidth;
        var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        var (width, height) = (bgra.PixelWidth, bgra.PixelHeight);
        var pixels = new byte[width * height * 4];
        bgra.CopyPixels(pixels, width * 4, 0);
        var black = ThermalImage.Dither(ThermalImage.GreyFromBgra(pixels, width, height, width * 4), width, height);
        var grey = new byte[width * height];
        for (var i = 0; i < grey.Length; i++)
        {
            grey[i] = black[i] ? (byte)0 : (byte)255;
        }

        var result = BitmapSource.Create(width, height, 203, 203, PixelFormats.Gray8, null, grey, width);
        result.Freeze();
        lock (ThermalCache)
        {
            ThermalCache[(logo, dots)] = result;
        }

        return result;
    }

    private static T Freeze<T>(T value)
        where T : Freezable
    {
        value.Freeze();
        return value;
    }
}

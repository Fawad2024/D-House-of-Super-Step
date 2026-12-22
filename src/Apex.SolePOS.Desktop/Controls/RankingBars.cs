using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using FlowDirection = System.Windows.FlowDirection;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>One bar of a ranking. <paramref name="Length"/> (0 to 1) compares it with the longest bar.</summary>
public sealed record RankingRow(string Name, string? Detail, double Length, string Value, string? Extra);

/// <summary>
/// A list of names with their amounts and a bar under each, drawn in one go: many small controls would take a slow
/// computer far longer to build. Every amount is written out, so the bars need no axis.
/// </summary>
public sealed class RankingBars : FrameworkElement
{
    private const double RowHeight = 36;
    private const double BarHeight = 8;

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(nameof(Rows), typeof(IReadOnlyList<RankingRow>), typeof(RankingBars),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty BarBrushProperty = RegisterBrush(nameof(BarBrush));
    public static readonly DependencyProperty TrackBrushProperty = RegisterBrush(nameof(TrackBrush));
    public static readonly DependencyProperty TextBrushProperty = RegisterBrush(nameof(TextBrush));
    public static readonly DependencyProperty LabelBrushProperty = RegisterBrush(nameof(LabelBrush));

    public RankingBars()
    {
        FlowDirection = FlowDirection.LeftToRight; // drawn left to right in Urdu too (text, axes, bars)
        SetResourceReference(BarBrushProperty, "Chart.Bar");
        SetResourceReference(TrackBrushProperty, "App.SurfaceHover");
        SetResourceReference(TextBrushProperty, "App.Text");
        SetResourceReference(LabelBrushProperty, "App.TextMuted");
    }

    public IReadOnlyList<RankingRow>? Rows { get => (IReadOnlyList<RankingRow>?)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public Brush? BarBrush { get => (Brush?)GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }
    public Brush? TrackBrush { get => (Brush?)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    public Brush? LabelBrush { get => (Brush?)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }

    private static DependencyProperty RegisterBrush(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(RankingBars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 300 : availableSize.Width, (Rows?.Count ?? 0) * RowHeight);

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        if (Rows is not { Count: > 0 } rows || TextBrush is not { } ink || LabelBrush is not { } muted)
        {
            return;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var (row, top) = (rows[i], i * RowHeight);
            var value = Text(row.Value, 14, ink, FontWeights.SemiBold);
            var right = ActualWidth - value.Width;
            Write(value, right);
            if (!string.IsNullOrEmpty(row.Extra))
            {
                var extra = Text(row.Extra, 12, muted, FontWeights.Normal);
                right -= extra.Width + 10;
                Write(extra, right);
            }

            var name = Fit(Text(row.Name, 14, ink, FontWeights.Normal), right - 10);
            Write(name, 0);
            var left = name.Width + 8;
            if (!string.IsNullOrEmpty(row.Detail) && right - 10 - left > 30)
            {
                Write(Fit(Text(row.Detail, 12, muted, FontWeights.Normal), right - 10 - left), left);
            }

            var bar = new Rect(0, top + 23, ActualWidth, BarHeight);
            Bar(TrackBrush, bar);
            if (row.Length > 0)
            {
                Bar(BarBrush, bar with { Width = Math.Max(2, ActualWidth * Math.Min(1, row.Length)) });
            }

            // All texts of a row stand on one line, whatever their size.
            void Write(FormattedText text, double x) => drawingContext.DrawText(text, new Point(x, top + 16 - text.Baseline));
        }

        // Straight on the left, where all bars begin; rounded at the end of the amount.
        void Bar(Brush? brush, Rect bar)
        {
            var radius = Math.Min(4, bar.Width / 2);
            drawingContext.DrawRoundedRectangle(brush, null, bar, radius, radius);
            drawingContext.DrawRectangle(brush, null, bar with { Width = bar.Width - radius });
        }
    }

    private static FormattedText Fit(FormattedText text, double width)
    {
        text.MaxTextWidth = Math.Max(1, width);
        text.MaxLineCount = 1;
        text.Trimming = TextTrimming.CharacterEllipsis;
        return text;
    }

    private FormattedText Text(string text, double size, Brush brush, FontWeight weight) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}

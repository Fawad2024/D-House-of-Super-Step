using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using Apex.SolePOS.Application.Dashboard;
using Brush = System.Windows.Media.Brush;
using FlowDirection = System.Windows.FlowDirection;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>One place on the time axis with one or two amounts.</summary>
/// <param name="Period">The full dates, shown when the mouse is over it.</param>
public sealed record ChartPoint(string Label, string Period, decimal First, decimal? Second = null);

/// <summary>
/// Amounts over time as columns or as a line, drawn directly: no chart library, so it opens at once on a small computer.
/// The colours are theme brushes. The mouse (or the arrow keys) shows the exact amounts of a day, week or month.
/// </summary>
public sealed class TrendChart : FrameworkElement
{
    private const double AxisText = 11;
    private const double Bottom = 22;
    private const double Top = 10;

    public static readonly DependencyProperty PointsProperty = Register<IReadOnlyList<ChartPoint>?>(nameof(Points), null, (d, _) => ((TrendChart)d).Pointed = -1);
    public static readonly DependencyProperty IsLineProperty = Register(nameof(IsLine), false);
    public static readonly DependencyProperty FirstNameProperty = Register(nameof(FirstName), string.Empty);
    public static readonly DependencyProperty SecondNameProperty = Register(nameof(SecondName), string.Empty);
    public static readonly DependencyProperty FirstBrushProperty = Register<Brush?>(nameof(FirstBrush), null);
    public static readonly DependencyProperty SecondBrushProperty = Register<Brush?>(nameof(SecondBrush), null);
    public static readonly DependencyProperty GridBrushProperty = Register<Brush?>(nameof(GridBrush), null);
    public static readonly DependencyProperty BaselineBrushProperty = Register<Brush?>(nameof(BaselineBrush), null);
    public static readonly DependencyProperty LabelBrushProperty = Register<Brush?>(nameof(LabelBrush), null);
    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush), null);
    public static readonly DependencyProperty SurfaceBrushProperty = Register<Brush?>(nameof(SurfaceBrush), null);
    public static readonly DependencyProperty HoverBrushProperty = Register<Brush?>(nameof(HoverBrush), null);

    private int _pointed = -1;
    private Rect _plot = Rect.Empty;

    public TrendChart()
    {
        FlowDirection = FlowDirection.LeftToRight; // drawn left to right in Urdu too (text, axes, bars)
        Focusable = true;
        SetResourceReference(FocusVisualStyleProperty, "FocusRing");
        SetResourceReference(FirstBrushProperty, "Chart.Bar");
        SetResourceReference(SecondBrushProperty, "Chart.Second");
        SetResourceReference(GridBrushProperty, "App.Border");
        SetResourceReference(BaselineBrushProperty, "App.BorderStrong");
        SetResourceReference(LabelBrushProperty, "App.TextMuted");
        SetResourceReference(TextBrushProperty, "App.Text");
        SetResourceReference(SurfaceBrushProperty, "App.Surface");
        SetResourceReference(HoverBrushProperty, "App.SurfaceHover");
    }

    public IReadOnlyList<ChartPoint>? Points { get => (IReadOnlyList<ChartPoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public bool IsLine { get => (bool)GetValue(IsLineProperty); set => SetValue(IsLineProperty, value); }
    public string FirstName { get => (string)GetValue(FirstNameProperty); set => SetValue(FirstNameProperty, value); }
    public string SecondName { get => (string)GetValue(SecondNameProperty); set => SetValue(SecondNameProperty, value); }
    public Brush? FirstBrush { get => (Brush?)GetValue(FirstBrushProperty); set => SetValue(FirstBrushProperty, value); }
    public Brush? SecondBrush { get => (Brush?)GetValue(SecondBrushProperty); set => SetValue(SecondBrushProperty, value); }
    public Brush? GridBrush { get => (Brush?)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public Brush? BaselineBrush { get => (Brush?)GetValue(BaselineBrushProperty); set => SetValue(BaselineBrushProperty, value); }
    public Brush? LabelBrush { get => (Brush?)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    public Brush? SurfaceBrush { get => (Brush?)GetValue(SurfaceBrushProperty); set => SetValue(SurfaceBrushProperty, value); }
    public Brush? HoverBrush { get => (Brush?)GetValue(HoverBrushProperty); set => SetValue(HoverBrushProperty, value); }

    /// <summary>The position whose amounts are shown, or -1.</summary>
    internal int Pointed
    {
        get => _pointed;
        set
        {
            if (_pointed != value)
            {
                _pointed = value;
                InvalidateVisual();
            }
        }
    }

    private static DependencyProperty Register<T>(string name, T value, PropertyChangedCallback? changed = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(TrendChart), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender, changed));

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 200 : availableSize.Height);

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        var x = e.GetPosition(this).X;
        Pointed = Points is { Count: > 0 } points && _plot.Width > 0 && x >= _plot.Left && x < _plot.Right ? (int)((x - _plot.Left) / (_plot.Width / points.Count)) : -1;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Pointed = -1;
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        Pointed = -1;
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (Points is { Count: > 0 } points && e.Key is Key.Left or Key.Right)
        {
            Pointed = Pointed < 0 ? points.Count - 1 : Math.Clamp(Pointed + (e.Key == Key.Right ? 1 : -1), 0, points.Count - 1);
            e.Handled = true;
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // so the mouse is seen everywhere
        if (Points is not { Count: > 0 } points || ActualWidth < 80 || ActualHeight < 60 || FirstBrush is not { } first || SecondBrush is not { } second
            || LabelBrush is not { } label)
        {
            return;
        }

        var hasSecond = points.Any(p => p.Second is not null);
        var amounts = points.Select(p => p.First).Concat(points.Select(p => p.Second ?? 0m)).ToList();
        var ticks = ChartScale.Ticks(amounts.Min(), amounts.Max());
        var tickTexts = ticks.Select(t => Text(ChartScale.Compact(t), AxisText, label)).ToList();
        var left = Math.Ceiling(tickTexts.Max(t => t.Width)) + 8;
        _plot = new Rect(left, Top, Math.Max(1, ActualWidth - left - 2), ActualHeight - Top - Bottom);
        var (low, high) = ((double)ticks[0], (double)ticks[^1]);
        double Y(decimal amount) => _plot.Bottom - (((double)amount - low) / (high - low) * _plot.Height);
        var slot = _plot.Width / points.Count;
        if (Pointed >= 0 && Pointed < points.Count)
        {
            drawingContext.DrawRectangle(HoverBrush, null, new Rect(_plot.Left + (slot * Pointed), _plot.Top, slot, _plot.Height));
        }

        var grid = Line(GridBrush, 1);
        for (var i = 0; i < ticks.Count; i++)
        {
            var y = Math.Round(Y(ticks[i])) + 0.5;
            drawingContext.DrawLine(ticks[i] == 0 ? Line(BaselineBrush, 1) : grid, new Point(_plot.Left, y), new Point(_plot.Right, y));
            drawingContext.DrawText(tickTexts[i], new Point(left - 6 - tickTexts[i].Width, y - (tickTexts[i].Height / 2)));
        }

        // Only as many dates as fit, counted from the last one.
        var labels = points.Select(p => Text(p.Label, AxisText, label)).ToList();
        var every = Math.Max(1, (int)Math.Ceiling((labels.Max(l => l.Width) + 10) / slot));
        for (var i = points.Count - 1; i >= 0; i -= every)
        {
            var x = _plot.Left + (slot * (i + 0.5)) - (labels[i].Width / 2);
            drawingContext.DrawText(labels[i], new Point(Math.Clamp(x, 0, Math.Max(0, ActualWidth - labels[i].Width)), _plot.Bottom + 5));
        }

        if (IsLine)
        {
            DrawLine(drawingContext, points.Select((p, i) => new Point(_plot.Left + (slot * (i + 0.5)), Y(p.First))).ToList(), first);
            if (hasSecond)
            {
                DrawLine(drawingContext, points.Select((p, i) => new Point(_plot.Left + (slot * (i + 0.5)), Y(p.Second ?? 0m))).ToList(), second);
            }
        }
        else
        {
            var count = hasSecond ? 2 : 1;
            var width = Math.Max(1, Math.Min(26, ((slot * 0.72) - (count - 1)) / count));
            var gap = width > 4 ? 2 : 0;
            for (var i = 0; i < points.Count; i++)
            {
                var x = _plot.Left + (slot * (i + 0.5)) - (((width * count) + (gap * (count - 1))) / 2);
                DrawColumn(drawingContext, x, width, Y(0m), Y(points[i].First), first);
                if (hasSecond)
                {
                    DrawColumn(drawingContext, x + width + gap, width, Y(0m), Y(points[i].Second ?? 0m), second);
                }
            }
        }

        if (Pointed >= 0 && Pointed < points.Count)
        {
            DrawDetails(drawingContext, points[Pointed], _plot.Left + (slot * (Pointed + 0.5)), slot, hasSecond, first, second);
        }
    }

    private static void DrawColumn(DrawingContext context, double x, double width, double zero, double end, Brush brush)
    {
        var height = Math.Abs(end - zero);
        if (height < 0.5)
        {
            return;
        }

        // Rounded at the end of the amount, straight on the zero line.
        var radius = Math.Min(3, Math.Min(width / 2, height));
        var (inner, sweep) = end < zero ? (end + radius, SweepDirection.Clockwise) : (end - radius, SweepDirection.Counterclockwise);
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(x, zero), isFilled: true, isClosed: true);
            g.LineTo(new Point(x, inner), false, false);
            g.ArcTo(new Point(x + radius, end), new Size(radius, radius), 0, false, sweep, false, false);
            g.LineTo(new Point(x + width - radius, end), false, false);
            g.ArcTo(new Point(x + width, inner), new Size(radius, radius), 0, false, sweep, false, false);
            g.LineTo(new Point(x + width, zero), false, false);
        }

        shape.Freeze();
        context.DrawGeometry(brush, null, shape);
    }

    private void DrawLine(DrawingContext context, List<Point> points, Brush brush)
    {
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(points[0], isFilled: false, isClosed: false);
            g.PolyLineTo(points.Skip(1).ToList(), true, true);
        }

        shape.Freeze();
        context.DrawGeometry(null, Line(brush, 2), shape);
        for (var i = 0; i < points.Count; i++)
        {
            if (points.Count <= 16 || i == Pointed)
            {
                context.DrawEllipse(brush, Line(SurfaceBrush, 2), points[i], 5, 5);
            }
        }
    }

    private void DrawDetails(DrawingContext context, ChartPoint point, double middle, double slot, bool hasSecond, Brush first, Brush second)
    {
        var (text, label) = (TextBrush ?? Brushes.Black, LabelBrush ?? Brushes.Gray);
        var title = Text(point.Period, 12, label);
        List<(Brush Brush, FormattedText Text)> lines = [(first, Text($"{FirstName} {Application.Sales.TillMath.Rs(point.First)}", 13, text))];
        if (hasSecond)
        {
            lines.Add((second, Text($"{SecondName} {Application.Sales.TillMath.Rs(point.Second ?? 0m)}", 13, text)));
        }

        var width = Math.Max(title.Width, lines.Max(l => l.Text.Width) + 16) + 20;
        var height = title.Height + lines.Sum(l => l.Text.Height + 3) + 14;
        var x = middle + (slot / 2) + 6 + width <= ActualWidth ? middle + (slot / 2) + 6 : Math.Max(0, middle - (slot / 2) - 6 - width);
        context.DrawRoundedRectangle(SurfaceBrush, Line(BaselineBrush, 1), new Rect(Math.Round(x) + 0.5, 2.5, Math.Round(width), Math.Round(height)), 6, 6);
        context.DrawText(title, new Point(x + 10, 8));
        var y = 8 + title.Height + 3;
        foreach (var line in lines)
        {
            context.DrawRoundedRectangle(line.Brush, null, new Rect(x + 10, y + (line.Text.Height / 2) - 5, 10, 10), 2, 2);
            context.DrawText(line.Text, new Point(x + 26, y));
            y += line.Text.Height + 3;
        }
    }

    private static Pen Line(Brush? brush, double thickness)
    {
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (pen.CanFreeze)
        {
            pen.Freeze();
        }

        return pen;
    }

    private FormattedText Text(string text, double size, Brush brush) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush,
        VisualTreeHelper.GetDpi(this).PixelsPerDip);
}

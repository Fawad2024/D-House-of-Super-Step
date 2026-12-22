using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Size = System.Windows.Size;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>
/// Draws a Code 128 barcode (bars on a white quiet zone, with the readable value underneath) so staff can check the
/// code that labels will carry. Bars are always black on white: scanners need that contrast in both themes.
/// </summary>
public sealed class BarcodeView : FrameworkElement
{
    /// <summary>A barcode is always drawn left to right, also in the Urdu layout.</summary>
    public BarcodeView() => FlowDirection = FlowDirection.LeftToRight;

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(string), typeof(BarcodeView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    private const double QuietModules = 10;
    private const double TextHeight = 16;

    public string? Value
    {
        get => (string?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        string.IsNullOrEmpty(Value) ? default : new Size(double.IsInfinity(availableSize.Width) ? 260 : availableSize.Width, Math.Min(availableSize.Height, 76));

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        if (string.IsNullOrEmpty(Value))
        {
            return;
        }

        IReadOnlyList<int> widths;
        try
        {
            widths = Code128.Encode(Value);
        }
        catch (DomainException)
        {
            return;
        }

        var totalModules = widths.Sum() + (2 * QuietModules);
        var module = Math.Max(1, Math.Floor(ActualWidth / totalModules));
        var barcodeWidth = totalModules * module;
        var barHeight = Math.Max(20, ActualHeight - TextHeight - 4);
        var left = HorizontalAlignment == HorizontalAlignment.Center ? Math.Max(0, Math.Floor((ActualWidth - barcodeWidth) / 2)) : 0;
        drawingContext.DrawRectangle(Brushes.White, null, new Rect(left, 0, barcodeWidth, ActualHeight));

        var x = left + (QuietModules * module);
        for (var i = 0; i < widths.Count; i++)
        {
            var width = widths[i] * module;
            if (i % 2 == 0)
            {
                drawingContext.DrawRectangle(Brushes.Black, null, new Rect(x, 2, width, barHeight));
            }

            x += width;
        }

        var text = new FormattedText(Value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Consolas"), 12, Brushes.Black,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawingContext.DrawText(text, new Point(left + Math.Max(0, (barcodeWidth - text.Width) / 2), barHeight + 4));
    }
}

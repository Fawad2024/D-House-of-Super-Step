using System.Windows;
using System.Windows.Controls;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>
/// A grid inside a <see cref="ScrollViewer"/> that fills the visible height like a normal grid and grows, so that it
/// scrolls, only when its rows need more. A plain grid in a scroll viewer is measured without a limit: its "*" rows
/// lose their meaning and a list in one of them builds every row.
/// </summary>
public sealed class FillGrid : Grid
{
    /// <summary>The height to fill: bind it to the scroll viewer's ViewportHeight.</summary>
    public static readonly DependencyProperty FillHeightProperty = DependencyProperty.Register(
        nameof(FillHeight), typeof(double), typeof(FillGrid), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double FillHeight
    {
        get => (double)GetValue(FillHeightProperty);
        set => SetValue(FillHeightProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var needed = base.MeasureOverride(new Size(constraint.Width, FillHeight));
        if (needed.Height > FillHeight)
        {
            needed = base.MeasureOverride(new Size(constraint.Width, needed.Height));
        }

        return new Size(needed.Width, Math.Max(FillHeight, needed.Height));
    }
}

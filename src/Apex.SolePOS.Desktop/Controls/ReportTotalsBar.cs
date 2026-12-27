using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Apex.SolePOS.Application.Inventory;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>
/// The totals of a report under its table. They stay in view while the rows scroll, and follow the widths and the
/// sideways scrolling of the columns.
/// </summary>
public sealed class ReportTotalsBar : Canvas
{
    private const double CellPadding = 12; // as the cells of the table

    public static readonly DependencyProperty GridProperty = DependencyProperty.Register(nameof(Grid), typeof(DataGrid), typeof(ReportTotalsBar),
        new PropertyMetadata(null, (d, e) => ((ReportTotalsBar)d).Follow(e.OldValue as DataGrid, e.NewValue as DataGrid)));

    public static readonly DependencyProperty TableProperty = DependencyProperty.Register(nameof(Table), typeof(ReportTable), typeof(ReportTotalsBar),
        new PropertyMetadata(null, (d, _) => ((ReportTotalsBar)d).Build()));

    private ScrollViewer? _scroll;

    public ReportTotalsBar()
    {
        ClipToBounds = true;
        Height = 38;
        Visibility = Visibility.Collapsed;
    }

    public DataGrid? Grid { get => (DataGrid?)GetValue(GridProperty); set => SetValue(GridProperty, value); }

    public ReportTable? Table { get => (ReportTable?)GetValue(TableProperty); set => SetValue(TableProperty, value); }

    private void Follow(DataGrid? old, DataGrid? grid)
    {
        if (old is not null)
        {
            old.LayoutUpdated -= OnLayoutUpdated;
        }

        if (grid is not null)
        {
            grid.LayoutUpdated += OnLayoutUpdated;
        }
    }

    private void Build()
    {
        Children.Clear();
        if (Table is not { Totals: { } totals, Rows.Count: > 0 } table)
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        var spoken = new List<string>();
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var text = ReportTableColumns.TextOf(table.Columns[i].Kind, totals[i]);
            var block = new TextBlock
            {
                Text = text,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                Padding = new Thickness(CellPadding, 9, CellPadding, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = ReportTableColumns.IsAmount(table.Columns[i].Kind) ? TextAlignment.Right : TextAlignment.Left,
            };
            block.SetResourceReference(TextBlock.ForegroundProperty, "App.Text");
            Children.Add(block);
            if (text.Length > 0)
            {
                spoken.Add($"{table.Columns[i].Name} {text}");
            }
        }

        AutomationProperties.SetName(this, "Totals: " + string.Join(", ", spoken));
        Visibility = Visibility.Visible;
        Align();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => Align();

    /// <summary>Puts every total under its column. Only what moved is changed, so the layout comes to rest.</summary>
    private void Align()
    {
        if (Grid is not { } grid || Visibility != Visibility.Visible || grid.Columns.Count != Children.Count)
        {
            return;
        }

        _scroll ??= Find(grid);
        var left = 1 - (_scroll?.HorizontalOffset ?? 0); // 1: the inner edge of the table
        for (var i = 0; i < Children.Count; i++)
        {
            var (block, width) = ((TextBlock)Children[i], grid.Columns[i].ActualWidth);
            if (block.Width != width)
            {
                block.Width = width;
            }

            if (GetLeft(block) != left)
            {
                SetLeft(block, left);
            }

            left += width;
        }
    }

    private static ScrollViewer? Find(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? Find(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Apex.SolePOS.Application.Inventory;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>
/// Shows a <see cref="ReportTable"/> in a grid: each report has its own columns, so they are built from the report's
/// column list. Rows are arrays, so a column binds to its position; numbers, money and dates keep their type. A grid
/// that cannot be sorted also shows the totals as its last, bold row.
/// </summary>
public static class ReportTableColumns
{
    public static readonly DependencyProperty TableProperty =
        DependencyProperty.RegisterAttached("Table", typeof(ReportTable), typeof(ReportTableColumns), new PropertyMetadata(null, OnTableChanged));

    /// <summary>Shows the totals as the last row also in a grid whose sorting is done by its page (the Reports page).</summary>
    public static readonly DependencyProperty AppendTotalsProperty =
        DependencyProperty.RegisterAttached("AppendTotals", typeof(bool), typeof(ReportTableColumns), new PropertyMetadata(false));

    public static bool GetAppendTotals(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(AppendTotalsProperty);
    }

    public static void SetAppendTotals(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(AppendTotalsProperty, value);
    }

    public static ReportTable? GetTable(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (ReportTable?)element.GetValue(TableProperty);
    }

    public static void SetTable(DependencyObject element, ReportTable? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(TableProperty, value);
    }

    private static void OnTableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
        {
            return;
        }

        grid.ItemsSource = null;
        grid.Columns.Clear();
        grid.LoadingRow -= OnLoadingRow;
        if (e.NewValue is not ReportTable table)
        {
            return;
        }

        for (var i = 0; i < table.Columns.Count; i++)
        {
            grid.Columns.Add(Column(table.Columns[i], i));
        }

        if (table.BoldRows is { Count: > 0 })
        {
            grid.LoadingRow += OnLoadingRow;
        }

        if (table.Totals is { } totals && table.Rows.Count > 0 && (!grid.CanUserSortColumns || GetAppendTotals(grid)))
        {
            grid.LoadingRow -= OnLoadingRow;
            grid.LoadingRow += OnLoadingRow;
            grid.ItemsSource = table.Rows.Append(totals).ToList();
        }
        else
        {
            grid.ItemsSource = table.Rows;
        }
    }

    private static DataGridTextColumn Column(ReportColumn column, int index)
    {
        var result = new DataGridTextColumn
        {
            Header = column.Name,
            Binding = new Binding($"[{index}]") { Mode = BindingMode.OneWay, StringFormat = FormatOf(column.Kind) },
            SortMemberPath = $"[{index}]",
            Width = DataGridLength.Auto,
            MinWidth = column.Kind == ReportColumnKind.Text ? 60 : 105,
            MaxWidth = 560,
        };
        if (column.Kind is ReportColumnKind.Number or ReportColumnKind.Money or ReportColumnKind.UnitCost or ReportColumnKind.Percent)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            result.ElementStyle = style;

            var header = new Style(typeof(DataGridColumnHeader), System.Windows.Application.Current.TryFindResource(typeof(DataGridColumnHeader)) as Style);
            header.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Right));
            result.HeaderStyle = header;
        }

        return result;
    }

    private static void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        var table = sender is DataGrid grid ? GetTable(grid) : null;
        var isTotal = table is not null && (ReferenceEquals(e.Row.Item, table.Totals) || table.BoldRows?.Any(i => ReferenceEquals(e.Row.Item, table.Rows[i])) == true);
        e.Row.FontWeight = isTotal ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private static string? FormatOf(ReportColumnKind kind) => kind switch
    {
        ReportColumnKind.Number => "{0:#,##0}",
        ReportColumnKind.Money => "{0:#,##0.00}",
        ReportColumnKind.UnitCost => "{0:#,##0.00##}",
        ReportColumnKind.Percent => "{0:0.00'%'}", // inside the braces, so an empty value shows nothing
        ReportColumnKind.Date => "{0:dd MMM yyyy}",
        ReportColumnKind.DateTime => "{0:dd MMM yyyy  hh:mm tt}",
        _ => null,
    };
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Apex.SolePOS.Application.Inventory;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>
/// Shows a <see cref="ReportTable"/> in a grid: each report has its own columns, so they are built from the report's
/// column list. Rows are arrays, so a column binds to its position; numbers, money and dates keep their type. A grid
/// that cannot be sorted also shows the totals as its last, bold row; the Reports page keeps them in a <see cref="ReportTotalsBar"/>.
/// </summary>
public static class ReportTableColumns
{
    public static readonly DependencyProperty TableProperty =
        DependencyProperty.RegisterAttached("Table", typeof(ReportTable), typeof(ReportTableColumns), new PropertyMetadata(null, OnTableChanged));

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
            var column = Column(table.Columns[i], i);
            if (table.Totals is { } sums && grid.CanUserSortColumns)
            {
                // The totals are outside the grid, so the column must leave room for them (about 8 for a bold digit, and the padding).
                column.MinWidth = Math.Clamp((TextOf(table.Columns[i].Kind, sums[i]).Length * 8) + 28, column.MinWidth, column.MaxWidth);
            }

            grid.Columns.Add(column);
        }

        if (table.BoldRows is { Count: > 0 })
        {
            grid.LoadingRow += OnLoadingRow;
        }

        if (table.Totals is { } totals && table.Rows.Count > 0 && !grid.CanUserSortColumns)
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
            MinWidth = column.Kind switch { ReportColumnKind.Text => 60, ReportColumnKind.Number or ReportColumnKind.Percent => 76, _ => 105 },
            MaxWidth = 560,
        };
        if (IsAmount(column.Kind))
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

    internal static bool IsAmount(ReportColumnKind kind) =>
        kind is ReportColumnKind.Number or ReportColumnKind.Money or ReportColumnKind.UnitCost or ReportColumnKind.Percent;

    /// <summary>A value as the table shows it.</summary>
    internal static string TextOf(ReportColumnKind kind, object? value) =>
        value is null ? string.Empty : value is IFormattable && FormatOf(kind) is { } format
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, format, value)
            : value.ToString() ?? string.Empty;

    private static string? FormatOf(ReportColumnKind kind) => kind switch
    {
        ReportColumnKind.Number => "{0:#,##0}",
        ReportColumnKind.Money => "{0:#,##0.00}",
        ReportColumnKind.UnitCost => "{0:#,##0.00##}",
        ReportColumnKind.Percent => "{0:0.00'%'}", // inside the braces, so an empty value shows nothing
        ReportColumnKind.Date => "{0:dd-MMM-yyyy}",
        ReportColumnKind.DateTime => "{0:dd-MMM-yyyy  hh:mm tt}",
        _ => null,
    };
}

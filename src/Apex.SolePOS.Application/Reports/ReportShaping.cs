using System.Globalization;
using System.Text;
using Apex.SolePOS.Application.Inventory;

namespace Apex.SolePOS.Application.Reports;

/// <summary>
/// What the Reports page does with a report on the screen: search, sort and group. The result is again a
/// <see cref="ReportTable"/>, and exactly that table is printed and saved, so a file always shows the figures of the screen.
/// </summary>
public static class ReportShaping
{
    /// <summary>
    /// The columns whose total is the sum of the rows (pieces, sales). Balances, averages and percentages are not:
    /// their total stays as the report made it, and is left out once rows are hidden.
    /// </summary>
    public static IReadOnlySet<int> SummableColumns(ReportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var result = new HashSet<int>();
        if (table.Totals is not { } totals)
        {
            return result;
        }

        for (var c = 0; c < table.Columns.Count && c < totals.Length; c++)
        {
            if (table.Columns[c].Kind is not (ReportColumnKind.Number or ReportColumnKind.Money) || Number(totals[c]) is not { } total)
            {
                continue;
            }

            var sum = 0m;
            var ok = true;
            foreach (var row in table.Rows.Where((_, i) => table.BoldRows?.Contains(i) != true))
            {
                switch (c < row.Length ? row[c] : null)
                {
                    case null:
                        break;
                    case var value when Number(value) is { } number:
                        sum += number;
                        break;
                    default:
                        ok = false;
                        break;
                }
            }

            if (ok && sum == total)
            {
                result.Add(c);
            }
        }

        return result;
    }

    /// <summary>The rows that contain every word of <paramref name="search"/> in any column; summed totals follow the rows that are left.</summary>
    public static ReportTable Search(ReportTable table, string? search)
    {
        ArgumentNullException.ThrowIfNull(table);
        var words = (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return table;
        }

        var summable = SummableColumns(table);
        var rows = table.Rows.Where((row, i) => table.BoldRows?.Contains(i) != true && words.All(w => row.Any(v => Text(v).Contains(w, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        return table with
        {
            Rows = rows,
            BoldRows = null,
            Totals = Totals(table, rows, summable),
            Note = Join(table.Note, $"Only rows with \"{string.Join(' ', words)}\": {rows.Count} of {table.Rows.Count - (table.BoldRows?.Count ?? 0)}."),
        };
    }

    /// <summary>
    /// Sorted by one column (empty cells last). A statement whose order means something (bold sub-total rows) keeps its
    /// order.
    /// </summary>
    public static ReportTable Sort(ReportTable table, int column, bool descending)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (column < 0 || column >= table.Columns.Count || table.BoldRows is { Count: > 0 })
        {
            return table;
        }

        var comparer = Comparer<object?[]>.Create((a, b) => Compare(Cell(a, column), Cell(b, column), descending));
        return table with { Rows = [.. table.Rows.Order(comparer)] };
    }

    /// <summary>
    /// The rows under a heading for each value of one column, each heading with the count and the sums of its rows.
    /// The grand total stays the same.
    /// </summary>
    public static ReportTable Group(ReportTable table, int column)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (column < 0 || column >= table.Columns.Count || table.BoldRows is { Count: > 0 } || table.Rows.Count == 0)
        {
            return table;
        }

        var summable = SummableColumns(table);
        var rows = new List<object?[]>();
        var bold = new List<int>();
        var groups = table.Rows.GroupBy(r => Text(Cell(r, column)), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.First(), Comparer<object?[]>.Create((a, b) =>
            Compare(Cell(a, column), Cell(b, column), descending: false)));
        foreach (var group in groups)
        {
            var heading = new object?[table.Columns.Count];
            var count = group.Count();
            heading[0] = $"{(group.Key.Length == 0 ? "(empty)" : group.Key)} · {count} {(count == 1 ? "row" : "rows")}";
            foreach (var c in summable.Where(c => c > 0))
            {
                heading[c] = Sum(group, c, table.Columns[c].Kind);
            }

            bold.Add(rows.Count);
            rows.Add(heading);
            rows.AddRange(group);
        }

        return table with { Rows = rows, BoldRows = bold, Note = Join(table.Note, $"Grouped by {table.Columns[column].Name}.") };
    }

    /// <summary>One page of rows, counted from 1.</summary>
    public static IReadOnlyList<object?[]> Page(ReportTable table, int page, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        return [.. table.Rows.Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize)];
    }

    public static int PageCount(ReportTable table, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(table);
        return Math.Max(1, (table.Rows.Count + pageSize - 1) / pageSize);
    }

    /// <summary>The text of a cell as the screen and the files show it.</summary>
    public static string Format(object? value, ReportColumnKind kind) => value switch
    {
        null => string.Empty,
        int i => i.ToString("#,##0", CultureInfo.InvariantCulture),
        decimal d => kind switch
        {
            ReportColumnKind.Number => d.ToString("#,##0", CultureInfo.InvariantCulture),
            ReportColumnKind.UnitCost => d.ToString("#,##0.00##", CultureInfo.InvariantCulture),
            ReportColumnKind.Percent => d.ToString("0.00", CultureInfo.InvariantCulture) + "%",
            _ => d.ToString("#,##0.00", CultureInfo.InvariantCulture),
        },
        DateTime t => kind == ReportColumnKind.Date ? t.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) : t.ToString("dd MMM yyyy hh:mm tt", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("dd MMM yyyy", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>
    /// A CSV file (UTF-8, comma-separated, quoted where needed): the heading lines, the columns, the rows and the totals.
    /// Numbers are written plainly (1234.50) so a spreadsheet reads them as numbers; article numbers stay text.
    /// </summary>
    public static void WriteCsv(ReportTable table, IReadOnlyList<string> heading, Stream destination, IReadOnlyList<string>? footer = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(heading);
        ArgumentNullException.ThrowIfNull(destination);
        using var writer = new StreamWriter(destination, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true);
        foreach (var line in heading)
        {
            writer.WriteLine(Quote(line));
        }

        writer.WriteLine();
        writer.WriteLine(string.Join(',', table.Columns.Select(c => Quote(c.Name))));
        foreach (var row in table.Rows)
        {
            writer.WriteLine(CsvRow(table, row));
        }

        if (table.Totals is { } totals)
        {
            writer.WriteLine(CsvRow(table, totals));
        }

        if (!string.IsNullOrWhiteSpace(table.Note))
        {
            writer.WriteLine();
            writer.WriteLine(Quote(table.Note));
        }

        if (footer is { Count: > 0 })
        {
            writer.WriteLine();
            foreach (var line in footer)
            {
                writer.WriteLine(Quote(line));
            }
        }
    }

    private static string CsvRow(ReportTable table, object?[] row) => string.Join(',', table.Columns.Select((column, c) => Quote(Cell(row, c) switch
    {
        null => string.Empty,
        int i => i.ToString(CultureInfo.InvariantCulture),
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        DateTime t => column.Kind == ReportColumnKind.Date ? t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        var value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    })));

    /// <summary>Quoted when needed. A text starting with =, +, - or @ gets a leading apostrophe so a spreadsheet never runs it as a formula.</summary>
    private static string Quote(string text)
    {
        if (text.Length > 0 && text[0] is '=' or '+' or '@' or '\t' or '\r' || (text.Length > 1 && text[0] == '-' && !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out _)))
        {
            text = "'" + text;
        }

        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;
    }

    private static object?[]? Totals(ReportTable table, IReadOnlyList<object?[]> rows, IReadOnlySet<int> summable)
    {
        if (table.Totals is not { } totals)
        {
            return null;
        }

        var result = new object?[totals.Length];
        for (var c = 0; c < totals.Length; c++)
        {
            result[c] = summable.Contains(c) ? Sum(rows, c, table.Columns[c].Kind) : c == 0 && totals[c] is string ? "Total" : null;
        }

        return result;
    }

    private static object Sum(IEnumerable<object?[]> rows, int column, ReportColumnKind kind)
    {
        var sum = rows.Sum(r => Number(Cell(r, column)) ?? 0m);
        return kind == ReportColumnKind.Number && rows.All(r => Cell(r, column) is null or int) ? (object)(int)sum : sum;
    }

    private static object? Cell(object?[] row, int column) => column < row.Length ? row[column] : null;

    private static decimal? Number(object? value) => value switch
    {
        int i => i,
        long l => l,
        decimal d => d,
        _ => null,
    };

    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        DateTime t => t.ToString("dd MMM yyyy hh:mm tt", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("dd MMM yyyy", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static int Compare(object? a, object? b, bool descending)
    {
        if (a is null || b is null)
        {
            return a is null ? (b is null ? 0 : 1) : -1; // empty cells last, either way
        }

        int result;
        if (Number(a) is { } x && Number(b) is { } y)
        {
            result = x.CompareTo(y);
        }
        else if (a.GetType() == b.GetType() && a is IComparable comparable)
        {
            result = comparable.CompareTo(b);
        }
        else
        {
            result = string.Compare(Text(a), Text(b), StringComparison.OrdinalIgnoreCase);
        }

        return descending ? -result : result;
    }

    private static string? Join(string? note, string extra) => string.IsNullOrWhiteSpace(note) ? extra : $"{note} {extra}";
}

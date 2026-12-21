using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Inventory;
using ClosedXML.Excel;

namespace Apex.SolePOS.Infrastructure.Spreadsheets;

/// <summary>Writes a report to one Excel sheet: title, subtitle, a header row, the rows, the totals and the note.</summary>
public sealed class ReportExporter : IReportExporter
{
    public void Write(ReportTable report, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(report);
        Write(report, destination, [report.Title, report.Subtitle], [], bigLines: 1);
    }

    public void Write(ReportTable report, Stream destination, IReadOnlyList<string> heading, IReadOnlyList<string> footer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(heading);
        ArgumentNullException.ThrowIfNull(footer);
        Write(report, destination, heading, footer, bigLines: Math.Min(1, heading.Count));
    }

    private static void Write(ReportTable report, Stream destination, IReadOnlyList<string> heading, IReadOnlyList<string> footer, int bigLines)
    {
        ArgumentNullException.ThrowIfNull(destination);
        using var workbook = new XLWorkbook();
        var name = new string([.. report.Title.Where(c => c is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':'))]);
        var sheet = workbook.AddWorksheet(name.Length > 31 ? name[..31] : name);
        for (var i = 0; i < heading.Count; i++)
        {
            var cell = sheet.Cell(i + 1, 1);
            cell.Value = heading[i];
            if (i < bigLines || heading[i] == report.Title)
            {
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontSize = 14;
            }
        }

        var headerRow = heading.Count + 2;
        for (var c = 0; c < report.Columns.Count; c++)
        {
            var cell = sheet.Cell(headerRow, c + 1);
            cell.Value = report.Columns[c].Name;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EDE7DD");
        }

        var row = headerRow + 1;
        foreach (var values in report.Rows)
        {
            WriteRow(sheet, row, report.Columns, values);
            if (report.BoldRows?.Contains(row - headerRow - 1) == true)
            {
                sheet.Row(row).Style.Font.Bold = true;
            }

            row++;
        }

        if (report.Totals is { } totals)
        {
            WriteRow(sheet, row, report.Columns, totals);
            sheet.Row(row).Style.Font.Bold = true;
            row++;
        }

        if (!string.IsNullOrWhiteSpace(report.Note))
        {
            sheet.Cell(row + 1, 1).Value = report.Note;
            sheet.Cell(row + 1, 1).Style.Font.Italic = true;
            row++;
        }

        row++;
        foreach (var line in footer)
        {
            sheet.Cell(++row, 1).Value = line;
            sheet.Cell(row, 1).Style.Font.FontColor = XLColor.FromHtml("#5E635F");
        }

        // Printed from Excel: A4, turned for wide reports, one page wide, the column headings on every page, page numbers.
        sheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
        sheet.PageSetup.PageOrientation = report.Columns.Count > 7 ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.SetRowsToRepeatAtTop(headerRow, headerRow);
        sheet.PageSetup.Footer.Right.AddText("Page &P of &N");
        if (footer.Count > 0)
        {
            sheet.PageSetup.Footer.Left.AddText(footer[0]);
        }

        sheet.SheetView.FreezeRows(headerRow);
        if (report.Rows.Count > 0)
        {
            sheet.Range(headerRow, 1, headerRow + report.Rows.Count, report.Columns.Count).SetAutoFilter();
        }

        sheet.Columns(1, report.Columns.Count).AdjustToContents(headerRow, Math.Min(row, headerRow + 500));
        foreach (var column in sheet.Columns(1, report.Columns.Count))
        {
            if (column.Width > 60)
            {
                column.Width = 60;
            }
        }

        workbook.SaveAs(destination);
    }

    private static void WriteRow(IXLWorksheet sheet, int row, IReadOnlyList<ReportColumn> columns, object?[] values)
    {
        for (var c = 0; c < columns.Count && c < values.Length; c++)
        {
            var cell = sheet.Cell(row, c + 1);
            switch (values[c])
            {
                case null:
                    break;
                case int i:
                    cell.Value = i;
                    cell.Style.NumberFormat.Format = "#,##0";
                    break;
                case decimal d:
                    cell.Value = d;
                    cell.Style.NumberFormat.Format = columns[c].Kind switch
                    {
                        ReportColumnKind.UnitCost => "#,##0.00##",
                        ReportColumnKind.Percent => "0.00\"%\"", // the value is already in hundredths
                        _ => "#,##0.00",
                    };
                    break;
                case DateTime t:
                    cell.Value = t;
                    cell.Style.NumberFormat.Format = columns[c].Kind == ReportColumnKind.Date ? "dd-mmm-yyyy" : "dd-mmm-yyyy hh:mm AM/PM";
                    break;
                default:
                    // Text is written as text so that article numbers such as 0123 keep their leading zero.
                    cell.Value = Convert.ToString(values[c], System.Globalization.CultureInfo.CurrentCulture);
                    break;
            }
        }
    }
}

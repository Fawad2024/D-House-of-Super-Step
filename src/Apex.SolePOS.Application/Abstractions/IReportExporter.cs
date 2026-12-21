using Apex.SolePOS.Application.Inventory;

namespace Apex.SolePOS.Application.Abstractions;

/// <summary>Writes a report to an Excel workbook (implemented in Infrastructure).</summary>
public interface IReportExporter
{
    void Write(ReportTable report, Stream destination);

    /// <summary>
    /// Writes a report of the Reports page: <paramref name="heading"/> above the table (the shop, its address, the title, the
    /// period, the filters, who made it) and <paramref name="footer"/> under it, set up to print on A4 with page numbers.
    /// </summary>
    void Write(ReportTable report, Stream destination, IReadOnlyList<string> heading, IReadOnlyList<string> footer);
}

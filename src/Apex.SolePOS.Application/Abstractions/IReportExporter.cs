using Apex.SolePOS.Application.Inventory;

namespace Apex.SolePOS.Application.Abstractions;

/// <summary>Writes a report to an Excel workbook (implemented in Infrastructure).</summary>
public interface IReportExporter
{
    void Write(ReportTable report, Stream destination);
}

using System.Printing;

namespace Apex.SolePOS.Hardware.Printing;

public sealed record InstalledPrinter(string Name, bool IsDefault);

/// <summary>
/// Lists the printers installed in Windows. Any Windows printer (laser, inkjet, thermal receipt printer with a
/// Windows driver, or "Microsoft Print to PDF") can be used; no specialised POS hardware is required.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Registered and injected as a service.")]
public sealed class WindowsPrinterCatalog
{
    /// <summary>What Windows says about a printer, in plain words. Never throws and never prints.</summary>
    public (string State, bool Ready) DescribeState(string printerName)
    {
        try
        {
            using var server = new LocalPrintServer();
            using var queue = PrintQueues.Find(server, printerName);
            if (queue is null)
            {
                return ("not installed in Windows", false);
            }

            queue.Refresh();
            return queue switch
            {
                { IsOffline: true } or { IsNotAvailable: true } => ("switched off or not connected", false),
                { IsOutOfPaper: true } => ("out of paper", false),
                { IsPaperJammed: true } => ("paper is stuck", false),
                { IsDoorOpened: true } => ("cover is open", false),
                { IsPaused: true } => ("paused in Windows", false),
                { IsInError: true } or { NeedUserIntervention: true } => ("needs attention", false),
                _ => ("ready", true),
            };
        }
        catch (PrintSystemException)
        {
            return ("Windows cannot tell its state", false);
        }
    }

    public IReadOnlyList<InstalledPrinter> GetInstalledPrinters()
    {
        try
        {
            using var server = new LocalPrintServer();
            string? defaultName = null;
            try
            {
                defaultName = LocalPrintServer.GetDefaultPrintQueue()?.FullName;
            }
            catch (PrintQueueException)
            {
                // No default printer configured.
            }

            using var queues = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]);
            return queues
                .Select(q => new InstalledPrinter(q.FullName, string.Equals(q.FullName, defaultName, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(p => p.IsDefault)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (PrintSystemException)
        {
            // The print spooler is stopped or unavailable: printing is optional, so report no printers.
            return [];
        }
    }
}

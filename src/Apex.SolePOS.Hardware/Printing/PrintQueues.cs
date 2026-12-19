using System.Printing;

namespace Apex.SolePOS.Hardware.Printing;

/// <summary>Finds an installed Windows printer queue by the name shown in <see cref="WindowsPrinterCatalog"/>.</summary>
public static class PrintQueues
{
    /// <summary>The queue, or null when no printer of that name is installed. The caller disposes the server.</summary>
    public static PrintQueue? Find(LocalPrintServer server, string printerName)
    {
        ArgumentNullException.ThrowIfNull(server);
        using var queues = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]);
        var match = queues.FirstOrDefault(q => string.Equals(q.FullName, printerName, StringComparison.OrdinalIgnoreCase));
        return match is null ? null : new PrintQueue(server, match.FullName);
    }
}

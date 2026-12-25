using System.IO;
using System.Runtime.InteropServices;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Application.Support;
using Apex.SolePOS.Hardware.Displays;
using Apex.SolePOS.Hardware.Printing;
using Apex.SolePOS.Infrastructure.Environment;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>Looks at this computer and its devices for the Help page and the support package. It prints and changes nothing.</summary>
public sealed class ComputerInspector(WindowsPrinterCatalog printers, DesktopDeployment deployment, AppPaths paths)
{
    /// <summary>Asking Windows about printers can take a moment (a network printer that is off), so it runs in the background.</summary>
    public Task<ComputerDiagnostics> InspectAsync(HardwareSettings settings) => Task.Run(() => new ComputerDiagnostics(
        ProductInfo.Version,
        deployment.IsNetwork ? "Counter of a shop server" : "Standalone PC",
        RuntimeInformation.OSDescription.Trim(),
        $".NET {Environment.Version}, {RuntimeInformation.ProcessArchitecture}",
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        FreeSpace(paths.DataRoot),
        Devices(settings, printers, Screens.All())));

    private static IReadOnlyList<DeviceState> Devices(HardwareSettings settings, WindowsPrinterCatalog printers, IReadOnlyList<ScreenInfo> screens)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var receipt = Printer("Receipt printer", settings.ReceiptPrinter, printers);
        var second = Screens.ForCustomerDisplay(settings.CustomerDisplayScreen);
        return
        [
            receipt,
            Printer("Label printer", settings.LabelPrinter, printers),
            !settings.CashDrawer ? new("Cash drawer", "Not used")
                : receipt.NeedsAttention || settings.ReceiptPrinter is null ? new("Cash drawer", "Needs a working receipt printer", true)
                : new("Cash drawer", "Used, opens through the receipt printer"),
            new("Barcode scanner", settings.BarcodeScanner ? "Used (works like a keyboard)" : "Not used"),
            !settings.CustomerDisplay ? new("Customer display", "Not used")
                : second is null ? new("Customer display", "Second screen not connected", true)
                : new("Customer display", second.Text),
            new("Screens", screens.Count == 0 ? "Not known" : string.Join(", ", screens.Select(s => s.Text))),
        ];
    }

    private static DeviceState Printer(string name, string? printer, WindowsPrinterCatalog printers)
    {
        if (string.IsNullOrWhiteSpace(printer))
        {
            return new(name, "Not used");
        }

        var (state, ready) = printers.DescribeState(printer);
        return new(name, $"{ShownName(printer)}: {state}", !ready);
    }

    /// <summary>"\\OFFICE-PC\HP LaserJet" is shown as "HP LaserJet (network)": the other computer's name is not needed.</summary>
    private static string ShownName(string printer) =>
        printer.StartsWith(@"\\", StringComparison.Ordinal) ? printer[(printer.LastIndexOf('\\') + 1)..] + " (network)" : printer;

    private static long? FreeSpace(string folder)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(folder)) is { Length: > 0 } root && !root.StartsWith(@"\\", StringComparison.Ordinal)
                ? new DriveInfo(root).AvailableFreeSpace
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

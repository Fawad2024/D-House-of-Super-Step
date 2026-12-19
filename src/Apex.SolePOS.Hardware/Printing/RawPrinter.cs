using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Apex.SolePOS.Hardware.Printing;

/// <summary>
/// Sends bytes straight to a Windows printer queue (RAW data type), bypassing the driver's page layout. Used for
/// printer commands such as opening a cash drawer connected to a receipt printer.
/// </summary>
public static partial class RawPrinter
{
    /// <summary>
    /// ESC p 0 25 250: pulse drawer pin 2 for 50 ms on, 500 ms off. Understood by ESC/POS-compatible receipt printers
    /// (Epson, Xprinter, Black Copper, Sewoo and most others sold in Pakistan).
    /// </summary>
    public static ReadOnlySpan<byte> OpenCashDrawerCommand => [0x1B, 0x70, 0x00, 0x19, 0xFA];

    /// <summary>Opens the cash drawer connected to <paramref name="printerName"/>.</summary>
    public static void OpenCashDrawer(string printerName) => Send(printerName, OpenCashDrawerCommand, "Open cash drawer");

    /// <summary>Sends <paramref name="data"/> to the printer. Throws <see cref="IOException"/> when Windows refuses.</summary>
    public static void Send(string printerName, ReadOnlySpan<byte> data, string documentName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        if (!NativeMethods.OpenPrinter(printerName, out var printer, IntPtr.Zero))
        {
            throw Failure($"The printer '{printerName}' could not be opened");
        }

        var docName = Marshal.StringToHGlobalUni(documentName);
        var dataType = Marshal.StringToHGlobalUni("RAW");
        try
        {
            var info = new DocInfo1 { DocName = docName, OutputFile = IntPtr.Zero, DataType = dataType };
            if (NativeMethods.StartDocPrinter(printer, 1, ref info) == 0)
            {
                throw Failure($"The printer '{printerName}' did not accept the job");
            }

            try
            {
                if (!NativeMethods.StartPagePrinter(printer))
                {
                    throw Failure($"The printer '{printerName}' did not accept the job");
                }

                bool written;
                int count;
                unsafe
                {
                    fixed (byte* bytes = data)
                    {
                        written = NativeMethods.WritePrinter(printer, (IntPtr)bytes, data.Length, out count);
                    }
                }

                NativeMethods.EndPagePrinter(printer);
                if (!written || count != data.Length)
                {
                    throw Failure($"The command could not be sent to '{printerName}'");
                }
            }
            finally
            {
                NativeMethods.EndDocPrinter(printer);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(docName);
            Marshal.FreeHGlobal(dataType);
            NativeMethods.ClosePrinter(printer);
        }
    }

    private static IOException Failure(string message) =>
        new($"{message}. Check that it is switched on and connected.", new Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    private struct DocInfo1
    {
        public IntPtr DocName;
        public IntPtr OutputFile;
        public IntPtr DataType;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool OpenPrinter(string printerName, out IntPtr printer, IntPtr defaults);

        [LibraryImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool ClosePrinter(IntPtr printer);

        [LibraryImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true)]
        public static partial int StartDocPrinter(IntPtr printer, int level, ref DocInfo1 docInfo);

        [LibraryImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool EndDocPrinter(IntPtr printer);

        [LibraryImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool StartPagePrinter(IntPtr printer);

        [LibraryImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool EndPagePrinter(IntPtr printer);

        [LibraryImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool WritePrinter(IntPtr printer, IntPtr bytes, int count, out int written);
    }
}

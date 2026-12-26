using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Apex.SolePOS.Hardware.Printing;
using Microsoft.Win32;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// The few places where the program leaves its own windows: dialogs that wait for the person, the printer, other programs
/// and the clipboard. The automatic screen tests replace these, so that a test never waits for a person, prints on paper,
/// opens another program or changes the clipboard; the program itself never replaces them.
/// </summary>
internal static class WindowsShell
{
    /// <summary>Shows one of the program's own windows and waits until it is closed.</summary>
    public static Func<Window, bool?> ShowWindow { get; set; } = window => window.ShowDialog();

    /// <summary>Shows a Windows dialog for choosing a file or folder.</summary>
    public static Func<CommonDialog, Window?, bool?> ShowFileDialog { get; set; } = (dialog, owner) => owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);

    /// <summary>The printers installed in Windows.</summary>
    public static Func<IReadOnlyList<InstalledPrinter>> Printers { get; set; } = () => new WindowsPrinterCatalog().GetInstalledPrinters();

    /// <summary>Shows the Windows print dialog.</summary>
    public static Func<PrintDialog, bool?> ShowPrintDialog { get; set; } = dialog => dialog.ShowDialog();

    /// <summary>Sends pages to the printer chosen in <c>dialog</c>.</summary>
    public static Action<PrintDialog, DocumentPaginator, string> PrintPages { get; set; } = (dialog, pages, title) => dialog.PrintDocument(pages, title);

    /// <summary>Starts another program, or opens a file, folder or link with the program Windows uses for it.</summary>
    public static Func<ProcessStartInfo, Process?> StartProcess { get; set; } = Process.Start;

    /// <summary>Closes the program (it starts again after a restore, or the update's setup goes on).</summary>
    public static Action CloseProgram { get; set; } = () => System.Windows.Application.Current.Shutdown();

    /// <summary>Puts text on the clipboard.</summary>
    public static Action<string> CopyText { get; set; } = Clipboard.SetText;
}

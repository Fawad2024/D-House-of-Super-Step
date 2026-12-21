using System.IO;
using System.Windows;
using System.Windows.Input;
using Apex.SolePOS.Application.Labels;
using Apex.SolePOS.Desktop.Services;
using Serilog;

namespace Apex.SolePOS.Desktop.Views.Labels;

/// <summary>
/// Shows the labels exactly as they print (the first pages of a long job) and prints them on the printer chosen here.
/// The window closes after the labels went to the printer; <see cref="PrintedOn"/> then says where, for the print history.
/// </summary>
public partial class LabelPreviewWindow
{
    private const string AskPrinter = "Choose when printing";
    private const int PreviewPages = 60;

    private readonly LabelPages _pages;
    private readonly string _jobName;

    public LabelPreviewWindow(LabelPages pages, string? printer, IReadOnlyList<string> printers, IReadOnlyList<string> warnings, string jobName)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(printers);
        ArgumentNullException.ThrowIfNull(warnings);
        (_pages, _jobName) = (pages, jobName);
        InitializeComponent();
        Title = "Labels — print preview";
        var labels = pages.LabelCount;
        Heading.Text = $"{labels:N0} {(labels == 1 ? "label" : "labels")}";
        var settings = pages.Settings;
        Summary.Text = settings.Stock == LabelStock.Roll
            ? $"{settings.Describe()} at {settings.Dpi} dots per inch, one label per page."
            : $"{settings.Describe()}: {pages.PageCount:N0} {(pages.PageCount == 1 ? "sheet" : "sheets")}.";
        if (pages.PageCount > PreviewPages)
        {
            Summary.Text += $" The preview shows the first {PreviewPages} pages; all of them print.";
        }

        PrinterBox.Items.Add(AskPrinter);
        foreach (var name in printers.Append(printer).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            PrinterBox.Items.Add(name);
        }

        PrinterBox.SelectedItem = printer is null ? AskPrinter : PrinterBox.Items.Cast<object>().First(i => string.Equals(i as string, printer, StringComparison.OrdinalIgnoreCase));
        if (warnings.Count > 0)
        {
            WarningText.Text = string.Join(Environment.NewLine, warnings);
            WarningPanel.Visibility = Visibility.Visible;
        }

        Viewer.Document = pages.ToFixedDocument(PreviewPages);
        Loaded += (_, _) =>
        {
            if (settings.Stock == LabelStock.Roll)
            {
                Viewer.Zoom = 250;
            }
            else
            {
                Viewer.FitToWidth();
            }
        };
    }

    /// <summary>After printing: the printer's name, or an empty text when it was chosen in the Windows print window; null when nothing printed.</summary>
    public string? PrintedOn { get; private set; }

    private void Print()
    {
        var printer = PrinterBox.SelectedItem as string is { } name && name != AskPrinter ? name : null;
        try
        {
            if (LabelOutput.Print(_pages, printer, _jobName))
            {
                PrintedOn = printer ?? string.Empty;
                Close();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Printing.PrintSystemException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "Labels did not print");
            (ErrorText.Text, ErrorPanel.Visibility) = ($"The labels did not print: {ex.Message} Check the printer, or choose another one, and try again.", Visibility.Visible);
        }
    }

    private void OnPrint(object sender, RoutedEventArgs e) => Print();

    private void OnPrintCommand(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        Print();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

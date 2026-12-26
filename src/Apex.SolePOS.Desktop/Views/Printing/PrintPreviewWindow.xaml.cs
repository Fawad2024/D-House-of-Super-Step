using System.IO;
using System.Windows;
using System.Windows.Input;
using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Desktop.Services;
using Serilog;

namespace Apex.SolePOS.Desktop.Views.Printing;

/// <summary>
/// Shows the pages of a report, voucher, statement, invoice or shift report exactly as they print, with the printer and
/// the copies to choose. The print button of the viewer and Ctrl+P do the same as Print.
/// </summary>
public partial class PrintPreviewWindow
{
    private readonly PrintPreview _preview;
    private readonly Func<string, string?> _pickPdf;

    public PrintPreviewWindow(PrintPreview preview, Func<string, string?> pickPdf)
    {
        ArgumentNullException.ThrowIfNull(preview);
        (_preview, _pickPdf) = (preview, pickPdf);
        InitializeComponent();
        Title = $"{preview.Title} — print preview";
        Heading.Text = preview.Title;
        PdfButton.Visibility = preview.CanSavePdf ? Visibility.Visible : Visibility.Collapsed;
        PrinterChoice.Fill(PrinterBox, preview.Printer);
        for (var copies = 1; copies <= ReceiptSettings.MaxCopies; copies++)
        {
            CopiesBox.Items.Add(copies);
        }

        CopiesBox.SelectedItem = 1;
        var pages = PrintPages.ToFixedDocument(preview.Pages());
        Pages.Text = $"{pages.Pages.Count} {(pages.Pages.Count == 1 ? "page" : "pages")} of {PrintPages.Describe(preview.Paper)}";
        Viewer.Document = pages;
        Loaded += (_, _) =>
        {
            if (preview.Paper == PrintPaper.Roll)
            {
                Viewer.Zoom = 150;
            }
            else
            {
                Viewer.FitToWidth();
            }

            PrintButton.Focus();
        };
    }

    /// <summary>Whether something was sent to a printer.</summary>
    public bool Printed { get; private set; }

    private void Show(string? error, string? done)
    {
        (ErrorText.Text, ErrorPanel.Visibility) = (error ?? string.Empty, error is null ? Visibility.Collapsed : Visibility.Visible);
        (DoneText.Text, DonePanel.Visibility) = (done ?? string.Empty, done is null ? Visibility.Collapsed : Visibility.Visible);
    }

    private async Task PrintAsync()
    {
        if (!PrintButton.IsEnabled)
        {
            return; // a double click prints once
        }

        PrintButton.IsEnabled = false;
        try
        {
            if (PrintPages.Print(_preview, PrinterChoice.Selected(PrinterBox), CopiesBox.SelectedItem is int copies ? copies : 1))
            {
                Printed = true;
                Show(null, $"{_preview.Title} was sent to the printer.");
                if (_preview.AfterPrint is { } after)
                {
                    await after();
                }
            }
        }
        catch (Exception ex) when (DeviceErrors.IsDeviceFailure(ex))
        {
            Log.Warning(ex, "{Title} did not print", _preview.Title);
            Show($"It did not print: {ex.Message} Check the printer, or choose another one, and try again.", null);
        }
        finally
        {
            PrintButton.IsEnabled = true;
        }
    }

    private async void OnPrint(object sender, RoutedEventArgs e) => await PrintAsync();

    private async void OnPrintCommand(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        await PrintAsync();
    }

    private async void OnPdf(object sender, RoutedEventArgs e)
    {
        if (_preview.SavePdf is { } save)
        {
            await save(); // the page checks the permission, asks for the file and writes the activity log
            return;
        }

        if (_pickPdf(string.Concat($"{_preview.Title}.pdf".Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c))) is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(path, PdfFiles.Document(_preview.Pages()));
            Show(null, $"Saved as {Path.GetFileName(path)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "The PDF of {Title} could not be saved", _preview.Title);
            Show("The PDF could not be saved there. Choose another folder, or close the file if it is open in another program.", null);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

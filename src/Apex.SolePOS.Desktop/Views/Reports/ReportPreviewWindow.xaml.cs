using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;

namespace Apex.SolePOS.Desktop.Views.Reports;

/// <summary>
/// Shows the printed pages of a report before printing. Print and Save as PDF go back to the Reports page, which checks
/// the permission and writes them in the activity log (also the viewer's own print button and Ctrl+P).
/// </summary>
public partial class ReportPreviewWindow
{
    private readonly Func<Task> _print;
    private readonly Func<Task>? _pdf;

    public ReportPreviewWindow(string title, FixedDocument pages, bool landscape, Func<Task> print, Func<Task>? pdf)
    {
        ArgumentNullException.ThrowIfNull(pages);
        (_print, _pdf) = (print, pdf);
        InitializeComponent();
        Title = $"{title} — print preview";
        Heading.Text = title;
        Pages.Text = $"{pages.Pages.Count} {(pages.Pages.Count == 1 ? "page" : "pages")} of A4{(landscape ? ", turned sideways" : string.Empty)}";
        PdfButton.Visibility = pdf is null ? Visibility.Collapsed : Visibility.Visible;
        Viewer.Document = pages;
        Loaded += (_, _) => Viewer.FitToWidth();
    }

    private async void OnPrint(object sender, RoutedEventArgs e) => await _print();

    private async void OnPrintCommand(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        await _print();
    }

    private async void OnPdf(object sender, RoutedEventArgs e)
    {
        if (_pdf is not null)
        {
            await _pdf();
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

using System.Diagnostics;
using System.Windows;
using Apex.SolePOS.Desktop.Views;
using Microsoft.Win32;

namespace Apex.SolePOS.Desktop.Services;

public sealed class DialogService(ThemeService themes)
{
    /// <summary>Asks before an important operation. Returns true only when the user chose <paramref name="confirmText"/>.</summary>
    public bool Confirm(string heading, string message, string confirmText = "Yes", string cancelText = "Cancel", bool destructive = false) =>
        Show(MessageKind.Question, heading, message, confirmText, cancelText, destructive);

    public void ShowError(string message, string heading = "Something needs attention") =>
        Show(MessageKind.Error, heading, message, "OK", null, false);

    public void ShowInfo(string message, string heading) =>
        Show(MessageKind.Information, heading, message, "OK", null, false);

    public void ShowSuccess(string message, string heading) =>
        Show(MessageKind.Success, heading, message, "OK", null, false);

    public string? PickFolder(string title, string? initialFolder)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder))
        {
            dialog.InitialDirectory = initialFolder;
        }

        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FolderName : null;
    }

    /// <summary>Lets the user choose a PNG or JPEG image. Returns the file path, or null when cancelled.</summary>
    public string? PickImageFile(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Images (*.png, *.jpg, *.jpeg)|*.png;*.jpg;*.jpeg",
            Multiselect = false,
            CheckFileExists = true,
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Lets the user choose a licence file from Apex Integrated Services (.apexlic). Null when cancelled.</summary>
    public string? PickLicenseFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the licence file",
            Filter = "Licence files (*.apexlic)|*.apexlic",
            Multiselect = false,
            CheckFileExists = true,
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Lets the user choose a signed update file (.apexupdate). Null when cancelled.</summary>
    public string? PickUpdateFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the update file",
            Filter = "Program updates (*.apexupdate)|*.apexupdate",
            Multiselect = false,
            CheckFileExists = true,
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Asks where to save a support package. Returns the file path, or null when cancelled.</summary>
    public string? PickSupportPackageToSave(string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save the support file",
            Filter = "Zip file (*.zip)|*.zip",
            FileName = suggestedName,
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Lets the user choose a backup file (.apexbak, or a .db copy from an earlier version). Null when cancelled.</summary>
    public string? PickBackupFile(string title, string? initialFolder)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Backups (*.apexbak, *.db)|*.apexbak;*.db",
            Multiselect = false,
            CheckFileExists = true,
        };
        if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder))
        {
            dialog.InitialDirectory = initialFolder;
        }

        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Lets the user choose a photo or PDF of a bill. Returns the file path, or null when cancelled.</summary>
    public string? PickReceiptFile(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Photos and PDF files (*.png, *.jpg, *.jpeg, *.pdf)|*.png;*.jpg;*.jpeg;*.pdf",
            Multiselect = false,
            CheckFileExists = true,
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Lets the user choose one or more PNG or JPEG photos. Returns the file paths (empty when cancelled).</summary>
    public IReadOnlyList<string> PickImageFiles(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Photos (*.png, *.jpg, *.jpeg)|*.png;*.jpg;*.jpeg",
            Multiselect = true,
            CheckFileExists = true,
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileNames : [];
    }

    /// <summary>Lets the user choose an Excel workbook to read. Returns the file path, or null when cancelled.</summary>
    public string? PickSpreadsheet(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Excel workbooks (*.xlsx)|*.xlsx",
            Multiselect = false,
            CheckFileExists = true,
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Asks where to save an Excel workbook. Returns the file path, or null when cancelled.</summary>
    public string? PickSpreadsheetToSave(string title, string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = "Excel workbook (*.xlsx)|*.xlsx",
            FileName = suggestedName,
            DefaultExt = ".xlsx",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Asks where to save a CSV file (opens in any spreadsheet). Returns the file path, or null when cancelled.</summary>
    public string? PickCsvToSave(string title, string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = "CSV file (*.csv)|*.csv",
            FileName = suggestedName,
            DefaultExt = ".csv",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Asks where to save a PDF. Returns the file path, or null when cancelled.</summary>
    public string? PickPdfToSave(string title, string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = "PDF file (*.pdf)|*.pdf",
            FileName = suggestedName,
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        var owner = ActiveWindow();
        var picked = WindowsShell.ShowFileDialog(dialog, owner);
        return picked == true ? dialog.FileName : null;
    }

    /// <summary>Opens Windows Explorer with the file selected, ready to be dragged into another program.</summary>
    public static void ShowInFolder(string path) =>
        WindowsShell.StartProcess(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    /// <summary>Opens a file (e.g. a saved workbook) with the program Windows uses for it.</summary>
    public static void OpenFile(string path) => WindowsShell.StartProcess(new ProcessStartInfo(path) { UseShellExecute = true });

    /// <summary>
    /// Opens a web link (https only) in the default browser. Called only from a button the user clicked; nothing
    /// about the shop or its customers is added to the link.
    /// </summary>
    public static void OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Only https links can be opened.", nameof(url));
        }

        WindowsShell.StartProcess(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
    }

    /// <summary>Opens a folder in Windows Explorer.</summary>
    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        WindowsShell.StartProcess(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private static Window? ActiveWindow() =>
        System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        ?? System.Windows.Application.Current?.MainWindow;

    /// <summary>Shows the pages before printing, with the printer and copies to choose. Returns whether they were printed.</summary>
    public bool ShowPrintPreview(PrintPreview preview)
    {
        var window = new Views.Printing.PrintPreviewWindow(preview, name => PickPdfToSave("Save as PDF", name));
        ShowPreview(window);
        return window.Printed;
    }

    /// <summary>
    /// Prints a new receipt at once when a printer is set up for its paper; otherwise the preview opens, where the cashier
    /// chooses one. Returns whether it was printed; throws when the printer that is set up fails.
    /// </summary>
    public bool PrintReceipt(Application.Receipts.ReceiptDocument receipt, Application.Receipts.ReceiptSettings settings, string? receiptPrinter)
    {
        if (ReceiptOutput.DefaultPrinter(ReceiptOutput.PaperFor(receipt, settings), settings, receiptPrinter) is { Length: > 0 })
        {
            return ReceiptOutput.Print(receipt, settings, receiptPrinter);
        }

        var window = ReceiptWindow(receipt, settings, receiptPrinter);
        ShowPreview(window);
        return window.Printed;
    }

    private Views.Receipts.ReceiptPreviewWindow ReceiptWindow(Application.Receipts.ReceiptDocument receipt, Application.Receipts.ReceiptSettings settings, string? receiptPrinter) =>
        new(receipt, settings, receiptPrinter, name => PickPdfToSave($"Save {receipt.Title.ToLowerInvariant()} as PDF", name));

    private void ShowPreview(Window window)
    {
        if (ActiveWindow() is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        themes.ApplyTitleBar(window);
        WindowsShell.ShowWindow(window);
    }

    /// <summary>
    /// Shows a receipt, invoice or voucher before printing, with the paper, printer and copies to choose and Save as PDF.
    /// Returns what was done (printed or saved), or null.
    /// </summary>
    public string? ShowReceiptPreview(Application.Receipts.ReceiptDocument receipt, Application.Receipts.ReceiptSettings settings, string? receiptPrinter)
    {
        var window = ReceiptWindow(receipt, settings, receiptPrinter);
        ShowPreview(window);
        return window.Outcome;
    }

    /// <summary>Shows the label preview; returns where the labels were printed (empty = chosen in Windows), or null when not printed.</summary>
    public string? ShowLabelPreview(LabelPages pages, string? printer, IReadOnlyList<string> warnings, string jobName)
    {
        var window = new Views.Labels.LabelPreviewWindow(pages, printer, warnings, jobName);
        ShowPreview(window);
        return window.PrintedOn;
    }

    private bool Show(MessageKind kind, string heading, string message, string primary, string? secondary, bool destructive)
    {
        var dialog = new MessageDialog(kind, heading, message, primary, secondary, destructive);
        var owner = ActiveWindow();
        if (owner is not null && !ReferenceEquals(owner, dialog) && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        themes.ApplyTitleBar(dialog);
        return WindowsShell.ShowWindow(dialog) == true;
    }
}

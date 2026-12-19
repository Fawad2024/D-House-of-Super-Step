using System.IO;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Domain.Finance;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Reads a bill chosen by the user (a photo is made small enough to store; a PDF is taken as it is) and opens a stored
/// one with the program Windows uses for it.
/// </summary>
public static class ReceiptFiles
{
    private static string Folder => Path.Combine(Path.GetTempPath(), "ApexSolePOS-receipts");

    public static Task<ExpenseReceiptFile> ReadAsync(string path) => Task.Run(() =>
    {
        var name = Path.GetFileName(path);
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return new ExpenseReceiptFile(Path.ChangeExtension(name, ".jpg"), ProductPhotos.Prepare(path).Photo);
        }

        return new FileInfo(path).Length > ExpenseAttachment.MaxBytes
            ? throw new AppValidationException("The PDF is larger than 2 MB. Scan it in lower quality, or attach a photo of the bill instead.")
            : new ExpenseReceiptFile(name, File.ReadAllBytes(path));
    });

    /// <summary>Copies the receipt to the temporary folder and opens it. Copies of earlier days are removed.</summary>
    public static void Open(ExpenseReceiptFile receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        Directory.CreateDirectory(Folder);
        RemoveOldCopies();

        // Only pictures and PDFs are ever stored; the name is made from the content, never trusted to choose a program.
        var extension = receipt.Data.AsSpan().StartsWith("%PDF"u8) ? ".pdf" : receipt.Data is [0x89, 0x50, ..] ? ".png" : ".jpg";
        var name = string.Concat(Path.GetFileNameWithoutExtension(receipt.FileName).Split(Path.GetInvalidFileNameChars()));
        var path = Path.Combine(Folder, $"{name}-{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(path, receipt.Data);
        DialogService.OpenFile(path);
    }

    private static void RemoveOldCopies()
    {
        foreach (var old in new DirectoryInfo(Folder).EnumerateFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
        {
            try
            {
                old.Delete();
            }
            catch (IOException)
            {
                // Still open in another program; it is removed another day.
            }
            catch (UnauthorizedAccessException)
            {
                // The same.
            }
        }
    }
}

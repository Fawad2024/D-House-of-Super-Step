using Apex.SolePOS.Application.Services;

namespace Apex.SolePOS.Application.Receipts;

/// <summary>
/// How receipts and invoices are printed. When they are printed after a sale is <see cref="SalesSettings.ReceiptPrinting"/>;
/// a sale never waits for a printer.
/// </summary>
/// <param name="Paper">The paper of sale, return, exchange and payment receipts.</param>
/// <param name="FontSize">The size of ordinary text in points; headings scale with it.</param>
/// <param name="RollMarginMm">Blank space on each side of a 58/80 mm roll.</param>
/// <param name="SheetMarginMm">Blank space around an A4/A5 page.</param>
/// <param name="Copies">How many copies print each time (e.g. one for the customer, one for the shop).</param>
/// <param name="Code">The barcode or QR code of the document number under the receipt.</param>
/// <param name="DocumentPrinter">The ordinary printer for A4/A5 invoices and vouchers; empty = ask each time.</param>
public sealed record ReceiptSettings(ReceiptPaper Paper, decimal FontSize, decimal RollMarginMm, decimal SheetMarginMm, int Copies, ReceiptCode Code, string? DocumentPrinter)
{
    public const decimal MinFontSize = 7m;
    public const decimal MaxFontSize = 14m;
    public const decimal MaxRollMarginMm = 8m;
    public const decimal MinSheetMarginMm = 5m;
    public const decimal MaxSheetMarginMm = 30m;
    public const int MaxCopies = 5;

    public static ReceiptSettings Default { get; } = new(ReceiptPaper.Thermal80, 9m, 2m, 12m, 1, ReceiptCode.Barcode, null);

    /// <summary>Null when the settings can be used, otherwise a message for the user.</summary>
    public string? Check()
    {
        if (!Enum.IsDefined(Paper))
        {
            return "Choose the receipt paper.";
        }

        if (FontSize is < MinFontSize or > MaxFontSize || decimal.Round(FontSize, 1) != FontSize)
        {
            return $"Choose a letter size from {MinFontSize:0} to {MaxFontSize:0} points.";
        }

        if (RollMarginMm is < 0 or > MaxRollMarginMm || decimal.Round(RollMarginMm, 1) != RollMarginMm)
        {
            return $"The margin of a receipt roll is from 0 to {MaxRollMarginMm:0} mm.";
        }

        if (SheetMarginMm is < MinSheetMarginMm or > MaxSheetMarginMm || decimal.Round(SheetMarginMm, 1) != SheetMarginMm)
        {
            return $"The margin of an A4 or A5 page is from {MinSheetMarginMm:0} to {MaxSheetMarginMm:0} mm.";
        }

        if (Copies is < 1 or > MaxCopies)
        {
            return $"Print from 1 to {MaxCopies} copies.";
        }

        if (!Enum.IsDefined(Code))
        {
            return "Choose what code is printed under the receipt.";
        }

        return DocumentPrinter?.Length > HardwareSettings.PrinterNameMaxLength ? "The printer name is too long." : null;
    }

    /// <summary>Paper sizes in millimetres: the printable width, and the page height of a sheet (null = a continuous roll).</summary>
    public static (decimal WidthMm, decimal? HeightMm) PaperSize(ReceiptPaper paper) => paper switch
    {
        ReceiptPaper.Thermal58 => (58m, null),
        ReceiptPaper.Thermal80 => (80m, null),
        ReceiptPaper.A5 => (148m, 210m),
        _ => (210m, 297m),
    };

    /// <summary>The roll width actually printed on: thermal heads print about 48 mm of a 58 mm roll and 72 mm of an 80 mm roll.</summary>
    public static decimal PrintableRollWidthMm(ReceiptPaper paper) => paper == ReceiptPaper.Thermal58 ? 48m : 72m;

    public static bool IsRoll(ReceiptPaper paper) => paper is ReceiptPaper.Thermal58 or ReceiptPaper.Thermal80;

    public static string Describe(ReceiptPaper paper) => paper switch
    {
        ReceiptPaper.Thermal58 => "58 mm receipt roll",
        ReceiptPaper.Thermal80 => "80 mm receipt roll",
        ReceiptPaper.A5 => "A5 invoice",
        _ => "A4 invoice",
    };
}

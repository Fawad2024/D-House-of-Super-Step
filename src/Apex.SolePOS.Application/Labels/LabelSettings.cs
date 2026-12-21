using System.Globalization;
using Apex.SolePOS.Application.Services;

namespace Apex.SolePOS.Application.Labels;

/// <summary>How labels come out of the printer.</summary>
public enum LabelStock
{
    /// <summary>A roll of single labels in a label printer (each label is one page).</summary>
    Roll = 0,

    /// <summary>Sheets of labels in an ordinary A4 printer.</summary>
    A4Sheet = 1,
}

/// <summary>The code printed at the bottom of a label.</summary>
public enum LabelCode
{
    Barcode = 0,
    QrCode = 1,
    None = 2,
}

/// <summary>A common label size.</summary>
public sealed record LabelSize(decimal WidthMm, decimal HeightMm)
{
    public string Name => $"{LabelSettings.Mm(WidthMm)} × {LabelSettings.Mm(HeightMm)} mm";
}

/// <summary>How many labels fit on an A4 sheet, and where the first one starts.</summary>
public sealed record LabelSheetGrid(int Columns, int Rows, decimal LeftMm, decimal TopMm)
{
    public int PerSheet => Columns * Rows;
}

/// <summary>
/// The label setup: size, roll or A4 sheets, margins, the printer's dots per inch (bars are drawn in whole dots, so the
/// barcodes stay readable) and what the label shows.
/// </summary>
/// <param name="MarginMm">Blank space inside the edge of each label.</param>
/// <param name="GapMm">Space between labels on an A4 sheet.</param>
/// <param name="SheetMarginMm">Blank space around an A4 sheet.</param>
/// <param name="Dpi">The printer's resolution: 203 or 300 for most label printers, 600 for office printers.</param>
/// <param name="SkuAsBarcode">Items without a barcode get their SKU as a Code 128 barcode (the till finds items by SKU too).</param>
/// <param name="SheetPrinter">The ordinary printer for A4 label sheets; empty = ask each time. Roll labels use the label printer of Settings › Devices.</param>
public sealed record LabelSettings(decimal WidthMm, decimal HeightMm, LabelStock Stock, decimal MarginMm, decimal GapMm, decimal SheetMarginMm, int Dpi,
    LabelCode Code, bool SkuAsBarcode, bool ShowLogo, bool ShowName, string? SheetPrinter)
{
    public const decimal MinWidthMm = 30m;
    public const decimal MaxWidthMm = 110m;
    public const decimal MinHeightMm = 20m;
    public const decimal MaxHeightMm = 100m;
    public const decimal MinMarginMm = 0.5m;
    public const decimal MaxMarginMm = 5m;
    public const decimal MaxGapMm = 10m;
    public const decimal MinSheetMarginMm = 3m;
    public const decimal MaxSheetMarginMm = 20m;
    public const int MinDpi = 150;
    public const int MaxDpi = 1200;
    public const decimal A4WidthMm = 210m;
    public const decimal A4HeightMm = 297m;

    /// <summary>The narrowest bar that ordinary scanners read reliably (0.19 mm).</summary>
    public const decimal MinReadableModuleMm = 0.19m;

    public static IReadOnlyList<LabelSize> Sizes { get; } = [new(50, 25), new(50, 30), new(50, 40), new(60, 40), new(70, 50)];

    public static IReadOnlyList<int> CommonDpi { get; } = [203, 300, 600];

    public static LabelSettings Default { get; } = new(50m, 30m, LabelStock.Roll, 1.5m, 2m, 8m, 203, LabelCode.Barcode, SkuAsBarcode: true, ShowLogo: true, ShowName: true,
        SheetPrinter: null);

    /// <summary>Null when the setup can be used, otherwise a message for the user.</summary>
    public string? Check()
    {
        if (WidthMm is < MinWidthMm or > MaxWidthMm || decimal.Round(WidthMm, 1) != WidthMm)
        {
            return $"A label is from {Mm(MinWidthMm)} to {Mm(MaxWidthMm)} mm wide.";
        }

        if (HeightMm is < MinHeightMm or > MaxHeightMm || decimal.Round(HeightMm, 1) != HeightMm)
        {
            return $"A label is from {Mm(MinHeightMm)} to {Mm(MaxHeightMm)} mm high.";
        }

        if (MarginMm is < MinMarginMm or > MaxMarginMm || decimal.Round(MarginMm, 1) != MarginMm)
        {
            return $"The margin inside a label is from {Mm(MinMarginMm)} to {Mm(MaxMarginMm)} mm.";
        }

        if (GapMm is < 0 or > MaxGapMm || decimal.Round(GapMm, 1) != GapMm)
        {
            return $"The space between labels is from 0 to {Mm(MaxGapMm)} mm.";
        }

        if (SheetMarginMm is < MinSheetMarginMm or > MaxSheetMarginMm || decimal.Round(SheetMarginMm, 1) != SheetMarginMm)
        {
            return $"The margin of an A4 sheet is from {Mm(MinSheetMarginMm)} to {Mm(MaxSheetMarginMm)} mm.";
        }

        if (Dpi is < MinDpi or > MaxDpi)
        {
            return $"The printer's dots per inch are from {MinDpi} to {MaxDpi} (203 or 300 for most label printers).";
        }

        if (!Enum.IsDefined(Stock) || !Enum.IsDefined(Code))
        {
            return "Choose the label paper and the code to print.";
        }

        if (Stock == LabelStock.A4Sheet && Grid().PerSheet == 0)
        {
            return "This label is too big for an A4 sheet with these margins.";
        }

        return SheetPrinter?.Length > HardwareSettings.PrinterNameMaxLength ? "The printer name is too long." : null;
    }

    /// <summary>The labels of an A4 sheet: as many columns and rows as fit inside the sheet margin, centred.</summary>
    public LabelSheetGrid Grid()
    {
        static int Fit(decimal room, decimal size, decimal gap) => room < size ? 0 : (int)Math.Floor((room + gap) / (size + gap));
        var columns = Fit(A4WidthMm - (2 * SheetMarginMm), WidthMm, GapMm);
        var rows = Fit(A4HeightMm - (2 * SheetMarginMm), HeightMm, GapMm);
        if (columns == 0 || rows == 0)
        {
            return new LabelSheetGrid(0, 0, SheetMarginMm, SheetMarginMm);
        }

        var left = (A4WidthMm - (columns * WidthMm) - ((columns - 1) * GapMm)) / 2;
        var top = (A4HeightMm - (rows * HeightMm) - ((rows - 1) * GapMm)) / 2;
        return new LabelSheetGrid(columns, rows, left, top);
    }

    /// <summary>For the screen and the print history, e.g. "50 × 30 mm labels on a roll".</summary>
    public string Describe()
    {
        var size = new LabelSize(WidthMm, HeightMm).Name;
        if (Stock == LabelStock.Roll)
        {
            return $"{size} labels on a roll";
        }

        var grid = Grid();
        return $"{size} labels on A4 sheets ({grid.Columns} × {grid.Rows} = {grid.PerSheet} a sheet)";
    }

    /// <summary>The width of one barcode module in printer dots (0 when the code does not fit), for a code of the given modules.</summary>
    public int ModuleDots(int totalModules, decimal widthMm)
    {
        if (totalModules <= 0)
        {
            return 0;
        }

        var dots = (int)Math.Floor(widthMm / 25.4m * Dpi);
        return dots / totalModules;
    }

    /// <summary>The width in millimetres of the given number of printer dots.</summary>
    public decimal DotsToMm(int dots) => dots * 25.4m / Dpi;

    /// <summary>Millimetres as shown to people: "50", "62.5".</summary>
    public static string Mm(decimal value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}

using System.Globalization;
using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Application.Labels;

/// <summary>One item (an article in one size and colour) to put on labels, with how many labels to print.</summary>
/// <param name="Barcode">The item's own barcode (the manufacturer's or the shop's), or null when it has none.</param>
/// <param name="Available">Pairs available now, to print one label per pair.</param>
public sealed record LabelItem(Guid VariantId, Guid ProductId, string ArticleNumber, string ProductName, string? Size, string? Colour, decimal Price, string Sku,
    string? Barcode, BarcodeKind? BarcodeKind, int Available)
{
    public int Copies { get; init; } = 1;
}

/// <summary>Items found for a typed or scanned text; <see cref="ExactCode"/> when it was a barcode or SKU of one item.</summary>
public sealed record LabelSearch(IReadOnlyList<LabelItem> Items, bool ExactCode);

/// <summary>The pieces of a goods receipt, one label per piece received.</summary>
public sealed record LabelReceiptItems(Guid ReceiptId, string Number, IReadOnlyList<LabelItem> Items);

/// <summary>A goods receipt to print labels for.</summary>
public sealed record LabelReceiptChoice(Guid Id, string Number, DateOnly Date, string Supplier, int Pieces)
{
    public string Text => $"{Number} · {Date:dd-MMM-yyyy} · {Supplier} · {Pieces:N0} pieces";
}

/// <summary>The label setup with what it needs from elsewhere: the label printer (Settings › Devices) and the shop's name.</summary>
public sealed record LabelSetup(LabelSettings Settings, string? LabelPrinter, string ShopName, bool CanChange);

/// <summary>What was sent to the printer, to keep in the print history.</summary>
/// <param name="Layout">The label size and paper as shown to the user (<see cref="LabelSettings.Describe"/>).</param>
public sealed record LabelPrintRequest(LabelSource Source, string? Reference, string Layout, string? Printer, IReadOnlyList<LabelPrintItem> Items);

/// <param name="Code">The barcode or QR value printed on the label, or null when no code was printed.</param>
public sealed record LabelPrintItem(Guid VariantId, string? Code, int Copies);

/// <summary>A print job of the history.</summary>
public sealed record LabelJobItem(Guid Id, DateTime PrintedAtUtc, string User, LabelSource Source, string? Reference, string Layout, string? Printer, int Labels, int Items)
{
    public string SourceText => Source switch
    {
        LabelSource.Article => "Article",
        LabelSource.Variant => "Size and colour",
        LabelSource.GoodsReceipt => "Goods received",
        LabelSource.Reprint => "Printed again",
        _ => "Chosen items",
    };
}

/// <summary>A line of a print job, as printed.</summary>
public sealed record LabelJobLine(int LineNumber, Guid VariantId, string ArticleNumber, string ProductName, string? Size, string? Colour, decimal Price, string? Barcode,
    int Copies);

/// <summary>What one label shows, worked out from the item and the setup; the desktop draws it.</summary>
/// <param name="Symbol">The bars when the code is a barcode.</param>
/// <param name="Qr">The modules when the code is a QR code.</param>
public sealed record LabelContent(string Shop, string Article, string? Size, string? Colour, string? Name, string Price, LabelCode Code, string? CodeValue,
    BarcodeSymbol? Symbol, QrCode? Qr);

/// <summary>Turns an item into the text and code of its label. Pure: tested without a printer.</summary>
public static class LabelComposer
{
    /// <summary>"PKR 3,500", or "PKR 3,499.50" when there are paisa.</summary>
    public static string Price(decimal price) =>
        "PKR " + price.ToString(price == decimal.Truncate(price) ? "#,##0" : "#,##0.00", CultureInfo.InvariantCulture);

    /// <summary>The value printed as a code: the item's own barcode, else its SKU when the setup says so, else nothing.</summary>
    public static string? CodeValue(LabelItem item, LabelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Code == LabelCode.None)
        {
            return null;
        }

        return item.Barcode ?? (settings.SkuAsBarcode ? item.Sku : null);
    }

    public static LabelContent Compose(LabelItem item, LabelSettings settings, string shopName)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(settings);
        var value = CodeValue(item, settings);
        BarcodeSymbol? symbol = null;
        QrCode? qr = null;
        var code = value is null ? LabelCode.None : settings.Code;
        try
        {
            if (code == LabelCode.Barcode)
            {
                // A stored barcode keeps its own kind (EAN-13, UPC-A…); a SKU is always Code 128.
                symbol = BarcodeSymbols.Create(value!, item.Barcode is not null ? item.BarcodeKind ?? Barcodes.Detect(value) : BarcodeKind.Code128);
            }
            else if (code == LabelCode.QrCode)
            {
                qr = QrCode.Encode(value!);
            }
        }
        catch (DomainException)
        {
            // Cannot happen for stored codes (they were checked when saved); print the label without a code rather than fail.
            code = LabelCode.None;
            value = null;
        }

        var name = string.IsNullOrWhiteSpace(shopName) ? Common.BrandInfo.Current.BusinessName.ToUpperInvariant() : shopName.Trim().ToUpperInvariant();
        return new LabelContent(name, item.ArticleNumber, item.Size, item.Colour?.ToUpperInvariant(), settings.ShowName ? item.ProductName : null, Price(item.Price), code,
            value, symbol, qr);
    }
}

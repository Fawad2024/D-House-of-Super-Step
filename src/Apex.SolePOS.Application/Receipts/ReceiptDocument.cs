using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Application.Receipts;

/// <summary>The papers a receipt or invoice is printed on.</summary>
public enum ReceiptPaper
{
    /// <summary>58 mm receipt roll (about 48 mm printable).</summary>
    Thermal58 = 0,

    /// <summary>80 mm receipt roll (about 72 mm printable).</summary>
    Thermal80 = 1,

    /// <summary>An A4 sheet: the invoice with a table of items.</summary>
    A4 = 2,

    /// <summary>An A5 sheet: the same invoice, smaller.</summary>
    A5 = 3,
}

/// <summary>What is printed under the receipt to find the document again: nothing, a barcode or a QR code.</summary>
public enum ReceiptCode
{
    None = 0,
    Barcode = 1,
    QrCode = 2,
}

public enum ReceiptKind
{
    Sale = 0,
    Return = 1,
    Exchange = 2,
    CustomerPayment = 3,
    SupplierPayment = 4,
}

public enum ReceiptLineStyle
{
    Normal = 0,
    Strong = 1,

    /// <summary>The amount that matters most: the grand total, the refund, the payment.</summary>
    Grand = 2,
}

/// <summary>A label and its value (invoice number, cashier, a total).</summary>
public sealed record ReceiptField(string Label, string Value, ReceiptLineStyle Style = ReceiptLineStyle.Normal);

/// <summary>
/// One item on a receipt: the article number first and prominent, then the description, size, colour, pieces, price and
/// line total. <see cref="Notes"/> are the offers, discounts or the condition of a returned piece, each with an amount or
/// none.
/// </summary>
public sealed record ReceiptItem(string ArticleNumber, string Description, string? Size, string? Colour, int Quantity, decimal? UnitPrice, decimal Total)
{
    public IReadOnlyList<ReceiptField> Notes { get; init; } = [];
}

/// <summary>A list of items under a heading (an exchange has the returned items and the new ones).</summary>
public sealed record ReceiptItemGroup(string? Heading, IReadOnlyList<ReceiptItem> Items, IReadOnlyList<ReceiptField> Totals);

/// <summary>The shop as printed: always from the snapshot of the day of the document.</summary>
public sealed record ReceiptShop(string Name, string Address, string? Contact, string? TaxLine, string Branch);

/// <summary>
/// A receipt, invoice or voucher in a form every paper can print: the 58 and 80 mm rolls, A4 and A5 sheets and PDF.
/// Made by <see cref="ReceiptComposer"/>; the layouts only place what is here.
/// </summary>
public sealed record ReceiptDocument(
    ReceiptKind Kind,
    string Title,
    string Number,
    bool IsReprint,
    ReceiptShop Shop,
    IReadOnlyList<ReceiptField> Details,
    IReadOnlyList<ReceiptItemGroup> Groups,
    IReadOnlyList<ReceiptField> Totals,
    IReadOnlyList<string> Notes,
    string? Policy,
    string? ShopFooter,
    IReadOnlyList<string> Signatures)
{
    /// <summary>A receipt for a customer (sale, return, exchange, payment); a supplier's voucher is the shop's own paper.</summary>
    public bool ForCustomer => Kind != ReceiptKind.SupplierPayment;

    /// <summary>
    /// The shop's own closing words, then "Thank you for shopping!" on every customer's receipt. A shop line that already
    /// thanks the customer for shopping ("Thank you for shopping with us!") gives way to the fixed one, so it is not said twice.
    /// </summary>
    public IReadOnlyList<string> ClosingLines
    {
        get
        {
            var lines = (ShopFooter ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
            if (ForCustomer)
            {
                lines.RemoveAll(l => l.StartsWith(ReceiptBranding.Thanks.TrimEnd('!'), StringComparison.OrdinalIgnoreCase));
                lines.Add(ReceiptBranding.Thanks);
                if (UrduThanks is { } urdu)
                {
                    lines.Add(urdu);
                }
            }

            return lines;
        }
    }

    /// <summary>The thank-you in Urdu, printed under the English one when the shop uses Urdu.</summary>
    public string? UrduThanks { get; init; }

    /// <summary>The value of the barcode or QR code: the document number, scanned at the returns desk.</summary>
    public string CodeValue => Number;

    public string Heading => IsReprint ? $"{Title} — REPRINT" : Title;
}

/// <summary>The texts every receipt ends with. The support number is the developer's, never the shop's.</summary>
public static class ReceiptBranding
{
    public const string Thanks = "Thank you for shopping!";
    public const string PoweredBy = "Powered by " + ProductInfo.EngineName;
    public const string DevelopedBy = "Developed by " + ProductInfo.DeveloperName;
    public const string SupportLine = "Software Support WhatsApp: " + ProductInfo.DeveloperWhatsApp;
    public const string SupportUrl = ProductInfo.DeveloperWhatsAppUrl;

    public static IReadOnlyList<string> FooterLines { get; } = [PoweredBy, DevelopedBy, SupportLine];
}

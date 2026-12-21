using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Catalog;

/// <summary>Where the labels of a print job came from.</summary>
public enum LabelSource
{
    /// <summary>Items found one by one (typed or scanned).</summary>
    Manual = 0,

    /// <summary>All sizes and colours of an article.</summary>
    Article = 1,

    /// <summary>One size and colour of an article.</summary>
    Variant = 2,

    /// <summary>The pieces of a goods receipt, after the purchase was received.</summary>
    GoodsReceipt = 3,

    /// <summary>A job of the history printed again.</summary>
    Reprint = 4,
}

/// <summary>
/// One time labels were printed: who, when, on what size and printer, and how many. Written once when the labels go to
/// the printer and never changed (the print history).
/// </summary>
public sealed class LabelPrintJob : Entity, IAppendOnly
{
    public const int ReferenceMaxLength = 60;
    public const int LayoutMaxLength = 80;
    public const int PrinterMaxLength = 200;
    public const int UserNameMaxLength = 100;

    private readonly List<LabelPrintLine> _lines = [];

    private LabelPrintJob()
    {
        UserName = string.Empty;
        Layout = string.Empty;
    }

    public LabelPrintJob(Guid branchId, Guid? userId, string userName, DateTime printedAtUtc, LabelSource source, string? reference, string layout, string? printer)
    {
        BranchId = Check.Id(branchId, "branch");
        UserId = Check.OptionalId(userId);
        UserName = Check.Required(userName, UserNameMaxLength, "User");
        PrintedAtUtc = printedAtUtc;
        Source = Check.Defined(source, "label source");
        Reference = Check.Optional(reference, ReferenceMaxLength, "Reference");
        Layout = Check.Required(layout, LayoutMaxLength, "Label size");
        Printer = Check.Optional(printer, PrinterMaxLength, "Printer");
    }

    public Guid BranchId { get; private set; }
    public Guid? UserId { get; private set; }
    public string UserName { get; private set; }
    public DateTime PrintedAtUtc { get; private set; }
    public LabelSource Source { get; private set; }

    /// <summary>The article number or goods receipt number the labels were printed for, if any.</summary>
    public string? Reference { get; private set; }

    /// <summary>The label size and paper, for example "50 × 30 mm labels on a roll".</summary>
    public string Layout { get; private set; }

    /// <summary>The printer's name, or null when it was chosen in the Windows print window.</summary>
    public string? Printer { get; private set; }

    /// <summary>The number of labels printed (all copies of all lines).</summary>
    public int Labels { get; private set; }

    public IReadOnlyList<LabelPrintLine> Lines => _lines;

    public LabelPrintLine AddLine(Guid productVariantId, string articleNumber, string productName, string? size, string? colour, decimal price, string? barcode, int copies)
    {
        var line = new LabelPrintLine(Id, _lines.Count + 1, productVariantId, articleNumber, productName, size, colour, price, barcode, copies);
        _lines.Add(line);
        Labels += line.Copies;
        return line;
    }
}

/// <summary>One item of a print job, as it was printed (article, size, colour, price and barcode of that day).</summary>
public sealed class LabelPrintLine : Entity, IAppendOnly
{
    public const int MaxCopies = 999;
    public const int SizeMaxLength = 40;

    private LabelPrintLine()
    {
        ArticleNumber = string.Empty;
        ProductName = string.Empty;
    }

    internal LabelPrintLine(Guid jobId, int lineNumber, Guid productVariantId, string articleNumber, string productName, string? size, string? colour, decimal price,
        string? barcode, int copies)
    {
        LabelPrintJobId = jobId;
        LineNumber = lineNumber;
        ProductVariantId = Check.Id(productVariantId, "item");
        ArticleNumber = Check.Required(articleNumber, Catalog.ArticleNumber.MaxLength, "Article number");
        ProductName = Check.Required(productName, Product.NameMaxLength, "Product name");
        Size = Check.Optional(size, SizeMaxLength, "Size");
        Colour = Check.Optional(colour, NamedMasterEntity.NameMaxLength, "Colour");
        Price = Check.Amount(price, "Price");
        Barcode = Check.Optional(barcode, Barcodes.MaxLength, "Barcode");
        Copies = copies is >= 1 and <= MaxCopies ? copies : throw new DomainException($"Print from 1 to {MaxCopies} labels of an item.");
    }

    public Guid LabelPrintJobId { get; private set; }
    public int LineNumber { get; private set; }
    public Guid ProductVariantId { get; private set; }
    public string ArticleNumber { get; private set; }
    public string ProductName { get; private set; }
    public string? Size { get; private set; }
    public string? Colour { get; private set; }
    public decimal Price { get; private set; }

    /// <summary>The code printed under the label (barcode or QR), or null when none was printed.</summary>
    public string? Barcode { get; private set; }

    public int Copies { get; private set; }
}

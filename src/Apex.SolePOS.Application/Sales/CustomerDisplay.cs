using Apex.SolePOS.Application.Receipts;

namespace Apex.SolePOS.Application.Sales;

/// <summary>What the customer display is showing.</summary>
public enum CustomerDisplayStage
{
    /// <summary>No bill: the logo and a welcome.</summary>
    Welcome = 0,

    /// <summary>The item just added or changed, and the running total.</summary>
    Item = 1,

    /// <summary>The sale is complete: the final amount, what was paid, the change and the thank-you.</summary>
    Thanks = 2,
}

/// <summary>
/// One screen of the customer display, as text ready to show. The display window only shows it; what it says is
/// worked out here, so it is tested without a second screen.
/// </summary>
public sealed record CustomerDisplayState(CustomerDisplayStage Stage, string ShopName, string Message)
{
    public string? ArticleNumber { get; init; }
    public string? ProductName { get; init; }

    /// <summary>"Size 38 · Black".</summary>
    public string? SizeAndColour { get; init; }

    /// <summary>"Rs 4,500", or "2 × Rs 4,500" for more than one piece.</summary>
    public string? ItemPrice { get; init; }

    /// <summary>"3 pieces".</summary>
    public string? Pieces { get; init; }

    /// <summary>The bill so far (while items are added).</summary>
    public string? RunningTotal { get; init; }

    /// <summary>The amount of the completed sale.</summary>
    public string? FinalAmount { get; init; }

    public string? Paid { get; init; }
    public string? Change { get; init; }
}

public static class CustomerDisplayText
{
    public const string Welcome = "Welcome";

    public static string Shop(string? shopName) =>
        string.IsNullOrWhiteSpace(shopName) ? Common.BrandInfo.Current.BusinessName.ToUpperInvariant() : shopName.Trim().ToUpperInvariant();

    public static CustomerDisplayState Idle(string? shopName) => new(CustomerDisplayStage.Welcome, Shop(shopName), Welcome);

    /// <summary>The item just added (or changed) and the bill so far.</summary>
    public static CustomerDisplayState Item(string? shopName, string articleNumber, string productName, string? size, string? colour, string? width,
        int quantity, decimal unitPrice, int pieces, decimal runningTotal)
    {
        var sizeText = string.Join(' ', new[] { size, width }.Where(p => !string.IsNullOrWhiteSpace(p)));
        var parts = new List<string>(2);
        if (sizeText.Length > 0)
        {
            parts.Add("Size " + sizeText);
        }

        if (!string.IsNullOrWhiteSpace(colour))
        {
            parts.Add(colour.Trim());
        }

        return new CustomerDisplayState(CustomerDisplayStage.Item, Shop(shopName), string.Empty)
        {
            ArticleNumber = articleNumber,
            ProductName = productName,
            SizeAndColour = parts.Count == 0 ? null : string.Join(" · ", parts),
            ItemPrice = quantity > 1 ? $"{quantity} × {TillMath.Rs(unitPrice)}" : TillMath.Rs(unitPrice),
            Pieces = pieces == 1 ? "1 piece" : $"{pieces} pieces",
            RunningTotal = TillMath.Rs(runningTotal),
        };
    }

    /// <summary>After the sale: the final amount, what was paid and the change, and the thank-you.</summary>
    /// <param name="onCredit">The part of the bill put on the customer's account.</param>
    public static CustomerDisplayState Thanks(string? shopName, decimal total, decimal change, decimal onCredit)
    {
        var paid = total - onCredit + change;
        return new CustomerDisplayState(CustomerDisplayStage.Thanks, Shop(shopName), ReceiptBranding.Thanks)
        {
            FinalAmount = TillMath.Rs(total),
            Paid = onCredit >= total ? "On account" : onCredit > 0 ? $"{TillMath.Rs(paid)} (rest on account)" : TillMath.Rs(paid),
            Change = change > 0 ? TillMath.Rs(change) : null,
        };
    }
}

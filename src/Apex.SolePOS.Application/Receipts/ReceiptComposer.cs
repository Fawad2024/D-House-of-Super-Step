using System.Globalization;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Application.Receipts;

/// <summary>
/// Turns a sale, return, exchange, customer payment or supplier payment into a <see cref="ReceiptDocument"/>: the same
/// facts for every paper. Pure, so the content of every receipt is tested without a printer.
/// </summary>
public static class ReceiptComposer
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Amounts as printed: thousands separated, two decimals.</summary>
    public static string Money(decimal amount) => amount.ToString("#,##0.00", Invariant);

    private static string Rs(decimal amount) => "Rs " + Money(amount);

    private static string Pieces(int count) => $"{count} {(count == 1 ? "piece" : "pieces")}";

    /// <summary>The shop at the top: name in capitals, the exact address, the shop's own contact, tax numbers.</summary>
    public static ReceiptShop Shop(BusinessDetails? business)
    {
        var name = string.IsNullOrWhiteSpace(business?.BusinessName) ? Reports.ReportBranding.DefaultShopName : business!.BusinessName;
        var address = string.IsNullOrWhiteSpace(business?.Address) ? Reports.ReportBranding.DefaultShopAddress : business!.Address;
        var contact = string.Join(" · ", new[]
        {
            business?.Phone is { Length: > 0 } phone ? "Tel " + phone : null,
            business?.WhatsApp is { Length: > 0 } whatsApp && whatsApp != business.Phone ? "Shop WhatsApp " + whatsApp : null,
            business?.Email,
        }.OfType<string>());
        var tax = string.Join(" · ", new[]
        {
            business?.TaxNumber is { Length: > 0 } ntn ? "NTN " + ntn : null,
            business?.SalesTaxNumber is { Length: > 0 } strn ? "STRN " + strn : null,
        }.OfType<string>());
        return new ReceiptShop(name.ToUpperInvariant(), address, contact.Length > 0 ? contact : null, tax.Length > 0 ? tax : null, business?.BranchName ?? string.Empty);
    }

    public static ReceiptDocument Sale(ReceiptData receipt, Func<DateTime, string> time)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(time);
        var details = new List<ReceiptField>
        {
            new("Invoice", receipt.Number, ReceiptLineStyle.Strong),
            new("Date", time(receipt.PostedAtUtc)),
        };
        AddBranch(details, receipt.Business);
        details.Add(new("Cashier", receipt.Cashier));
        if (receipt.Counter is { } counter)
        {
            details.Add(new("Counter", counter));
        }

        if (receipt.Customer is { } customer)
        {
            details.Add(new("Customer", customer + (receipt.CustomerPhone is { } phone ? " · " + phone : string.Empty)));
        }

        if (receipt.PriceLevel == SalePriceLevel.Wholesale)
        {
            details.Add(new("Prices", "Wholesale"));
        }

        // Only a number FBR itself returned; the program never makes one up.
        if (receipt.FbrInvoiceNumber is { } fbr)
        {
            details.Add(new("FBR invoice", fbr, ReceiptLineStyle.Strong));
        }

        var totals = SaleTotals(receipt);
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(receipt.Notes))
        {
            notes.Add(receipt.Notes);
        }

        return new ReceiptDocument(ReceiptKind.Sale, "SALE RECEIPT", receipt.Number, receipt.IsReprint, Shop(receipt.Business), details,
            [new ReceiptItemGroup(null, [.. receipt.Lines.Select(Item)], [])], totals, notes, receipt.Business?.ExchangePolicy, receipt.Business?.ReceiptFooter, []);
    }

    private static List<ReceiptField> SaleTotals(ReceiptData receipt)
    {
        var totals = new List<ReceiptField> { new($"Subtotal ({Pieces(receipt.Pieces)})", Money(receipt.Subtotal)) };
        if (receipt.OfferDiscount > 0)
        {
            totals.Add(new("Discount: offers", "-" + Money(receipt.OfferDiscount)));
        }

        if (receipt.ItemDiscounts > receipt.OfferDiscount)
        {
            totals.Add(new("Discount: items", "-" + Money(receipt.ItemDiscounts - receipt.OfferDiscount)));
        }

        if (receipt.BillDiscount > receipt.MembershipDiscount)
        {
            totals.Add(new("Discount: bill", "-" + Money(receipt.BillDiscount - receipt.MembershipDiscount)));
        }

        if (receipt.MembershipDiscount > 0)
        {
            totals.Add(new($"Discount: member ({receipt.MembershipName})", "-" + Money(receipt.MembershipDiscount)));
        }

        if (receipt.TaxAdded > 0)
        {
            totals.Add(new("Sales tax (added)", Money(receipt.TaxAdded)));
        }

        if (receipt.Tax - receipt.TaxAdded > 0)
        {
            totals.Add(new("Sales tax (included)", Money(receipt.Tax - receipt.TaxAdded)));
        }

        totals.Add(new("GRAND TOTAL", Rs(receipt.Total), ReceiptLineStyle.Grand));
        foreach (var payment in receipt.Payments)
        {
            totals.Add(new("Paid by " + payment.Method + (string.IsNullOrWhiteSpace(payment.Reference) ? string.Empty : $" ({payment.Reference})"), Money(payment.Amount)));
        }

        // What the customer handed over (cash tendered included); not what went on the account or came from returned items.
        var received = receipt.Paid - receipt.OnCredit - receipt.Payments.Where(p => p.Method == SystemPaymentMethods.ExchangeCredit).Sum(p => p.Amount);
        if (received > 0)
        {
            totals.Add(new("Amount received", Money(received), ReceiptLineStyle.Strong));
        }

        if (receipt.Change > 0)
        {
            totals.Add(new("Change", Money(receipt.Change), ReceiptLineStyle.Strong));
        }

        if (receipt.OnCredit > 0)
        {
            totals.Add(new("On the customer's account", Money(receipt.OnCredit), ReceiptLineStyle.Strong));
        }

        if (receipt.CustomerBalance is { } balance)
        {
            totals.Add(new("Outstanding balance", Rs(balance), ReceiptLineStyle.Strong));
        }

        AddPoints(totals, ("Points used", -receipt.PointsUsed), ("Points earned", receipt.PointsEarned), receipt.PointsBalance);
        return totals;
    }

    private static ReceiptItem Item(ReceiptLine line)
    {
        var notes = line.Offers.Select(o => new ReceiptField(o.Name, "-" + Money(o.Amount))).ToList();
        if (line.Discount - line.Offers.Sum(o => o.Amount) is var own and > 0)
        {
            notes.Add(new("Discount", "-" + Money(own)));
        }

        var (size, colour) = SizeAndColour(line.Size, line.Colour, line.Item);
        return new ReceiptItem(line.ArticleNumber, line.Name, size, colour, line.Quantity, line.UnitPrice, line.Total) { Notes = notes };
    }

    /// <summary>Older lines have only the item text ("Black / 36"); it is shown as the colour then.</summary>
    private static (string? Size, string? Colour) SizeAndColour(string? size, string? colour, string item) =>
        size is null && colour is null ? (null, item == "Standard" ? null : item) : (size, colour);

    public static ReceiptDocument Return(ReturnReceiptData receipt, Func<DateTime, string> time)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(time);
        var exchange = receipt.NewSale is not null;
        var details = new List<ReceiptField>();
        if (receipt.ExchangeNumber is { } exchangeNumber)
        {
            details.Add(new("Exchange", exchangeNumber, ReceiptLineStyle.Strong));
        }

        details.Add(new("Return", receipt.Number, exchange ? ReceiptLineStyle.Normal : ReceiptLineStyle.Strong));
        details.Add(new("Date", time(receipt.PostedAtUtc)));
        details.Add(new("Original invoice", receipt.OriginalNumber));
        details.Add(new("Sold on", time(receipt.OriginalPostedAtUtc)));
        AddBranch(details, receipt.Business);
        details.Add(new("Cashier", receipt.Cashier));
        if (receipt.Customer is { } customer)
        {
            details.Add(new("Customer", customer + (receipt.CustomerPhone is { } phone ? " · " + phone : string.Empty)));
        }

        if (receipt.ApprovedBy is { } approver)
        {
            details.Add(new("Approved by", approver));
        }

        var returnedTotals = new List<ReceiptField> { new($"Returned ({Pieces(receipt.Pieces)})", Rs(receipt.Value), ReceiptLineStyle.Strong) };
        if (receipt.Tax > 0)
        {
            returnedTotals.Add(new("Sales tax (included)", Money(receipt.Tax)));
        }

        var groups = new List<ReceiptItemGroup>
        {
            new("Items returned", [.. receipt.Lines.Select(l =>
            {
                var (size, colour) = SizeAndColour(l.Size, l.Colour, l.Item);
                return new ReceiptItem(l.ArticleNumber, l.Name, size, colour, l.Quantity, null, l.Amount)
                {
                    Notes = [new(l.Condition + (l.Reason is { } reason ? " · " + reason : string.Empty), string.Empty)],
                };
            })], returnedTotals),
        };
        var notes = new List<string>();
        var totals = new List<ReceiptField>();
        if (receipt.NewSale is { } sale)
        {
            var added = new List<ReceiptField>
            {
                new("New items total", Rs(sale.Total), ReceiptLineStyle.Strong),
                new("Less returned items", "-" + Money(receipt.ExchangeCredit)),
            };
            foreach (var payment in sale.Payments.Where(p => p.Method != SystemPaymentMethods.ExchangeCredit))
            {
                added.Add(new("Paid by " + payment.Method + (string.IsNullOrWhiteSpace(payment.Reference) ? string.Empty : $" ({payment.Reference})"), Money(payment.Amount)));
            }

            if (sale.Change > 0)
            {
                added.Add(new("Change", Money(sale.Change), ReceiptLineStyle.Strong));
            }

            if (sale.OnCredit > 0)
            {
                added.Add(new("On the customer's account", Money(sale.OnCredit), ReceiptLineStyle.Strong));
            }

            if (sale.CustomerBalance is { } balance)
            {
                added.Add(new("Outstanding balance", Rs(balance), ReceiptLineStyle.Strong));
            }

            groups.Add(new($"New items · invoice {sale.Number}", [.. sale.Lines.Select(Item)], added));
            if (receipt.Difference == 0 && receipt.RefundPaid == 0)
            {
                notes.Add("Equal value exchange: nothing paid.");
            }
        }

        if (receipt.PointsBackValue > 0)
        {
            totals.Add(new("Given back as loyalty points", Rs(receipt.PointsBackValue), ReceiptLineStyle.Strong));
        }

        if (receipt.RefundPaid > 0)
        {
            totals.Add(new(receipt.RefundMethod == "Customer account" ? "Put on the customer's account" : $"Paid back ({receipt.RefundMethod})",
                Rs(receipt.RefundPaid), ReceiptLineStyle.Grand));
            if (!string.IsNullOrWhiteSpace(receipt.RefundReference))
            {
                totals.Add(new("Reference", receipt.RefundReference));
            }
        }

        AddPoints(totals, ("Points given back", receipt.PointsBack), ("Points taken back", -receipt.PointsTakenBack), receipt.PointsBalance);
        if (!string.IsNullOrWhiteSpace(receipt.Notes))
        {
            notes.Add(receipt.Notes);
        }

        return new ReceiptDocument(exchange ? ReceiptKind.Exchange : ReceiptKind.Return, exchange ? "EXCHANGE RECEIPT" : "RETURN RECEIPT",
            receipt.NewSale?.Number ?? receipt.Number, receipt.IsReprint, Shop(receipt.Business), details, groups, totals, notes, receipt.Business?.ExchangePolicy,
            receipt.Business?.ReceiptFooter, ["Customer signature"]);
    }

    public static ReceiptDocument CustomerPayment(CustomerPaymentReceipt receipt, Func<DateTime, string> time)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(time);
        var details = new List<ReceiptField>
        {
            new("Receipt", receipt.Number, ReceiptLineStyle.Strong),
            new("Date", time(receipt.PostedAtUtc)),
        };
        AddBranch(details, receipt.Business);
        details.Add(new("Received by", receipt.ReceivedBy));
        details.Add(new("Customer", $"{receipt.Customer} ({receipt.CustomerCode})" + (receipt.CustomerPhone is { } phone ? " · " + phone : string.Empty)));
        var totals = new List<ReceiptField>
        {
            new("Owed before this payment", Money(receipt.BalanceBefore)),
            new("AMOUNT RECEIVED", Rs(receipt.Amount), ReceiptLineStyle.Grand),
            new("Paid by " + receipt.Method + (string.IsNullOrWhiteSpace(receipt.Reference) ? string.Empty : $" ({receipt.Reference})"), Money(receipt.Amount)),
            new("Outstanding balance", Rs(receipt.BalanceAfter), ReceiptLineStyle.Strong),
        };
        var notes = new List<string> { "Amount in words: " + AmountInWords.Rupees(receipt.Amount) };
        if (receipt.IsTakenBack)
        {
            notes.Add("This payment was taken back later; the customer owes the amount again.");
        }

        return new ReceiptDocument(ReceiptKind.CustomerPayment, "PAYMENT RECEIPT", receipt.Number, receipt.IsReprint, Shop(receipt.Business), details, [], totals, notes,
            null, receipt.Business?.ReceiptFooter, []);
    }

    public static ReceiptDocument SupplierPayment(PaymentVoucher voucher, Func<DateTime, string> time, bool isReprint)
    {
        ArgumentNullException.ThrowIfNull(voucher);
        ArgumentNullException.ThrowIfNull(time);
        var payment = voucher.Payment;
        var details = new List<ReceiptField>
        {
            new("Voucher", payment.Number ?? string.Empty, ReceiptLineStyle.Strong),
            new("Date", payment.Date.ToString("dd-MMM-yyyy", Invariant)),
            new("Recorded", time(voucher.PostedAtUtc)),
        };
        AddBranch(details, voucher.Business);
        details.Add(new("Supplier", $"{payment.Supplier} ({voucher.SupplierCode})"));
        if (voucher.SupplierPhone is { Length: > 0 } phone)
        {
            details.Add(new("Supplier phone", phone));
        }

        if (voucher.SupplierAddress is { Length: > 0 } address)
        {
            details.Add(new("Supplier address", address));
        }

        if (payment.BillNumber is { } bill)
        {
            details.Add(new("Against bill", bill));
        }

        if (payment.EnteredBy is { } enteredBy)
        {
            details.Add(new("Entered by", enteredBy));
        }

        var totals = new List<ReceiptField>
        {
            new("Owed to the supplier before", Money(voucher.BalanceBefore)),
            new("AMOUNT PAID", Rs(payment.Amount), ReceiptLineStyle.Grand),
            new("Paid by " + payment.Method + (string.IsNullOrWhiteSpace(payment.Reference) ? string.Empty : $" ({payment.Reference})"), Money(payment.Amount)),
            new("Still owed to the supplier", Rs(voucher.BalanceAfter), ReceiptLineStyle.Strong),
        };
        var notes = new List<string> { "Amount in words: " + AmountInWords.Rupees(payment.Amount) };
        if (!string.IsNullOrWhiteSpace(payment.Notes))
        {
            notes.Add(payment.Notes);
        }

        if (payment.IsTakenBack)
        {
            notes.Add("This payment was taken back later.");
        }

        return new ReceiptDocument(ReceiptKind.SupplierPayment, "SUPPLIER PAYMENT VOUCHER", payment.Number ?? string.Empty, isReprint, Shop(voucher.Business), details, [],
            totals, notes, null, null, ["Received by (supplier)", "Paid by", "Approved by"]);
    }

    private static void AddBranch(List<ReceiptField> details, BusinessDetails? business)
    {
        if (!string.IsNullOrWhiteSpace(business?.BranchName))
        {
            details.Add(new("Branch", business.BranchName));
        }
    }

    private static void AddPoints(List<ReceiptField> totals, (string Label, int Points) first, (string Label, int Points) second, int? balance)
    {
        if (balance is not { } left)
        {
            return;
        }

        foreach (var (label, change) in new[] { first, second }.Where(p => p.Points != 0))
        {
            totals.Add(new(label, change.ToString("+#,##0;-#,##0", Invariant)));
        }

        totals.Add(new("Loyalty points now", left.ToString("#,##0", Invariant), ReceiptLineStyle.Strong));
    }
}

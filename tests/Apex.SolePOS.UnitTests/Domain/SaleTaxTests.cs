using System.Globalization;
using Apex.SolePOS.Application.Localization;
using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Application.Tax;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Tax;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>
/// Sales tax arithmetic: prices with or without tax, exempt items, discounts before or after tax, rounding per item or
/// per bill, dated rates; the FBR queue rules; Urdu wording and the Pakistan date format.
/// </summary>
public sealed class SaleTaxTests
{
    private static Sale NewSale(SaleTaxPolicy? policy = null)
    {
        var sale = new Sale(Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, Guid.CreateVersion7(), Guid.CreateVersion7(), new DateOnly(2026, 12, 22));
        sale.SetTaxPolicy(policy ?? SaleTaxPolicy.Default);
        return sale;
    }

    private static readonly Guid Group = Guid.CreateVersion7();

    private static LineTax Exclusive(decimal rate) => new(Group, rate, PriceIncludesTax: false, IsExempt: false);

    [Fact]
    public void Tax_inside_the_price_leaves_the_total_and_tax_added_on_top_raises_it()
    {
        var inclusive = NewSale();
        var line = inclusive.AddLine(Guid.CreateVersion7(), 1, 1_180m, 0m, 18m, 0m);
        Assert.Equal((1_180m, 180m, 1_180m, true), (line.NetAmount, line.TaxAmount, inclusive.GrandTotal, line.TaxIncluded));

        var exclusive = NewSale();
        var added = exclusive.AddLine(Guid.CreateVersion7(), 2, 1_000m, 0m, 0m, 0m, tax: Exclusive(18m));
        Assert.Equal((2_360m, 360m, 2_360m, 2_000m, false), (added.NetAmount, added.TaxAmount, exclusive.GrandTotal, exclusive.Subtotal, added.TaxIncluded));
        Assert.Equal((18m, Group), (added.TaxRatePercent, added.TaxCategoryId!.Value));
    }

    [Fact]
    public void Exempt_items_carry_no_tax_whatever_the_rate()
    {
        var sale = NewSale();
        var line = sale.AddLine(Guid.CreateVersion7(), 1, 2_000m, 0m, 0m, 0m, tax: new LineTax(Group, 18m, false, IsExempt: true));
        Assert.Equal((0m, 0m, 2_000m, true), (line.TaxRatePercent, line.TaxAmount, line.NetAmount, line.TaxExempt));
    }

    [Fact]
    public void Discounts_lower_the_tax_unless_tax_is_on_the_full_price()
    {
        // 1,000 + 18% with 100 off: tax on 900 is 162; on the full price 180.
        var after = NewSale();
        var a = after.AddLine(Guid.CreateVersion7(), 1, 1_000m, 100m, 0m, 0m, tax: Exclusive(18m));
        Assert.Equal((162m, 1_062m), (a.TaxAmount, after.GrandTotal));

        var full = NewSale(new SaleTaxPolicy(TaxRounding.PerLine, DiscountTaxTreatment.OnFullPrice));
        var f = full.AddLine(Guid.CreateVersion7(), 1, 1_000m, 100m, 0m, 0m, tax: Exclusive(18m));
        Assert.Equal((180m, 1_080m), (f.TaxAmount, full.GrandTotal));

        // A bill discount counts as a discount too, and its share lowers each item's tax.
        var bill = NewSale();
        bill.AddLine(Guid.CreateVersion7(), 1, 1_000m, 0m, 0m, 0m, tax: Exclusive(18m));
        bill.SetBillDiscount(100m, 0m);
        Assert.Equal((162m, 1_062m), (bill.TaxTotal, bill.GrandTotal));

        // Inside the price, the tax on the full price is never more than what is paid.
        var capped = NewSale(new SaleTaxPolicy(TaxRounding.PerLine, DiscountTaxTreatment.OnFullPrice));
        var c = capped.AddLine(Guid.CreateVersion7(), 1, 1_180m, 1_100m, 18m, 0m);
        Assert.Equal((80m, 80m), (c.NetAmount, c.TaxAmount));
    }

    [Fact]
    public void Rounding_per_bill_rounds_the_total_tax_once_and_still_adds_up_exactly()
    {
        // Three items of 10.05 + 5%: 0.5025 each, 0.50 per item (1.50) or 1.51 once for the bill.
        static Sale Bill(TaxRounding rounding)
        {
            var sale = NewSale(new SaleTaxPolicy(rounding, DiscountTaxTreatment.AfterDiscount));
            for (var i = 0; i < 3; i++)
            {
                sale.AddLine(Guid.CreateVersion7(), 1, 10.05m, 0m, 0m, 0m, tax: Exclusive(5m));
            }

            return sale;
        }

        var perLine = Bill(TaxRounding.PerLine);
        var perBill = Bill(TaxRounding.PerBill);
        Assert.Equal(1.50m, perLine.TaxTotal);
        Assert.Equal(1.51m, perBill.TaxTotal);
        Assert.Equal(perBill.Lines.Sum(l => l.NetAmount), perBill.GrandTotal);
        Assert.Equal(30.15m + 1.51m, perBill.GrandTotal);
    }

    [Fact]
    public void A_tax_group_takes_the_latest_rate_on_or_before_the_day()
    {
        var group = new TaxGroup(Group, "Footwear", 17m, true, false, true,
            [(new DateOnly(2027, 1, 1), 18m), (new DateOnly(2027, 7, 1), 15m)]);
        Assert.Equal(17m, group.RateOn(new DateOnly(2026, 12, 31)));
        Assert.Equal(18m, group.RateOn(new DateOnly(2027, 1, 1)));
        Assert.Equal(18m, group.RateOn(new DateOnly(2027, 6, 30)));
        Assert.Equal(15m, group.RateOn(new DateOnly(2027, 7, 1)));
        Assert.Equal(0m, (group with { IsExempt = true }).RateOn(new DateOnly(2027, 7, 1)));
    }

    [Fact]
    public void Only_a_business_registered_for_sales_tax_charges_it()
    {
        var footwear = new TaxGroup(Group, "Footwear", 18m, false, false, true, []);
        var off = new TaxGroup(Guid.CreateVersion7(), "Old", 10m, true, false, false, []);
        var day = new DateOnly(2026, 12, 22);
        Assert.Equal(LineTax.None, new TaxTable(false, TaxSettings.Default, [footwear]).For(Group, day));
        var registered = new TaxTable(true, TaxSettings.Default, [footwear, off]);
        Assert.Equal(Exclusive(18m), registered.For(Group, day));
        Assert.Equal(LineTax.None, registered.For(off.Id, day));      // a switched-off group charges nothing
        Assert.Equal(LineTax.None, registered.For(null, day));        // no group, no tax
        Assert.Throws<DomainException>(() => new TaxCategory(Guid.CreateVersion7(), "Too much", 101m, true));
        Assert.Throws<DomainException>(() => new TaxCategoryRate(Group, -1m, day, null, DateTime.UtcNow));
    }

    [Fact]
    public void An_fbr_number_is_only_taken_from_fbrs_own_answer_and_retries_wait_longer_each_time()
    {
        var now = new DateTime(2026, 12, 22, 5, 0, 0, DateTimeKind.Utc);
        var submission = new FbrSubmission(Guid.CreateVersion7(), FbrDocumentKind.Sale, Guid.CreateVersion7(), "S-0001", 4_500m, 0m, now);

        var noNumber = FbrService.Record(submission, new FbrClientResult(FbrResultKind.Accepted, "OK"), now);
        Assert.Equal((FbrAttemptOutcome.WillRetry, FbrSubmissionStatus.Waiting, (string?)null), (noNumber.Outcome, submission.Status, submission.FbrInvoiceNumber));
        Assert.Equal(now + TimeSpan.FromMinutes(1), submission.NextAttemptAtUtc);

        var accepted = FbrService.Record(submission, new FbrClientResult(FbrResultKind.Accepted, "OK", " FBR-42 "), now);
        Assert.Equal((FbrAttemptOutcome.Accepted, "FBR-42", 2), (accepted.Outcome, submission.FbrInvoiceNumber, accepted.Number));
        Assert.Throws<DomainException>(() => submission.Retry("again", now, now)); // done is done
        Assert.Throws<DomainException>(() => submission.SendAgain(now));

        Assert.Equal([1d, 2d, 4d, 8d, 16d, 32d, 60d, 60d], Enumerable.Range(1, 8).Select(a => FbrService.RetryDelay(a).TotalMinutes));
        Assert.False(new UnavailableFbrClient().IsAvailable);
        Assert.All(FbrSettings.Default.Checklist(true, new UnavailableFbrClient()), c => Assert.False(c.Met));
    }

    [Fact]
    public void Urdu_wording_is_real_urdu_and_receipts_keep_amounts_as_they_are()
    {
        Assert.All(UrduText.Translated, english =>
        {
            var urdu = UrduText.Find(english)!;
            Assert.Contains(urdu, ch => ch is >= '\u0600' and <= '\u06FF'); // Arabic script
        });
        Assert.Equal("Untranslated words", UrduText.Translate("Untranslated words"));
        Assert.All(UrduText.Translated, english => Assert.DoesNotContain(UrduText.Find(english)!, c => c is '(' or ')' or '[' or ']')); // brackets would flip on a wrapped line
        Assert.Equal("GRAND TOTAL · \u202Bکل رقم\u202C", UrduText.Both("GRAND TOTAL"));

        var shop = new ReceiptShop("D HOUSE OF SUPER STEPS", "BA Mall, Airport Road, Quetta", null, null, "Main");
        var receipt = new ReceiptDocument(ReceiptKind.Sale, "SALE RECEIPT", "S-0001", false, shop, [new ReceiptField("Cashier", "Ali")], [],
            [new ReceiptField("GRAND TOTAL", "Rs 4,500.00", ReceiptLineStyle.Grand), new ReceiptField("Paid by Cash", "4,500.00")], [], null, null, []);
        var both = UrduText.Bilingual(receipt);
        Assert.Equal("SALE RECEIPT · \u202Bفروخت کی رسید\u202C", both.Title);
        Assert.Equal(["Cashier · \u202Bکیشیئر\u202C"], both.Details.Select(d => d.Label));
        Assert.Equal(["GRAND TOTAL · \u202Bکل رقم\u202C", "Paid by Cash"], both.Totals.Select(t => t.Label));
        Assert.Equal(receipt.Totals.Select(t => t.Value), both.Totals.Select(t => t.Value));
        Assert.Equal([ReceiptBranding.Thanks, "\u202Bخریداری کا شکریہ!\u202C"], both.ClosingLines);
    }

    [Fact]
    public void Dates_are_shown_as_day_short_month_and_year()
    {
        var day = new DateTime(2026, 12, 22, 15, 30, 0);
        Assert.Equal("22-Dec-2026", day.ToString(DateFormats.Date, CultureInfo.InvariantCulture));
        Assert.Equal("22-Dec-2026 03:30 PM", day.ToString(DateFormats.DateTime, CultureInfo.InvariantCulture));
        Assert.Equal(DateFormats.Date, RegionalSettings.DateFormat);
        Assert.Equal(("PKR", "Pakistan"), (RegionalSettings.Currency, RegionalSettings.Country));
    }
}

using Apex.SolePOS.Application.Common;
using System.Security.Cryptography;
using System.Text;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>What every printed receipt says, the QR code, the thermal logo and the receipt settings.</summary>
public sealed class ReceiptComposerTests
{
    private static readonly BusinessDetails Shop = new("D House of Super Steps", "Main branch", "BA Mall, Airport Road, Quetta", Phone: "081 1234567",
        TaxNumber: "1234567-8", ExchangePolicy: "Exchange within 7 days with this receipt.", ReceiptFooter: "Visit again");

    private static string Time(DateTime utc) => utc.ToString("dd-MMM-yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static ReceiptData Sale(int lines = 2, decimal onCredit = 0m, decimal? balance = null) =>
        new(Guid.NewGuid(), "S-2612-000001", new DateTime(2026, 12, 21, 7, 0, 0, DateTimeKind.Utc), "Ayesha", "Counter 1", "Bilal Khan", "0300 1111111",
            SalePriceLevel.Retail,
            [.. Enumerable.Range(1, lines).Select(i => new ReceiptLine($"ART-{i:000}", "Ladies heel", "Black / 36", 1, 4_000m, 0m, 4_000m) { Size = "36", Colour = "Black" })],
            lines * 4_000m, 0m, 0m, 0m, lines * 4_000m,
            onCredit > 0
                ? [new ReceiptPayment("Cash", (lines * 4_000m) - onCredit, null), new ReceiptPayment("Customer account", onCredit, null)]
                : [new ReceiptPayment("Cash", (lines * 4_000m) + 1_000m, null)],
            (lines * 4_000m) + (onCredit > 0 ? 0m : 1_000m), onCredit > 0 ? 0m : 1_000m, onCredit, null, false)
        {
            Business = Shop,
            CustomerBalance = balance,
        };

    private static IEnumerable<string> Texts(ReceiptDocument receipt) =>
        new[] { receipt.Shop.Name, receipt.Shop.Address, receipt.Shop.Contact ?? string.Empty, receipt.Title }
            .Concat(receipt.Details.SelectMany(d => new[] { d.Label, d.Value }))
            .Concat(receipt.Groups.SelectMany(g => g.Items.SelectMany(i => new[] { i.ArticleNumber, i.Description, i.Size ?? string.Empty, i.Colour ?? string.Empty })))
            .Concat(receipt.Totals.SelectMany(t => new[] { t.Label, t.Value }))
            .Concat(receipt.ClosingLines).Concat(ReceiptBranding.FooterLines);

    [Fact]
    public void Tax_added_and_tax_included_are_shown_apart_and_an_fbr_number_only_when_fbr_gave_one()
    {
        var plain = ReceiptComposer.Sale(Sale(), Time);
        Assert.DoesNotContain(plain.Details, d => d.Label == "FBR invoice");
        Assert.DoesNotContain(plain.Totals, t => t.Label.StartsWith("Sales tax", StringComparison.Ordinal));

        var taxed = ReceiptComposer.Sale(Sale() with { Tax = 1_000m, TaxAdded = 720m, FbrInvoiceNumber = "FBR-123" }, Time);
        Assert.Contains(taxed.Details, d => d is { Label: "FBR invoice", Value: "FBR-123" });
        Assert.Contains(taxed.Totals, t => t.Label == "Sales tax (added)" && t.Value.Contains("720.00", StringComparison.Ordinal));
        Assert.Contains(taxed.Totals, t => t.Label == "Sales tax (included)" && t.Value.Contains("280.00", StringComparison.Ordinal));
    }

    [Fact]
    public void A_sale_receipt_has_the_mandatory_header_items_totals_and_software_support_footer()
    {
        var receipt = ReceiptComposer.Sale(Sale(), Time);

        Assert.Equal("D HOUSE OF SUPER STEPS", receipt.Shop.Name);
        Assert.Equal("BA Mall, Airport Road, Quetta", receipt.Shop.Address);
        Assert.Equal("Tel 081 1234567", receipt.Shop.Contact);
        Assert.Equal("Main branch", receipt.Shop.Branch);
        Assert.Contains(receipt.Details, d => d is { Label: "Invoice", Value: "S-2612-000001" });
        Assert.Contains(receipt.Details, d => d is { Label: "Date", Value: "21-Dec-2026 07:00" });
        Assert.Contains(receipt.Details, d => d is { Label: "Branch", Value: "Main branch" });
        Assert.Contains(receipt.Details, d => d is { Label: "Cashier", Value: "Ayesha" });
        Assert.Contains(receipt.Details, d => d.Label == "Customer" && d.Value.StartsWith("Bilal Khan", StringComparison.Ordinal));

        var item = Assert.Single(receipt.Groups).Items[0];
        Assert.Equal(("ART-001", "Ladies heel", "36", "Black", 1, 4_000m, 4_000m), (item.ArticleNumber, item.Description, item.Size, item.Colour, item.Quantity, item.UnitPrice, item.Total));

        Assert.Contains(receipt.Totals, t => t is { Label: "GRAND TOTAL", Value: "Rs 8,000.00", Style: ReceiptLineStyle.Grand });
        Assert.Contains(receipt.Totals, t => t is { Label: "Amount received", Value: "9,000.00" });
        Assert.Contains(receipt.Totals, t => t is { Label: "Change", Value: "1,000.00" });
        Assert.DoesNotContain(receipt.Totals, t => t.Label == "Outstanding balance");
        Assert.Equal("Exchange within 7 days with this receipt.", receipt.Policy);
        Assert.Equal(["Visit again", "Thank you for shopping!"], receipt.ClosingLines);
        Assert.Equal(["Powered by Apex SolePOS", "Developed by Apex Integrated Services (Pvt.) Ltd.", "Software Support WhatsApp: 0371 2218055"],
            ReceiptBranding.FooterLines);
        Assert.Equal("https://wa.me/923712218055", ReceiptBranding.SupportUrl);
        Assert.Equal("S-2612-000001", receipt.CodeValue);
    }

    [Fact]
    public void The_developer_number_is_only_ever_called_software_support()
    {
        var all = new[]
        {
            ReceiptComposer.Sale(Sale(), Time),
            ReceiptComposer.Return(Return(exchange: false), Time),
            ReceiptComposer.Return(Return(exchange: true), Time),
            ReceiptComposer.CustomerPayment(Payment(), Time),
            ReceiptComposer.SupplierPayment(Voucher(), Time, isReprint: true),
        };

        foreach (var receipt in all)
        {
            var lines = Texts(receipt).Where(t => t.Contains("2218055", StringComparison.Ordinal)).ToList();
            Assert.Equal(["Software Support WhatsApp: 0371 2218055"], lines);
            Assert.DoesNotContain(Texts(receipt), t => t.Contains("2218055", StringComparison.Ordinal) && !t.Contains("Software Support", StringComparison.Ordinal));
        }

        Assert.Equal([ReceiptKind.Sale, ReceiptKind.Return, ReceiptKind.Exchange, ReceiptKind.CustomerPayment, ReceiptKind.SupplierPayment], all.Select(r => r.Kind));
        Assert.All(all.Take(4), r => Assert.Contains("Thank you for shopping!", r.ClosingLines));
        Assert.Empty(all[4].ClosingLines); // the supplier's voucher is not a shopping receipt
    }

    [Fact]
    public void A_credit_sale_shows_what_went_on_the_account_and_the_outstanding_balance()
    {
        var receipt = ReceiptComposer.Sale(Sale(onCredit: 3_000m, balance: 7_500m), Time);

        Assert.Contains(receipt.Totals, t => t is { Label: "On the customer's account", Value: "3,000.00" });
        Assert.Contains(receipt.Totals, t => t is { Label: "Outstanding balance", Value: "Rs 7,500.00", Style: ReceiptLineStyle.Strong });
        Assert.Contains(receipt.Totals, t => t is { Label: "Amount received", Value: "5,000.00" });
        Assert.DoesNotContain(receipt.Totals, t => t.Label == "Change");
    }

    [Fact]
    public void Long_article_numbers_and_long_receipts_are_kept_whole()
    {
        var article = "ART-" + new string('9', 46); // the longest article number the catalogue allows is 50
        var sale = Sale(lines: 80) is var s ? s with { Lines = [.. s.Lines.Select((l, i) => i == 0 ? l with { ArticleNumber = article } : l)] } : null!;

        var receipt = ReceiptComposer.Sale(sale, Time);

        Assert.Equal(80, receipt.Groups[0].Items.Count);
        Assert.Equal(article, receipt.Groups[0].Items[0].ArticleNumber);
        Assert.Contains(receipt.Totals, t => t is { Label: "Subtotal (80 pieces)", Value: "320,000.00" });
    }

    [Fact]
    public void An_old_receipt_without_a_snapshot_or_shop_name_still_has_the_mandatory_header()
    {
        var receipt = ReceiptComposer.Sale(Sale() with { Business = null }, Time);

        Assert.Equal((BrandInfo.Current.ShopName.ToUpperInvariant(), BrandInfo.Current.BusinessAddress, null), (receipt.Shop.Name, receipt.Shop.Address, receipt.Shop.Contact));
        Assert.Null(receipt.Policy);
        Assert.Equal(["Thank you for shopping!"], receipt.ClosingLines);

        // The shop's own thanks is not printed twice.
        var thanked = ReceiptComposer.Sale(Sale() with { Business = Shop with { ReceiptFooter = "Thank you for shopping with us!\nFollow us online" } }, Time);
        Assert.Equal(["Follow us online", "Thank you for shopping!"], thanked.ClosingLines);
    }

    [Fact]
    public void A_reprint_says_so_in_its_heading()
    {
        Assert.Equal("SALE RECEIPT — REPRINT", ReceiptComposer.Sale(Sale() with { IsReprint = true }, Time).Heading);
        Assert.Equal("SALE RECEIPT", ReceiptComposer.Sale(Sale(), Time).Heading);
    }

    [Fact]
    public void Return_and_exchange_receipts_show_returned_and_new_items()
    {
        var refund = ReceiptComposer.Return(Return(exchange: false), Time);
        Assert.Equal("RETURN RECEIPT", refund.Title);
        Assert.Equal("R-0001", refund.Number);
        var returned = Assert.Single(refund.Groups);
        Assert.Equal("ART-001", returned.Items[0].ArticleNumber);
        Assert.Null(returned.Items[0].UnitPrice);
        Assert.Contains(refund.Totals, t => t is { Label: "Paid back (Cash)", Value: "Rs 4,000.00", Style: ReceiptLineStyle.Grand });
        Assert.Contains(refund.Details, d => d is { Label: "Original invoice", Value: "S-2612-000001" });
        Assert.Equal(["Customer signature"], refund.Signatures);

        var exchange = ReceiptComposer.Return(Return(exchange: true), Time);
        Assert.Equal("EXCHANGE RECEIPT", exchange.Title);
        Assert.Equal(2, exchange.Groups.Count);
        Assert.Equal("New items · invoice S-2612-000009", exchange.Groups[1].Heading);
        Assert.Contains(exchange.Details, d => d is { Label: "Exchange", Value: "EX-0001" });
        Assert.Equal("S-2612-000009", exchange.CodeValue);
    }

    [Fact]
    public void Payment_receipts_show_the_balance_before_and_after()
    {
        var customer = ReceiptComposer.CustomerPayment(Payment(), Time);
        Assert.Equal("PAYMENT RECEIPT", customer.Title);
        Assert.Contains(customer.Totals, t => t is { Label: "Owed before this payment", Value: "10,000.00" });
        Assert.Contains(customer.Totals, t => t is { Label: "AMOUNT RECEIVED", Value: "Rs 4,000.00" });
        Assert.Contains(customer.Totals, t => t is { Label: "Outstanding balance", Value: "Rs 6,000.00" });

        var voucher = ReceiptComposer.SupplierPayment(Voucher(), Time, isReprint: false);
        Assert.Equal("SUPPLIER PAYMENT VOUCHER", voucher.Title);
        Assert.Contains(voucher.Totals, t => t is { Label: "Still owed to the supplier", Value: "Rs 15,000.00" });
        Assert.Equal(3, voucher.Signatures.Count);
    }

    [Fact]
    public void Receipt_settings_are_checked()
    {
        Assert.Null(ReceiptSettings.Default.Check());
        Assert.NotNull((ReceiptSettings.Default with { FontSize = 20m }).Check());
        Assert.NotNull((ReceiptSettings.Default with { Copies = 0 }).Check());
        Assert.NotNull((ReceiptSettings.Default with { Copies = 6 }).Check());
        Assert.NotNull((ReceiptSettings.Default with { SheetMarginMm = 2m }).Check());
        Assert.NotNull((ReceiptSettings.Default with { RollMarginMm = 9m }).Check());
        Assert.NotNull((ReceiptSettings.Default with { Paper = (ReceiptPaper)9 }).Check());
        Assert.Null((ReceiptSettings.Default with { Paper = ReceiptPaper.A5, FontSize = 10.5m, Copies = 2, Code = ReceiptCode.QrCode }).Check());
        Assert.Equal(48m, ReceiptSettings.PrintableRollWidthMm(ReceiptPaper.Thermal58));
        Assert.Equal((210m, 297m), ReceiptSettings.PaperSize(ReceiptPaper.A4));
        Assert.Equal((148m, (decimal?)210m), ReceiptSettings.PaperSize(ReceiptPaper.A5));
    }

    // Reference values: the Python "qrcode" package (byte mode, level M, the same mask), modules joined row by row as 1/0.
    [Theory]
    [InlineData("S-2612-000001", 0, 1, "a15a21dac6ae715bbc8128c18784516dfc0180cb2a93c19940a21fde678830b0")]
    [InlineData("S-2612-000001", 5, 1, "63aa0e96b713d7d061b3c51c2fcfab155f7991458c46a935eeeda27010ea4256")]
    [InlineData("EX-0001", 3, 1, "8c273fe8c78922bca1425b75224bbc4d7c4de3b4ae13d35c55e858f83e4096a7")]
    [InlineData("https://wa.me/923712218055", 2, 2, "78a73b3e8d53ef9a3c12389a135927964446c3352c2f0ec4775fb36b3e172261")]
    [InlineData("A*60", 7, 4, "865c2c767c6396f735a627518b98c735fe8e347dd491e04cfde23e7617a89857")]
    [InlineData("Q*120", 1, 7, "3e1c491926730f0e0287009359b54226c979cb570d3b67be8c5bcdfc11a48b2c")]
    [InlineData("x*150", 4, 8, "6ae0c5b8c35224583b9577e8c580e76318577a0a5c144eaec56548ca7a791dd4")]
    [InlineData("y*200", 6, 10, "77c849931a6c1b3b8ea61f11bf6c9ac712690e4535cb27be544a5ea326fe8d20")]
    public void The_qr_code_matches_a_reference_encoder(string text, int mask, int version, string sha256)
    {
        if (text.Split('*') is [var letter, var count])
        {
            text = string.Concat(Enumerable.Repeat(letter, int.Parse(count, System.Globalization.CultureInfo.InvariantCulture)));
        }

        var code = QrCode.Encode(text, mask);

        Assert.Equal(version, code.Version);
        Assert.Equal((version * 4) + 17, code.Size);
        var rows = Enumerable.Range(0, code.Size).Select(r => string.Concat(Enumerable.Range(0, code.Size).Select(c => code[r, c] ? '1' : '0')));
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join('\n', rows)))));
    }

    [Fact]
    public void The_qr_code_picks_a_mask_and_refuses_text_too_long_for_a_receipt()
    {
        var code = QrCode.Encode("S-2612-000001");
        Assert.InRange(code.Mask, 0, 7);
        Assert.Equal(21, code.Size);
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('z', 214)));
    }

    [Fact]
    public void The_thermal_logo_is_black_dots_on_a_copy_and_light_areas_stay_white()
    {
        // A 4x2 picture: white, cream, mid grey, black on each row (BGRA).
        byte[] pixels =
        [
            255, 255, 255, 255, 220, 240, 250, 255, 128, 128, 128, 255, 0, 0, 0, 255,
            255, 255, 255, 255, 220, 240, 250, 255, 128, 128, 128, 255, 0, 0, 0, 255,
        ];
        var original = pixels.ToArray();

        var grey = ThermalImage.GreyFromBgra(pixels, 4, 2, 16);
        var dots = ThermalImage.Dither(grey, 4, 2);

        Assert.Equal(original, pixels); // the source pixels are untouched
        Assert.Equal(255, grey[0]);
        Assert.True(grey[1] > 235); // the cream of the logo panel prints as paper
        Assert.False(dots[0] || dots[1] || dots[4] || dots[5]);
        Assert.True(dots[3] && dots[7]);
        Assert.Equal(255, ThermalImage.Grey(0, 0, 0, alpha: 0)); // transparent = paper

        // A large mid-grey area becomes about half black dots.
        var flat = Enumerable.Repeat((byte)128, 100 * 100).ToArray();
        var share = ThermalImage.Dither(flat, 100, 100).Count(d => d) / 10_000d;
        Assert.InRange(share, 0.45, 0.55);
    }

    private static ReturnReceiptData Return(bool exchange)
    {
        var newSale = exchange ? Sale(lines: 1) with { Number = "S-2612-000009", Payments = [new ReceiptPayment("Exchange credit", 4_000m, null)], Paid = 4_000m, Change = 0m } : null;
        return new ReturnReceiptData(Guid.NewGuid(), "R-0001", "S-2612-000001", new DateTime(2026, 12, 20, 7, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc), "Ayesha", "Bilal Khan", null,
            [new ReturnReceiptLine("ART-001", "Ladies heel", "Black / 36", 1, 4_000m, "Good", "Too small") { Size = "36", Colour = "Black" }],
            4_000m, 0m, exchange ? 4_000m : 0m, exchange ? 0m : 4_000m, exchange ? null : "Cash", null, null, null, exchange ? "EX-0001" : null, newSale, false)
        {
            Business = Shop,
        };
    }

    private static CustomerPaymentReceipt Payment() =>
        new(Guid.NewGuid(), "CP-0001", new DateTime(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc), new DateOnly(2026, 12, 21), "Bilal Khan", "C0001", null, "Cash", null,
            4_000m, 10_000m, 6_000m, "Ayesha", false, false)
        {
            Business = Shop,
        };

    private static PaymentVoucher Voucher() =>
        new(new SupplierPaymentItem(Guid.NewGuid(), "SP-0001", new DateOnly(2026, 12, 21), Guid.NewGuid(), "Servis Shoes", 5_000m, "Cash", null, "PB-0001", null, "Owner"),
            "SUP-001", null, null, 20_000m, 15_000m, new DateTime(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc))
        {
            Business = Shop,
        };
}

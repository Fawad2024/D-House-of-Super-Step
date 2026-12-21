using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using ZXing;
using ZXing.Common;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>
/// The barcodes and QR codes printed on labels are read back by an independent scanner library (ZXing), drawn the way
/// the printer draws them: every module a whole number of printer dots, at 203 and 300 dpi, with and without ink spread.
/// </summary>
public sealed class BarcodeScanningTests
{
    private static readonly BarcodeFormat[] LinearFormats = [BarcodeFormat.EAN_13, BarcodeFormat.EAN_8, BarcodeFormat.UPC_A, BarcodeFormat.CODE_128];

    /// <summary>A grey image of the bars: <paramref name="dots"/> pixels a module, quiet zones white, and black bars grown by <paramref name="spread"/> pixels.</summary>
    internal static (byte[] Pixels, int Width, int Height) Raster(BarcodeSymbol symbol, int dots, int spread = 0, int height = 60)
    {
        var width = symbol.TotalModules * dots;
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)255);
        for (var m = 0; m < symbol.Modules.Count; m++)
        {
            if (!symbol.Modules[m])
            {
                continue;
            }

            var from = (symbol.QuietLeft + m) * dots;
            for (var x = from; x < Math.Min(width, from + dots + spread); x++)
            {
                for (var y = 0; y < height; y++)
                {
                    pixels[(y * width) + x] = 0;
                }
            }
        }

        return (pixels, width, height);
    }

    internal static Result? Scan(byte[] pixels, int width, int height, params BarcodeFormat[] formats)
    {
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = false,
            Options = new DecodingOptions { PossibleFormats = formats, TryHarder = true },
        };
        return reader.Decode(new RGBLuminanceSource(pixels, width, height, RGBLuminanceSource.BitmapFormat.Gray8));
    }

    private static Result? Scan(BarcodeSymbol symbol, int dots, int spread = 0)
    {
        var (pixels, width, height) = Raster(symbol, dots, spread);
        return Scan(pixels, width, height, LinearFormats);
    }

    [Theory]
    [InlineData("4006381333931", BarcodeKind.Ean13, "4006381333931")]
    [InlineData("8964000123454", BarcodeKind.Ean13, "8964000123454")] // a Pakistani (896) number
    [InlineData("036000291452", BarcodeKind.UpcA, "036000291452")]
    [InlineData("96385074", BarcodeKind.Ean8, "96385074")]
    [InlineData("1056-BLK-36", BarcodeKind.Code128, "1056-BLK-36")]
    [InlineData("1056BLK38W", BarcodeKind.Code128, "1056BLK38W")]
    [InlineData("10560036", BarcodeKind.Code128, "10560036")]
    [InlineData("A", BarcodeKind.Code128, "A")]
    public void Printed_barcodes_scan_back_to_the_stored_value(string value, BarcodeKind kind, string expected)
    {
        var symbol = BarcodeSymbols.Create(value, kind);
        foreach (var (dots, spread) in new[] { (2, 0), (3, 0), (3, 1), (4, 1), (5, 0) })
        {
            var result = Scan(symbol, dots, spread);
            Assert.True(result is not null, $"{value} at {dots} dots a module (+{spread}) did not scan");

            // A UPC-A may be reported as the EAN-13 it is (with a leading 0): the till finds either.
            var text = result.BarcodeFormat == BarcodeFormat.EAN_13 && kind == BarcodeKind.UpcA ? result.Text[1..] : result.Text;
            Assert.Equal(expected, text);
        }
    }

    [Theory]
    [InlineData(BarcodeKind.Ean13, BarcodeFormat.EAN_13, 95)]
    [InlineData(BarcodeKind.Ean8, BarcodeFormat.EAN_8, 67)]
    public void Ean_symbols_have_the_standard_size_and_scan_as_their_kind(BarcodeKind kind, BarcodeFormat format, int modules)
    {
        var symbol = BarcodeSymbols.Create(kind == BarcodeKind.Ean13 ? "4006381333931" : "96385074", kind);
        Assert.Equal(modules, symbol.Modules.Count);
        Assert.Equal(format, Scan(symbol, 3)!.BarcodeFormat);
    }

    [Fact]
    public void A_manufacturer_barcode_with_a_wrong_check_digit_is_never_printed()
    {
        Assert.Throws<DomainException>(() => BarcodeSymbols.Create("4006381333932", BarcodeKind.Ean13));
        Assert.Throws<DomainException>(() => BarcodeSymbols.Create("036000291453", BarcodeKind.UpcA));
        Assert.Throws<DomainException>(() => BarcodeSymbols.Create("96385075", BarcodeKind.Ean8));
    }

    [Fact]
    public void Compact_code_128_uses_digit_pairs_and_scans_the_same_as_plain_code_128()
    {
        // All digits: start C, two digits a symbol.
        var digits = Code128.SymbolsCompact("10560036");
        Assert.Equal(Code128.StartC, digits[0]);
        Assert.Equal(1 + 4 + 1 + 1, digits.Count); // start, 4 pairs, check, stop
        Assert.True(Code128.SymbolsCompact("10560036").Count < Code128.Symbols("10560036").Count);

        // Random printable texts with digit runs: the compact bars and the plain bars read back the same.
        var random = new Random(20261221);
        const string alphabet = "0123456789012345678901234567890123456789ABCDEFGHJKLMNPRSTWXYZ-/. abcxyz";
        for (var i = 0; i < 400; i++)
        {
            var text = new string([.. Enumerable.Range(0, random.Next(1, 24)).Select(_ => alphabet[random.Next(alphabet.Length)])]).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var compact = BarcodeSymbols.Create(text, BarcodeKind.Code128);
            Assert.Equal(text, Scan(compact, 2)?.Text);
            Assert.True(Code128.SymbolsCompact(text).Count <= Code128.Symbols(text).Count, text);
        }
    }

    [Theory]
    [InlineData("1056-BLK-36")]
    [InlineData("8964000123454")]
    [InlineData("D HOUSE OF SUPER STEPS 1056 BLK 38 PKR 3,500")]
    public void Printed_qr_codes_scan_back_to_the_stored_value(string value)
    {
        var qr = QrCode.Encode(value);
        foreach (var dots in new[] { 3, 4, 6 })
        {
            const int quiet = 4;
            var width = (qr.Size + (2 * quiet)) * dots;
            var pixels = new byte[width * width];
            Array.Fill(pixels, (byte)255);
            for (var row = 0; row < qr.Size; row++)
            {
                for (var column = 0; column < qr.Size; column++)
                {
                    if (!qr[row, column])
                    {
                        continue;
                    }

                    for (var y = 0; y < dots; y++)
                    {
                        Array.Fill(pixels, (byte)0, ((((row + quiet) * dots) + y) * width) + ((column + quiet) * dots), dots);
                    }
                }
            }

            var result = Scan(pixels, width, width, BarcodeFormat.QR_CODE);
            Assert.True(result is not null, $"QR of {value} at {dots} dots a module did not scan");
            Assert.Equal(value, result.Text);
        }
    }
}

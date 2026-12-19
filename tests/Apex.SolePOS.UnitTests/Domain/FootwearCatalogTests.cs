using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class FootwearCatalogTests
{
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid Category = Guid.CreateVersion7();

    [Theory]
    [InlineData("37", "37")]
    [InlineData("37.0", "37")]
    [InlineData("37.5", "37.5")]
    [InlineData("37,5", "37.5")]
    [InlineData("7½", "7.5")]
    [InlineData("7 1/2", "7.5")]
    [InlineData("10k", "10K")]
    [InlineData("xl", "XL")]
    [InlineData("free", SizeLabels.FreeSize)]
    [InlineData("Free Size", SizeLabels.FreeSize)]
    public void Sizes_are_text_and_half_sizes_are_written_with_a_point(string input, string expected) =>
        Assert.Equal(expected, SizeLabels.Normalize(input));

    [Theory]
    [InlineData("36-41", false, "36,37,38,39,40,41")]
    [InlineData("36 - 38", true, "36,36.5,37,37.5,38")]
    [InlineData("36–38", false, "36,37,38")]
    [InlineData("6.5-8", false, "6.5,7,7.5,8")]
    [InlineData("36, 37 38;39", false, "36,37,38,39")]
    [InlineData("7 1/2, 8", false, "7.5,8")]
    [InlineData("S, M, L, M", false, "S,M,L")]
    [InlineData("free size", false, "Free Size")]
    public void Size_lists_accept_ranges_half_sizes_and_labels(string input, bool halfSizes, string expected) =>
        Assert.Equal(expected.Split(','), SizeLabels.ParseList(input, halfSizes));

    [Theory]
    [InlineData("41-36")]
    [InlineData("1-100")]
    [InlineData("37#")]
    public void Impossible_size_lists_are_refused(string input) =>
        Assert.Throws<DomainException>(() => SizeLabels.ParseList(input));

    [Theory]
    [InlineData("36", "36")]
    [InlineData("37.5", "37H")]
    [InlineData("7.25", "7P25")]
    [InlineData(SizeLabels.FreeSize, "FS")]
    [InlineData("10K", "10K")]
    [InlineData("UK 8", "UK8")]
    public void Size_codes_for_skus(string label, string code) => Assert.Equal(code, SizeLabels.Code(label));

    [Fact]
    public void Numeric_sizes_sort_by_value_and_labels_after_them()
    {
        var labels = new[] { "38", "36.5", "XL", "36", "S" };
        var sorted = labels.Select((l, i) => (l, SizeLabels.SortOrder(l, i))).OrderBy(x => x.Item2).Select(x => x.l);
        Assert.Equal(["36", "36.5", "38", "XL", "S"], sorted);
        Assert.Equal(37.5m, SizeLabels.NumericValue("37.5"));
        Assert.Null(SizeLabels.NumericValue("XL"));
    }

    [Theory]
    [InlineData("Black", "BLK")]
    [InlineData("beige", "BEI")]
    [InlineData("Off White", "OWT")]
    [InlineData("Maroon", "MRN")]
    [InlineData("Turquoise", "TUR")]
    [InlineData("Light Sea Green", "LSG")]
    [InlineData("Dark Plum", "DPL")]
    public void Colour_codes(string name, string code) => Assert.Equal(code, ColourCodes.Suggest(name));

    [Fact]
    public void Skus_combine_article_colour_size_and_width()
    {
        Assert.Equal("1056-BLK-36", Sku.Create("1056", "BLK", "36"));
        Assert.Equal("1056-BEI-37H", Sku.Create("1056", "BEI", "37H"));
        Assert.Equal("1056-BLK-38-W", Sku.Create("1056", "BLK", "38", "W"));
        Assert.Equal("00125", Sku.Create("00125", null, null));
        Assert.Equal("LAD-001-BLK-36", Sku.Create("LAD-001", "BLK", "36"));
        Assert.Equal("A-12-5-X-RED", Sku.Create("A/12.5_X", "RED", null));
        Assert.Equal("1056-BLK-36-2", Sku.WithSuffix("1056-BLK-36", 2));
        Assert.True(Sku.Create(new string('9', 30), "BLACKISH", "37H", "EEE").Length <= Sku.MaxLength);
    }

    [Fact]
    public void Variant_keys_include_the_width_and_stay_compatible_without_one()
    {
        var colour = Guid.CreateVersion7();
        var size = Guid.CreateVersion7();
        Assert.Equal($"{colour:N}|{size:N}", ProductVariant.KeyFor(colour, size));
        Assert.Equal($"{colour:N}|{size:N}|EE", ProductVariant.KeyFor(colour, size, " ee "));
        Assert.Equal("-|-", ProductVariant.KeyFor(null, null, ""));
        Assert.Throws<DomainException>(() => ProductVariant.NormalizeWidth("W*"));
        var variant = new ProductVariant(Guid.CreateVersion7(), colour, size, "1056-BLK-38-W", 4500m, 2500m, "w");
        Assert.Equal("W", variant.Width);
        Assert.Equal(2500m, variant.CostPrice);
        Assert.Equal(2500m, variant.ChangeCostPrice(2600m));
        Assert.Throws<DomainException>(() => variant.ChangeCostPrice(-1m));
    }

    [Fact]
    public void Product_prices_need_a_minimum_not_above_the_retail_price()
    {
        var product = new Product(Organization, "1056", "Ladies Formal Heel", Category, 4500m, 2500m);
        Assert.Equal(2500m, product.PurchaseCost);
        product.SetPricing(2500m, 4500m, 3800m, 4000m);
        Assert.Equal((3800m, 4000m), (product.WholesalePrice!.Value, product.MinimumSalePrice!.Value));
        Assert.Throws<DomainException>(() => product.SetPricing(2500m, 4500m, null, 4600m));
        Assert.Throws<DomainException>(() => product.SetPricing(-1m, 4500m, null, null));
        Assert.Throws<DomainException>(() => product.SetPricing(1m, 4500.555m, null, null));
        Assert.Throws<DomainException>(() => product.SetReorderLevel(-1));
        Assert.Throws<DomainException>(() => product.SetDefaultSalePrice(3999m));
    }

    [Theory]
    [InlineData("4006381333931", BarcodeKind.Ean13)]
    [InlineData("036000291452", BarcodeKind.UpcA)]
    [InlineData("96385074", BarcodeKind.Ean8)]
    [InlineData("1056-BLK-36", BarcodeKind.Code128)]
    [InlineData("12345", BarcodeKind.Code128)]
    public void Barcode_types_are_detected(string value, BarcodeKind kind)
    {
        Assert.Equal(kind, Barcodes.Detect(value));
        Assert.Null(Barcodes.Check(value, kind));
    }

    [Fact]
    public void Code_128_patterns_are_well_formed()
    {
        Assert.Equal(107, Code128.SymbolCount);
        for (var symbol = 0; symbol < Code128.SymbolCount; symbol++)
        {
            var pattern = Code128.PatternOf(symbol);
            Assert.Equal(symbol == Code128.Stop ? 13 : 11, pattern.Sum(c => c - '0'));
        }

        Assert.Equal(Code128.SymbolCount, Enumerable.Range(0, Code128.SymbolCount).Select(Code128.PatternOf).Distinct().Count());
    }

    [Fact]
    public void Code_128_adds_start_check_and_stop_symbols()
    {
        // Start B (104) + "PJJ123C": check = (104 + 48·1 + 42·2 + 42·3 + 17·4 + 18·5 + 19·6 + 35·7) mod 103 = 879 mod 103 = 55.
        Assert.Equal([104, 48, 42, 42, 17, 18, 19, 35, 55, 106], Code128.Symbols("PJJ123C"));
        var widths = Code128.Encode("1056-BLK-36");
        Assert.Equal((11 * 13) + 13, widths.Sum());
        Assert.Equal([2, 1, 1, 2, 1, 4], widths.Take(6));
        Assert.Throws<DomainException>(() => Code128.Encode("é"));
    }

    [Theory]
    [InlineData(PriceChangeMode.SetTo, 5000, 4500, 5000)]
    [InlineData(PriceChangeMode.ChangeByAmount, -250, 4500, 4250)]
    [InlineData(PriceChangeMode.ChangeByPercent, 10, 4500, 4950)]
    [InlineData(PriceChangeMode.ChangeByPercent, 7.5, 1999.99, 2149.99)]
    [InlineData(PriceChangeMode.ChangeByPercent, -15, 3333, 2833.05)]
    public void Bulk_price_changes_round_to_paisa(PriceChangeMode mode, double value, double current, double expected) =>
        Assert.Equal((decimal)expected, new PriceChange(mode, (decimal)value).Apply((decimal)current));

    [Fact]
    public void Default_categories_are_the_footwear_list()
    {
        Assert.Equal(16, DefaultCategories.Names.Count);
        Assert.Equal("Ladies Shoes", DefaultCategories.Names[0]);
        Assert.Equal("Accessories", DefaultCategories.Names[^1]);
        Assert.Equal(DefaultCategories.Names.Count, DefaultCategories.Names.Select(Check.NormalizeKey).Distinct().Count());
    }

    [Theory]
    [InlineData("Ladies", "Ladies")]
    [InlineData("Women", "Ladies")]
    [InlineData("gents", "Men")]
    [InlineData("", "Unisex")]
    public void Gender_words_from_spreadsheets(string text, string expected) =>
        Assert.Equal(expected, CatalogText.Gender(CatalogText.ParseGender(text)!.Value));

    [Theory]
    [InlineData("free size", SizeSystem.FreeSize)]
    [InlineData("uk", SizeSystem.UK)]
    [InlineData("", SizeSystem.EU)]
    public void Size_systems_from_spreadsheets(string text, SizeSystem expected) => Assert.Equal(expected, CatalogText.ParseSizeSystem(text));
}

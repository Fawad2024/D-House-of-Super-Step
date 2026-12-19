using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class CatalogIdentityTests
{
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid Category = Guid.CreateVersion7();

    [Theory]
    [InlineData("00125", "00125", "00125")]
    [InlineData("1056", "1056", "1056")]
    [InlineData("B-2081", "B-2081", "B-2081")]
    [InlineData("LAD-001", "LAD-001", "LAD-001")]
    [InlineData("  lad-001 ", "lad-001", "LAD-001")]
    [InlineData("LAD – 001", "LAD – 001", "LAD-001")]
    [InlineData("A/12.5_x", "A/12.5_x", "A/12.5_X")]
    [InlineData("KID  2081", "KID 2081", "KID2081")]
    public void Article_numbers_keep_their_display_form_and_normalize_for_uniqueness(string input, string display, string normalized)
    {
        Assert.Null(ArticleNumber.Check(input));
        Assert.Equal((display, normalized), ArticleNumber.Parse(input));
    }

    [Fact]
    public void Leading_zeros_make_a_different_article()
    {
        Assert.NotEqual(ArticleNumber.Normalize("00125"), ArticleNumber.Normalize("125"));
        Assert.Equal(ArticleNumber.Normalize("lad-001"), ArticleNumber.Normalize("LAD-001"));
        Assert.NotEqual(ArticleNumber.Normalize("B-2081"), ArticleNumber.Normalize("B2081"));

        var product = new Product(Organization, "00125", "Ladies sandal", Category, 2_500m);
        Assert.Equal("00125", product.ArticleNumber);
        Assert.Equal("00125", product.NormalizedArticleNumber);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    [InlineData("B#2081")]
    [InlineData("ÄRT-1")]
    [InlineData("1234567890123456789012345678901")]
    public void Invalid_article_numbers_are_refused(string input)
    {
        Assert.NotNull(ArticleNumber.Check(input));
        Assert.Throws<DomainException>(() => new Product(Organization, input, "Shoe", Category, 1m));
    }

    [Fact]
    public void Sku_is_built_from_article_colour_and_size_with_only_safe_characters()
    {
        Assert.Equal("B-2081-BLK-42", Sku.Create("B-2081", "blk", "42"));
        Assert.Equal("00125", Sku.Create("00125", null, null));
        Assert.Equal("A-12-5-X-RED", Sku.Create("A/12.5_X", "Red", null));
        Assert.Equal("B-2081-BLK-42-2", Sku.WithSuffix("B-2081-BLK-42", 2));
        Assert.Equal("B-2081-BLK-42", Sku.WithSuffix("B-2081-BLK-42", 1));
        Assert.True(Sku.Create(new string('9', 30), "LONGCOLOUR", "LONGSIZE").Length <= Sku.MaxLength - 4);
        Assert.Throws<DomainException>(() => Sku.Create("--", null, null));
    }

    [Fact]
    public void Variants_are_keyed_by_colour_and_size_including_none()
    {
        var product = Guid.CreateVersion7();
        var colour = Guid.CreateVersion7();
        var size = Guid.CreateVersion7();
        Assert.Equal(ProductVariant.KeyFor(colour, size), new ProductVariant(product, colour, size, "x-1", 10m).VariantKey);
        Assert.Equal("-|-", ProductVariant.KeyFor(null, null));
        Assert.NotEqual(ProductVariant.KeyFor(colour, null), ProductVariant.KeyFor(null, colour));
        Assert.Equal("X-1", new ProductVariant(product, null, null, "x-1", 10m).Sku);
    }

    [Theory]
    [InlineData("4006381333931", BarcodeKind.Ean13, true)]
    [InlineData("4006381333932", BarcodeKind.Ean13, false)]
    [InlineData("96385074", BarcodeKind.Ean8, true)]
    [InlineData("036000291452", BarcodeKind.UpcA, true)]
    [InlineData("036000291453", BarcodeKind.UpcA, false)]
    [InlineData("B-2081-BLK-42", BarcodeKind.Code128, true)]
    [InlineData("12345", BarcodeKind.Ean13, false)]
    [InlineData("", BarcodeKind.Code128, false)]
    public void Barcodes_are_checked_by_kind(string value, BarcodeKind kind, bool valid)
    {
        Assert.Equal(valid, Barcodes.Check(value, kind) is null);
        if (!valid)
        {
            Assert.Throws<DomainException>(() => new ProductBarcode(Guid.CreateVersion7(), value, kind, isPrimary: true));
        }
    }
}

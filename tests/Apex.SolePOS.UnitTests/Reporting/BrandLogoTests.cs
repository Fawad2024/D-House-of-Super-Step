using System.Security.Cryptography;
using Apex.SolePOS.Reporting.Branding;

namespace Apex.SolePOS.UnitTests.Reporting;

public sealed class BrandLogoTests
{
    [Fact]
    public void Embedded_logo_is_byte_for_byte_the_official_file()
    {
        var original = File.ReadAllBytes(RepositoryFiles.Path("Assets", "Branding", "d-house-of-super-steps-logo.jpg"));
        using var stream = BrandLogo.OpenRead();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        Assert.Equal(SHA256.HashData(original), SHA256.HashData(copy.ToArray()));
    }

    [Fact]
    public void Pixel_size_is_read_from_the_jpeg()
    {
        Assert.Equal(new LogoSize(2532, 2580), BrandLogo.PixelSize);
    }

    [Theory]
    [InlineData(72, 1000)]   // 80 mm receipt: limited by width (in points)
    [InlineData(1000, 60)]   // A4 header: limited by height
    [InlineData(300, 300)]
    public void Fit_within_keeps_the_aspect_ratio_and_stays_inside_the_box(double maxWidth, double maxHeight)
    {
        var size = BrandLogo.FitWithin(maxWidth, maxHeight);
        Assert.True(size.Width <= maxWidth + 1e-9 && size.Height <= maxHeight + 1e-9);
        Assert.True(Math.Abs(size.Width - maxWidth) < 1e-9 || Math.Abs(size.Height - maxHeight) < 1e-9);
        Assert.Equal(2532.0 / 2580.0, size.Width / size.Height, 9);
    }

    [Fact]
    public void Fit_within_rejects_an_empty_box()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BrandLogo.FitWithin(0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => BrandLogo.FitWithin(100, -1));
    }
}

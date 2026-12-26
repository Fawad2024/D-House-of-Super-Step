using System.Windows.Media;
using System.Windows.Media.Imaging;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// The logo shown on the sign-in screen, the menu and the dashboard: the owner's own logo when one was chosen in setup
/// or Settings, otherwise the brand's official logo ("LogoImage", from the brand pack). Pages bind to it with
/// <c>{DynamicResource BusinessLogoImage}</c> so a change appears at once. Images are only scaled (Stretch="Uniform"); a
/// transparent logo is put on white or black, whichever shows it, because shops' logos have any colour.
/// </summary>
public static class LogoResources
{
    public const string OfficialLogoKey = "LogoImage";
    public const string BusinessLogoKey = "BusinessLogoImage";

    /// <summary>Shows <paramref name="imageData"/> as the business logo, or the official logo when it is null or unreadable.</summary>
    public static void Apply(byte[]? imageData)
    {
        var resources = System.Windows.Application.Current.Resources;
        resources[BusinessLogoKey] = (imageData is null ? null : TryLoad(imageData)) ?? resources[OfficialLogoKey];
    }

    /// <summary>Decodes a PNG or JPEG for display (at most 480 px wide), or null when the bytes are not a readable image.</summary>
    public static ImageSource? TryLoad(byte[] imageData)
    {
        ArgumentNullException.ThrowIfNull(imageData);
        try
        {
            using var stream = new MemoryStream(imageData, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            if (image.PixelWidth > 480)
            {
                stream.Position = 0;
                image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 480;
                image.StreamSource = stream;
                image.EndInit();
            }

            image.Freeze();
            return OnReadableBackground(image);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or IOException or FileFormatException)
        {
            Log.Warning(ex, "The business logo image could not be read; the official logo is shown instead");
            return null;
        }
    }

    /// <summary>
    /// A dark transparent logo cannot be seen on the black logo panel and a white one not on paper. Such a picture gets a
    /// white or black background; its own colours, size and the stored file stay as they are.
    /// </summary>
    private static BitmapSource OnReadableBackground(BitmapSource image)
    {
        var source = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);

        long alpha = 0, light = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            alpha += a;
            light += a * ((pixels[i] * 29) + (pixels[i + 1] * 150) + (pixels[i + 2] * 77)) / 256;
        }

        if (alpha == 0 || alpha == pixels.Length / 4 * 255L)
        {
            return image; // nothing transparent (or nothing to see)
        }

        var background = light / alpha > 170 ? 0 : 255;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            for (var c = 0; c < 3; c++)
            {
                pixels[i + c] = (byte)(((pixels[i + c] * a) + (background * (255 - a)) + 127) / 255);
            }

            pixels[i + 3] = 255;
        }

        var result = BitmapSource.Create(source.PixelWidth, source.PixelHeight, image.DpiX, image.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }
}

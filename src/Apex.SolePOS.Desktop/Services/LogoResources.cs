using System.Windows.Media;
using System.Windows.Media.Imaging;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// The logo shown on the sign-in screen, the menu and the dashboard: the owner's own logo when one was chosen in setup
/// or Settings, otherwise the brand's official logo ("LogoImage", from the brand pack). Pages bind to it with
/// <c>{DynamicResource BusinessLogoImage}</c> so a change appears at once. Images are only scaled (Stretch="Uniform").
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
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or IOException or FileFormatException)
        {
            Log.Warning(ex, "The business logo image could not be read; the official logo is shown instead");
            return null;
        }
    }
}

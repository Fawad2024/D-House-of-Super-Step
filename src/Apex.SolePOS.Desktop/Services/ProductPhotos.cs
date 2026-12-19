using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Catalog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Prepares product photos before they are stored: a picture of at most 1600 pixels (JPEG, under 1 MB) and a small
/// thumbnail for lists, so that lists never load full photos and the database stays small on 4 GB computers.
/// </summary>
public static class ProductPhotos
{
    public const int PhotoMaxPixels = 1600;
    public const int ThumbnailPixels = 160;
    private const long MaxFileBytes = 25L * 1024 * 1024;

    public static PhotoInput Prepare(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new AppValidationException("The photo file could not be found.");
        }

        if (info.Length > MaxFileBytes)
        {
            throw new AppValidationException("The photo file is larger than 25 MB. Choose a smaller picture.");
        }

        BitmapSource photo;
        BitmapSource thumbnail;
        try
        {
            photo = Load(path, PhotoMaxPixels);
            thumbnail = Load(path, ThumbnailPixels);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException or ArgumentException or InvalidOperationException)
        {
            throw new AppValidationException("The file is not a picture that can be opened. Choose a PNG or JPEG photo.");
        }

        var photoBytes = Jpeg(photo, 88);
        for (var quality = 80; photoBytes.Length > ProductImage.MaxBytes && quality >= 40; quality -= 10)
        {
            photoBytes = Jpeg(photo, quality);
        }

        if (photoBytes.Length > ProductImage.MaxBytes)
        {
            throw new AppValidationException("The photo is too detailed to store. Choose a smaller picture.");
        }

        return new PhotoInput(photoBytes, Jpeg(thumbnail, 80));
    }

    /// <summary>A picture from stored bytes, decoded at the given width (frozen so lists can share it).</summary>
    public static ImageSource? ToImage(byte[]? bytes, int decodeWidth = 0)
    {
        if (bytes is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0)
            {
                image.DecodePixelWidth = decodeWidth;
            }

            image.StreamSource = new MemoryStream(bytes, writable: false);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private static BitmapSource Load(string path, int maxPixels)
    {
        // Read the size first so the picture is decoded only at the size needed (low memory).
        int width;
        int height;
        using (var stream = File.OpenRead(path))
        {
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            width = frame.PixelWidth;
            height = frame.PixelHeight;
        }

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (Math.Max(width, height) > maxPixels)
        {
            if (width >= height)
            {
                image.DecodePixelWidth = maxPixels;
            }
            else
            {
                image.DecodePixelHeight = maxPixels;
            }
        }

        image.UriSource = new Uri(path, UriKind.Absolute);
        image.EndInit();
        image.Freeze();

        // JPEG has no transparency: put transparent PNGs on white.
        if (image.Format == PixelFormats.Bgr24 || image.Format == PixelFormats.Bgr32)
        {
            return image;
        }

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new System.Windows.Rect(0, 0, image.PixelWidth, image.PixelHeight));
            context.DrawImage(image, new System.Windows.Rect(0, 0, image.PixelWidth, image.PixelHeight));
        }

        var flattened = new RenderTargetBitmap(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        flattened.Render(visual);
        flattened.Freeze();
        return flattened;
    }

    private static byte[] Jpeg(BitmapSource source, int quality)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}

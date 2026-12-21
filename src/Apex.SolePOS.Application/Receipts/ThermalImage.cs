namespace Apex.SolePOS.Application.Receipts;

/// <summary>
/// Turns a picture into the black dots a thermal printer can print. It works on a copy of the pixels: the official
/// logo file is never changed. Error diffusion (Floyd–Steinberg) keeps the shading of the logo as a dot pattern; very
/// light pixels stay white so the paper does not turn grey.
/// </summary>
public static class ThermalImage
{
    /// <summary>The grey level (0 black … 255 white) of a colour pixel, with the eye's weights (ITU-R BT.601).</summary>
    public static byte Grey(byte red, byte green, byte blue, byte alpha = 255)
    {
        var grey = ((299 * red) + (587 * green) + (114 * blue) + 500) / 1000;

        // Transparent parts are paper.
        return (byte)(((grey * alpha) + (255 * (255 - alpha)) + 127) / 255);
    }

    /// <summary>
    /// Grey levels from 32-bit BGRA pixels (the order Windows bitmaps use), row by row.
    /// </summary>
    public static byte[] GreyFromBgra(ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        Validate(width, height);
        if (stride < width * 4 || pixels.Length < (stride * (height - 1)) + (width * 4))
        {
            throw new ArgumentException("The picture is smaller than its size says.", nameof(pixels));
        }

        var grey = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * stride) + (x * 4);
                grey[(y * width) + x] = Grey(pixels[at + 2], pixels[at + 1], pixels[at], pixels[at + 3]);
            }
        }

        return grey;
    }

    /// <summary>
    /// The dots to print: true = black. <paramref name="whiteAbove"/> keeps near-white pixels (e.g. a cream panel)
    /// white instead of a light speckle.
    /// </summary>
    public static bool[] Dither(ReadOnlySpan<byte> grey, int width, int height, byte whiteAbove = 235)
    {
        Validate(width, height);
        if (grey.Length != width * height)
        {
            throw new ArgumentException("The picture is smaller than its size says.", nameof(grey));
        }

        var levels = new int[grey.Length];
        for (var i = 0; i < grey.Length; i++)
        {
            levels[i] = grey[i] >= whiteAbove ? 255 : grey[i];
        }

        var black = new bool[grey.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * width) + x;
                var old = Math.Clamp(levels[at], 0, 255);
                var dot = old < 128;
                black[at] = dot;
                var error = old - (dot ? 0 : 255);
                Spread(levels, width, height, x + 1, y, error * 7 / 16);
                Spread(levels, width, height, x - 1, y + 1, error * 3 / 16);
                Spread(levels, width, height, x, y + 1, error * 5 / 16);
                Spread(levels, width, height, x + 1, y + 1, error / 16);
            }
        }

        return black;
    }

    private static void Spread(int[] levels, int width, int height, int x, int y, int error)
    {
        if (x >= 0 && x < width && y < height)
        {
            levels[(y * width) + x] += error;
        }
    }

    private static void Validate(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "The picture has no size.");
        }
    }
}

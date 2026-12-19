namespace Apex.SolePOS.Reporting.Branding;

/// <summary>A width and height in any unit (pixels, points or millimetres).</summary>
public readonly record struct LogoSize(double Width, double Height);

/// <summary>
/// The official business logo for every printed or rendered output (receipts, A4 invoices, reports, customer
/// display). The logo is supplied unchanged; renderers may only scale it uniformly with <see cref="FitWithin"/>:
/// never crop, stretch or recolour it.
/// </summary>
public static class BrandLogo
{
    private const string ResourceName = "Apex.SolePOS.Reporting.Branding.Logo.jpg";
    private static readonly Lazy<LogoSize> CachedPixelSize = new(ReadPixelSize);

    /// <summary>Opens the original JPEG bytes. The caller disposes the stream.</summary>
    public static Stream OpenRead() =>
        typeof(BrandLogo).Assembly.GetManifestResourceStream(ResourceName)
        ?? throw new InvalidOperationException("The logo resource is missing from the Reporting assembly.");

    /// <summary>Size of the original image in pixels.</summary>
    public static LogoSize PixelSize => CachedPixelSize.Value;

    /// <summary>
    /// The largest size that fits inside the given box while keeping the logo's exact aspect ratio
    /// (for example the printable width of an 80 mm receipt, or the header area of an A4 invoice).
    /// </summary>
    public static LogoSize FitWithin(double maxWidth, double maxHeight)
    {
        if (maxWidth <= 0 || maxHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWidth), "The box must have a positive width and height.");
        }

        var original = PixelSize;
        var scale = Math.Min(maxWidth / original.Width, maxHeight / original.Height);
        return new LogoSize(original.Width * scale, original.Height * scale);
    }

    private static LogoSize ReadPixelSize()
    {
        using var stream = OpenRead();
        return JpegHeader.ReadSize(stream);
    }
}

/// <summary>Reads the pixel dimensions from a JPEG's start-of-frame segment (no image library needed).</summary>
internal static class JpegHeader
{
    public static LogoSize ReadSize(Stream stream)
    {
        using var reader = new BinaryReader(stream);
        if (reader.ReadByte() != 0xFF || reader.ReadByte() != 0xD8)
        {
            throw new InvalidDataException("Not a JPEG image.");
        }

        while (stream.Position < stream.Length)
        {
            if (reader.ReadByte() != 0xFF)
            {
                continue;
            }

            var marker = reader.ReadByte();
            while (marker == 0xFF)
            {
                marker = reader.ReadByte();
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue; // markers without a length field
            }

            var length = (reader.ReadByte() << 8) | reader.ReadByte();
            var isStartOfFrame = marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
            if (isStartOfFrame)
            {
                reader.ReadByte(); // sample precision
                var height = (reader.ReadByte() << 8) | reader.ReadByte();
                var width = (reader.ReadByte() << 8) | reader.ReadByte();
                return new LogoSize(width, height);
            }

            stream.Seek(length - 2, SeekOrigin.Current);
        }

        throw new InvalidDataException("The JPEG image has no frame header.");
    }
}

using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Settings;

/// <summary>
/// A logo the owner chose to use instead of the official logo (at most one per organization; its id is the
/// organization's id). It is stored in the database so
/// that backups include it. The image is kept exactly as supplied; the application only scales it.
/// </summary>
public sealed class BusinessLogo : AuditableEntity
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";

    private BusinessLogo()
    {
        ContentType = Png;
        Data = [];
    }

    public BusinessLogo(Guid organizationId, byte[] data)
    {
        Id = Check.Id(organizationId, "organization");
        ContentType = Png;
        Data = [];
        Replace(data);
    }

    public string ContentType { get; private set; }
    public byte[] Data { get; private set; }

    public void Replace(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ContentType = DetectContentType(data) ?? throw new DomainException("The logo must be a PNG or JPEG image.");
        if (data.Length > MaxBytes)
        {
            throw new DomainException("The logo image is larger than 2 MB. Choose a smaller image.");
        }

        Data = data.ToArray();
    }

    /// <summary>Recognises PNG and JPEG files by their first bytes (the file name is not trusted).</summary>
    public static string? DetectContentType(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            return Png;
        }

        return data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF ? Jpeg : null;
    }
}

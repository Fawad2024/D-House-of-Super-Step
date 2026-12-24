using System.Security.Cryptography;

namespace Apex.SolePOS.Application.Licensing;

/// <summary>The result of reading a licence file: the document, or why it cannot be used.</summary>
public sealed record LicenseVerification(LicenseDocument? Document, string? Problem)
{
    public bool IsValid => Document is not null;

    public static LicenseVerification Refused(string problem) => new(null, problem);
}

/// <summary>
/// Checks licence files with Apex Integrated Services' public keys. The program holds only public keys, which can
/// check a signature but cannot make one; the private key stays with the developer's licence generator.
/// </summary>
public sealed class LicenseVerifier
{
    public const string TamperedMessage = "This licence file has been changed or was not issued by Apex Integrated Services. Ask for a new licence file.";

    private readonly IReadOnlyDictionary<string, string> _publicKeys;

    /// <param name="publicKeys">Key ID → public key (PEM, ECDSA P-256).</param>
    public LicenseVerifier(IReadOnlyDictionary<string, string> publicKeys)
    {
        ArgumentNullException.ThrowIfNull(publicKeys);
        _publicKeys = publicKeys;
    }

    /// <summary>The verifier with the public keys built into the program.</summary>
    public static LicenseVerifier Production { get; } = new(LicensePublicKeys.All);

    public LicenseVerification Verify(string text)
    {
        if (LicenseFile.TryParse(text) is not { } file)
        {
            return LicenseVerification.Refused("This is not a licence file. Choose the .apexlic file you received from Apex Integrated Services.");
        }

        if (file.Format != LicenseDocument.CurrentFormat)
        {
            return LicenseVerification.Refused("This licence file is for a newer version of the program. Update the program first.");
        }

        if (!_publicKeys.TryGetValue(file.KeyId, out var publicKey))
        {
            return LicenseVerification.Refused(TamperedMessage);
        }

        byte[] payload;
        byte[] signature;
        try
        {
            payload = Convert.FromBase64String(file.Payload);
            signature = Convert.FromBase64String(file.Signature);
        }
        catch (FormatException)
        {
            return LicenseVerification.Refused(TamperedMessage);
        }

        using (var key = ECDsa.Create())
        {
            key.ImportFromPem(publicKey);
            if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256))
            {
                return LicenseVerification.Refused(TamperedMessage);
            }
        }

        LicenseDocument? document;
        try
        {
            document = LicenseDocument.FromPayload(payload);
        }
        catch (System.Text.Json.JsonException)
        {
            return LicenseVerification.Refused("This licence file is for a newer version of the program. Update the program first.");
        }

        if (document is null)
        {
            return LicenseVerification.Refused(TamperedMessage);
        }

        var problems = document.Problems();
        return problems.Count == 0 ? new LicenseVerification(document, null) : LicenseVerification.Refused("This licence cannot be used: " + problems[0]);
    }
}

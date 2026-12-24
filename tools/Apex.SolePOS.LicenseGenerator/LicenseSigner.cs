using System.Security.Cryptography;
using Apex.SolePOS.Application.Licensing;

namespace Apex.SolePOS.LicenseGenerator;

/// <summary>
/// Signs licences with Apex Integrated Services' private key (ECDSA P-256, SHA-256). This code exists only in the
/// developer's generator; the POS program can only verify.
/// </summary>
public static class LicenseSigner
{
    public static LicenseFile Sign(LicenseDocument document, string keyId, ECDsa privateKey)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentNullException.ThrowIfNull(privateKey);
        var problems = document.Problems();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException("The licence is not valid: " + string.Join(" ", problems));
        }

        var payload = document.ToPayload();
        var signature = privateKey.SignData(payload, HashAlgorithmName.SHA256);
        return new LicenseFile(LicenseDocument.CurrentFormat, keyId, Convert.ToBase64String(payload), Convert.ToBase64String(signature));
    }

    /// <summary>A new key pair: the private key (PKCS#8 PEM, kept by the developer) and its public key (PEM, built into the program).</summary>
    public static (string PrivatePem, string PublicPem) NewKeyPair()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportPkcs8PrivateKeyPem(), key.ExportSubjectPublicKeyInfoPem());
    }

    public static ECDsa LoadPrivateKey(string pem)
    {
        var key = ECDsa.Create();
        key.ImportFromPem(pem);
        return key;
    }

    public static string NewLicenseId(DateOnly issuedOn) =>
        $"APX-{issuedOn:yyyy}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}";
}

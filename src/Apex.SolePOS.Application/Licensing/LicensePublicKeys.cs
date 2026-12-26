namespace Apex.SolePOS.Application.Licensing;

/// <summary>
/// The public keys of Apex Integrated Services that licence files are checked with (ECDSA P-256), by key ID. A public
/// key can only check a signature, never make one. The matching private keys are kept offline by the developer and
/// used only by the licence generator (tools/Apex.SolePOS.LicenseGenerator); they are never in this repository or in
/// the program. To change keys, add the new public key here under a new ID and keep the old one while its licences
/// are in use.
/// </summary>
public static class LicensePublicKeys
{
    public const string Apex2026Id = "apex-2026-2";

    private const string Apex2026 = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAELRcO4/dP7ASJi7uoZuyaRrDeGILG
        mn70PIADQke99BnC07CcKhCWxPVJX0k83aGWPqUFpntgJ3ijhpOwzXhjbw==
        -----END PUBLIC KEY-----
        """;

    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Apex2026Id] = Apex2026,
    };
}

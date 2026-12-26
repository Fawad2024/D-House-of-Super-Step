using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Licensing;
using Apex.SolePOS.Domain.SystemData;
using Apex.SolePOS.LicenseGenerator;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>A key pair made for the tests only (never the developer's key).</summary>
internal sealed class TestSigningKey : IDisposable
{
    public const string KeyId = "test-key";

    public TestSigningKey()
    {
        Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Verifier = new LicenseVerifier(new Dictionary<string, string> { [KeyId] = Key.ExportSubjectPublicKeyInfoPem() });
    }

    public ECDsa Key { get; }
    public LicenseVerifier Verifier { get; }

    public string Sign(LicenseDocument document) => LicenseSigner.Sign(document, KeyId, Key).ToText();

    public static LicenseDocument Annual(Guid installation, DateOnly from, int months = 12, int grace = 30, int terminals = 1,
        LicenseScope scope = LicenseScope.SinglePc, params string[] features) =>
        new(LicenseDocument.CurrentFormat, "APX-TEST-0001", "Test Footwear", installation, LicenseType.Annual, scope, from, from,
            from.AddMonths(months).AddDays(-1), grace, terminals, 1, features, null, "Apex Integrated Services (Pvt.) Ltd.");

    public void Dispose() => Key.Dispose();
}

public sealed class LicensingTests
{
    private static readonly Guid Installation = Guid.Parse("0194a3b2-0000-7000-8000-000000000001");
    private static readonly DateOnly IssuedOn = new(2026, 1, 1);

    [Fact]
    public void A_signed_licence_verifies_and_reads_back_exactly()
    {
        using var key = new TestSigningKey();
        var document = TestSigningKey.Annual(Installation, IssuedOn, features: []);

        var result = key.Verifier.Verify(key.Sign(document));

        Assert.True(result.IsValid, result.Problem);
        Assert.Equal(document.LicenseId, result.Document!.LicenseId);
        Assert.Equal(document.ExpiresOn, result.Document.ExpiresOn);
        Assert.Equal(Installation, result.Document.InstallationId);
    }

    [Fact]
    public void A_changed_payload_is_refused_as_tampered()
    {
        using var key = new TestSigningKey();
        var file = JsonNode.Parse(key.Sign(TestSigningKey.Annual(Installation, IssuedOn)))!.AsObject();
        // Someone extends the expiry date by editing the payload.
        var payload = Encoding.UTF8.GetString(Convert.FromBase64String((string)file["payload"]!));
        file["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.Replace("2026-12-31", "2099-12-31", StringComparison.Ordinal)));
        Assert.Contains("2099", Encoding.UTF8.GetString(Convert.FromBase64String((string)file["payload"]!)), StringComparison.Ordinal);

        var result = key.Verifier.Verify(file.ToJsonString());

        Assert.False(result.IsValid);
        Assert.Equal(LicenseVerifier.TamperedMessage, result.Problem);
    }

    [Fact]
    public void A_changed_signature_or_unknown_key_is_refused()
    {
        using var key = new TestSigningKey();
        var file = LicenseFile.TryParse(key.Sign(TestSigningKey.Annual(Installation, IssuedOn)))!;
        var signature = Convert.FromBase64String(file.Signature);
        signature[5] ^= 0x01;

        Assert.Equal(LicenseVerifier.TamperedMessage, key.Verifier.Verify((file with { Signature = Convert.ToBase64String(signature) }).ToText()).Problem);
        Assert.Equal(LicenseVerifier.TamperedMessage, key.Verifier.Verify((file with { KeyId = "someone-else" }).ToText()).Problem);

        // Signed by another key that claims to be ours.
        using var forger = new TestSigningKey();
        Assert.Equal(LicenseVerifier.TamperedMessage, key.Verifier.Verify(forger.Sign(TestSigningKey.Annual(Installation, IssuedOn))).Problem);

        // The built-in production key does not accept a test-signed file.
        Assert.False(LicenseVerifier.Production.Verify(key.Sign(TestSigningKey.Annual(Installation, IssuedOn))).IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a licence")]
    [InlineData("{\"format\":1}")]
    [InlineData("{\"format\":1,\"keyId\":\"test-key\",\"payload\":\"%%%\",\"signature\":\"AA==\"}")]
    public void Garbage_is_refused_without_an_exception(string text)
    {
        using var key = new TestSigningKey();
        Assert.False(key.Verifier.Verify(text).IsValid);
    }

    [Fact]
    public void The_generator_refuses_to_sign_an_inconsistent_licence()
    {
        using var key = new TestSigningKey();
        var perpetualWithExpiry = TestSigningKey.Annual(Installation, IssuedOn) with { Type = LicenseType.Perpetual };
        var singlePcWithThreeTills = TestSigningKey.Annual(Installation, IssuedOn, terminals: 3);
        var longTrial = TestSigningKey.Annual(Installation, IssuedOn) with { Type = LicenseType.Trial };
        var unknownFeature = TestSigningKey.Annual(Installation, IssuedOn, features: "free-money");

        foreach (var bad in new[] { perpetualWithExpiry, singlePcWithThreeTills, longTrial, unknownFeature })
        {
            Assert.Throws<InvalidOperationException>(() => key.Sign(bad));
        }
    }

    [Fact]
    public void Valid_expiring_grace_and_expired_states_follow_the_dates()
    {
        var license = TestSigningKey.Annual(Installation, IssuedOn, grace: 30);   // ends 31-Dec-2026, grace to 30-Jan-2027
        var setUp = IssuedOn;

        var active = LicenseEvaluator.Evaluate(license, null, Installation, new DateOnly(2026, 6, 1), setUp);
        Assert.Equal(LicenseState.Active, active.State);
        Assert.False(active.NeedsAttention);

        var soon = LicenseEvaluator.Evaluate(license, null, Installation, new DateOnly(2026, 12, 20), setUp);
        Assert.Equal(LicenseState.ExpiringSoon, soon.State);
        Assert.False(soon.IsReadOnly);

        var lastDay = LicenseEvaluator.Evaluate(license, null, Installation, new DateOnly(2026, 12, 31), setUp);
        Assert.Equal(LicenseState.ExpiringSoon, lastDay.State);

        var grace = LicenseEvaluator.Evaluate(license, null, Installation, new DateOnly(2027, 1, 30), setUp);
        Assert.Equal(LicenseState.GracePeriod, grace.State);
        Assert.False(grace.IsReadOnly);
        Assert.Equal(new DateOnly(2027, 1, 30), LicenseEvaluator.LastWritableDay(grace));

        var expired = LicenseEvaluator.Evaluate(license, null, Installation, new DateOnly(2027, 1, 31), setUp);
        Assert.Equal(LicenseState.Expired, expired.State);
        Assert.True(expired.IsReadOnly);
        Assert.Contains("viewed, printed, exported and backed up", expired.Message, StringComparison.Ordinal);

        // While valid, the read-only day is already known (end of grace), so no timer is needed.
        Assert.Equal(new DateOnly(2027, 1, 30), LicenseEvaluator.LastWritableDay(active));
    }

    [Fact]
    public void A_perpetual_licence_never_ends()
    {
        var perpetual = TestSigningKey.Annual(Installation, IssuedOn) with { Type = LicenseType.Perpetual, ExpiresOn = null, GraceDays = 0 };
        Assert.Empty(perpetual.Problems());
        var status = LicenseEvaluator.Evaluate(perpetual, null, Installation, new DateOnly(2040, 1, 1), IssuedOn);
        Assert.Equal(LicenseState.Active, status.State);
        Assert.Null(LicenseEvaluator.LastWritableDay(status));
    }

    [Fact]
    public void A_licence_for_another_installation_or_a_bad_file_is_not_valid()
    {
        var license = TestSigningKey.Annual(Installation, IssuedOn);
        Assert.Equal(LicenseState.Invalid, LicenseEvaluator.Evaluate(license, null, Guid.CreateVersion7(), new DateOnly(2026, 6, 1), IssuedOn).State);
        var tampered = LicenseEvaluator.Evaluate(null, LicenseVerifier.TamperedMessage, Installation, new DateOnly(2026, 6, 1), IssuedOn);
        Assert.Equal(LicenseState.Invalid, tampered.State);
        Assert.True(tampered.IsReadOnly);
        Assert.Equal(DateOnly.MinValue, LicenseEvaluator.LastWritableDay(tampered));
    }

    [Fact]
    public void Without_a_licence_the_evaluation_runs_for_fourteen_days()
    {
        var setUp = new DateOnly(2026, 12, 1);
        var first = LicenseEvaluator.Evaluate(null, null, Installation, setUp, setUp);
        Assert.Equal(LicenseState.Evaluation, first.State);
        Assert.Equal(LicenseEvaluator.EvaluationDays, first.DaysLeft);
        Assert.Equal(new DateOnly(2026, 12, 14), LicenseEvaluator.LastWritableDay(first));
        Assert.Equal(LicenseState.Evaluation, LicenseEvaluator.Evaluate(null, null, Installation, new DateOnly(2026, 12, 14), setUp).State);
        Assert.Equal(LicenseState.EvaluationEnded, LicenseEvaluator.Evaluate(null, null, Installation, new DateOnly(2026, 12, 15), setUp).State);
    }

    [Fact]
    public void An_authorised_perpetual_deployment_needs_no_licence()
    {
        var status = LicenseStatus.NotRequired("Authorised.");
        Assert.False(status.IsReadOnly);
        Assert.False(status.NeedsAttention);
        Assert.Null(LicenseEvaluator.LastWritableDay(status));
    }

    [Fact]
    public void The_activation_request_holds_only_what_it_shows_and_reads_back()
    {
        var request = ActivationRequest.For(Installation, "Test Footwear", "TILL-1", new DateOnly(2026, 12, 22));
        var code = request.ToCode();
        Assert.StartsWith(ActivationRequest.Prefix, code, StringComparison.Ordinal);
        Assert.Equal(request, ActivationRequest.TryParse(code));
        Assert.Null(ActivationRequest.TryParse("APEXREQ1-!!"));

        var json = JsonDocument.Parse(Convert.FromBase64String(PadBase64(code[ActivationRequest.Prefix.Length..])));
        Assert.Equal(["installationId", "shop", "computer", "engine", "version", "date"], json.RootElement.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void The_program_holds_only_public_keys()
    {
        Assert.NotEmpty(LicensePublicKeys.All);
        foreach (var (_, pem) in LicensePublicKeys.All)
        {
            Assert.Contains("BEGIN PUBLIC KEY", pem, StringComparison.Ordinal);
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            Assert.Throws<CryptographicException>(() => key.ExportECPrivateKey());
        }

        // No private key anywhere in the repository (source, docs, scripts).
        var root = RepositoryFiles.Path();
        var offenders = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}.build-cache{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && Path.GetExtension(f) is ".cs" or ".pem" or ".json" or ".md" or ".ps1" or ".txt" or ".key" or ".xml" or ".props")
            .Where(f => File.ReadAllText(f).Contains("PRIVATE " + "KEY-----", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Licence_files_and_keys_are_ignored_by_git()
    {
        var ignore = File.ReadAllLines(RepositoryFiles.Path(".gitignore"));
        Assert.Contains("*.private.pem", ignore);
        Assert.Contains("*.apexlic", ignore);
        Assert.Contains("issued-licences.csv", ignore);
    }

    [Fact]
    public void Every_brand_pack_is_complete_and_the_engine_names_no_customer()
    {
        var packs = Directory.GetDirectories(RepositoryFiles.Path("Brands"));
        Assert.NotEmpty(packs);
        var customerWords = new List<string>();
        foreach (var pack in packs)
        {
            Assert.True(File.Exists(Path.Combine(pack, "Brand.props")), pack);
            using var stream = File.OpenRead(Path.Combine(pack, "brand.json"));
            var brand = BrandInfo.Parse(stream);
            Assert.Equal(Path.GetFileName(pack), brand.Id);
            customerWords.Add(brand.BusinessName);
            customerWords.Add(brand.BusinessAddress);
        }

        var src = RepositoryFiles.Path("src");
        var mentions = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".cs" or ".xaml" or ".json" or ".csproj"
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => customerWords.Where(w => w.Length > 0).Any(w => File.ReadAllText(f).Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Select(f => Path.GetRelativePath(src, f))
            .ToList();
        Assert.Empty(mentions);
    }

    [Fact]
    public void The_built_in_brand_is_the_default_pack_and_its_licensing_is_explained()
    {
        var brand = BrandInfo.Current;
        using var stream = File.OpenRead(RepositoryFiles.Path("Brands", brand.Id, "brand.json"));
        Assert.Equal(BrandInfo.Parse(stream), brand);
        Assert.True(brand.Licensing.Required || !string.IsNullOrWhiteSpace(brand.Licensing.Reason));
    }

    [Fact]
    public void The_general_edition_names_no_shop_and_is_the_default()
    {
        var brand = BrandInfo.Current;
        Assert.Equal(("apex-solepos", "Apex SolePOS", "", "", "INV-"), (brand.Id, brand.ApplicationName, brand.BusinessName, brand.BusinessAddress, brand.InvoicePrefix));
        Assert.Equal("Apex SolePOS", brand.ShopName); // only until the shop enters its own name
        Assert.True(brand.Licensing.Required);

        using var stream = File.OpenRead(RepositoryFiles.Path("Brands", "d-house-of-super-steps", "brand.json"));
        var shop = BrandInfo.Parse(stream);
        Assert.Equal(shop.BusinessName, shop.ShopName);
        Assert.NotEqual(shop.Installer.AppId, brand.Installer.AppId);
        Assert.NotEqual(shop.Updates!.ManifestUrl, brand.Updates!.ManifestUrl);
    }

    [Fact]
    public void A_brand_without_a_reason_for_no_licensing_is_refused()
    {
        const string json = """
            {"id":"x","applicationName":"X POS","businessName":"X","businessAddress":"Y","logoDescription":"X logo",
             "installer":{"appId":"{D8DAB31B-AAD9-4095-BEFF-AAD58A834DFB}","fileName":"X-Setup","images":"img"},
             "licensing":{"required":false}}
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        Assert.ThrowsAny<Exception>(() => BrandInfo.Parse(stream));
    }

    private static string PadBase64(string url)
    {
        var text = url.Replace('-', '+').Replace('_', '/');
        return text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
    }
}

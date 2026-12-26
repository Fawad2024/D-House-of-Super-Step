using System.Net;
using System.Security.Cryptography;
using System.Text;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Licensing;
using Apex.SolePOS.Application.Remote;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Infrastructure.Updates;
using Apex.SolePOS.LicenseGenerator;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>Signed update files: only what the developer signed is believed, and nothing is run outside the update manager.</summary>
public sealed class UpdateTests : IDisposable
{
    private const string KeyId = "test-updates";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose() => _key.Dispose();

    private UpdateVerifier Verifier => new(new Dictionary<string, string> { [KeyId] = _key.ExportSubjectPublicKeyInfoPem() });

    private static UpdateManifest Manifest() => new(UpdateManifest.CurrentFormat, UpdateManifest.UpdateKind, ProductInfo.EngineName, "shop", "1.1.0",
        new DateOnly(2026, 12, 24), "1.0.0", "Setup-1.1.0.exe", "https://updates.example.com/Setup-1.1.0.exe", 100, new string('a', 64),
        ["20260101000000_A"], ["Faster search"], "Apex");

    /// <summary>Signs whatever it is given, also what the real tool refuses.</summary>
    private string SignRaw(byte[] payload, ECDsa? key = null, string keyId = KeyId) =>
        new SignedUpdate(1, keyId, Convert.ToBase64String(payload), Convert.ToBase64String((key ?? _key).SignData(payload, HashAlgorithmName.SHA256))).ToText();

    [Fact]
    public void A_signed_update_is_read_back_exactly()
    {
        var result = Verifier.Verify(UpdateSigner.Sign(Manifest(), KeyId, _key).ToText());
        Assert.Null(result.Problem);
        Assert.Equal(Manifest().ToPayload(), result.Manifest!.ToPayload());
    }

    [Fact]
    public void Changed_unsigned_or_foreign_files_are_refused()
    {
        var signed = UpdateSigner.Sign(Manifest(), KeyId, _key);
        var changed = signed with { Payload = Convert.ToBase64String((Manifest() with { PackageSha256 = new string('b', 64) }).ToPayload()) };
        Assert.Equal(UpdateVerifier.TamperedMessage, Verifier.Verify(changed.ToText()).Problem);
        Assert.Equal(UpdateVerifier.TamperedMessage, Verifier.Verify((signed with { Signature = Convert.ToBase64String(new byte[64]) }).ToText()).Problem);
        Assert.Equal(UpdateVerifier.TamperedMessage, Verifier.Verify((signed with { Signature = "not base64!" }).ToText()).Problem);
        Assert.Equal(UpdateVerifier.TamperedMessage, Verifier.Verify((signed with { KeyId = "someone-else" }).ToText()).Problem);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(UpdateVerifier.TamperedMessage, Verifier.Verify(SignRaw(Manifest().ToPayload(), other)).Problem);
        Assert.All(new[] { null, "", "hello", "{}", "{\"format\":1}", new string('x', SignedUpdate.MaxLength + 1) }, t => Assert.Null(Verifier.Verify(t).Manifest));
    }

    [Fact]
    public void Even_a_correctly_signed_file_must_follow_the_rules()
    {
        UpdateManifest[] bad =
        [
            Manifest() with { Kind = "licence" }, Manifest() with { Engine = "Other" }, Manifest() with { Version = "1.1" }, Manifest() with { Version = "1.1.0 " },
            Manifest() with { PackageFile = @"..\evil.exe" }, Manifest() with { PackageFile = "C:evil.exe" }, Manifest() with { PackageFile = "setup.exe:x.exe" },
            Manifest() with { PackageFile = "setup.bat" }, Manifest() with { PackageFile = "a..exe" }, Manifest() with { PackageUrl = "http://updates.example.com/a.exe" },
            Manifest() with { PackageUrl = "file:///c:/a.exe" }, Manifest() with { PackageSize = 0 }, Manifest() with { PackageSize = UpdateManifest.MaxPackageSize + 1 },
            Manifest() with { PackageSha256 = "abc" }, Manifest() with { Migrations = [] }, Manifest() with { Notes = [] },
        ];
        Assert.All(bad, m =>
        {
            Assert.Null(Verifier.Verify(SignRaw(m.ToPayload())).Manifest);
            Assert.Throws<InvalidOperationException>(() => UpdateSigner.Sign(m, KeyId, _key));
        });
        Assert.Null(Verifier.Verify(SignRaw("null"u8.ToArray())).Manifest);
        Assert.Null(Verifier.Verify(SignRaw("{\"unknown\":1}"u8.ToArray())).Manifest);
    }

    [Fact]
    public void Update_keys_are_separate_from_licence_keys_and_no_key_means_no_updates()
    {
        Assert.Empty(UpdatePublicKeys.All.Keys.Intersect(LicensePublicKeys.All.Keys));
        Assert.Empty(UpdatePublicKeys.All.Values.Intersect(LicensePublicKeys.All.Values));

        // This build believes the developer's update key only: not a licence key, and not another key using its name.
        Assert.Equal([UpdatePublicKeys.Updates2026Id], UpdatePublicKeys.All.Keys);
        Assert.True(UpdateVerifier.Production.IsSetUp);
        using (var real = ECDsa.Create())
        {
            real.ImportFromPem(UpdatePublicKeys.All[UpdatePublicKeys.Updates2026Id]);
            Assert.Equal(256, real.KeySize);
        }

        Assert.Equal(UpdateVerifier.TamperedMessage, UpdateVerifier.Production.Verify(SignRaw(Manifest().ToPayload(), keyId: UpdatePublicKeys.Updates2026Id)).Problem);
        Assert.Equal(UpdateVerifier.TamperedMessage, UpdateVerifier.Production.Verify(SignRaw(Manifest().ToPayload(), keyId: LicensePublicKeys.Apex2026Id)).Problem);

        var none = new UpdateVerifier(new Dictionary<string, string>());
        Assert.False(none.IsSetUp);
        Assert.Null(none.Verify(UpdateSigner.Sign(Manifest(), KeyId, _key).ToText()).Manifest);
    }

    [Fact]
    public void The_signing_tool_reads_this_programs_database_steps()
    {
        var steps = UpdateSigner.ReadMigrations(RepositoryFiles.Path("src", "Apex.SolePOS.Persistence", "Migrations"));
        Assert.Contains("20261222125211_Licensing", steps);
        Assert.Contains("20261222064450_BackupRecoveryTriggers", steps);
        Assert.DoesNotContain(steps, s => s.Contains("Designer", StringComparison.Ordinal) || s.EndsWith("ModelSnapshot", StringComparison.Ordinal));
    }

    [Fact]
    public void A_brand_may_only_name_an_https_update_address()
    {
        static BrandInfo Read(string url) => BrandInfo.Parse(new MemoryStream(Encoding.UTF8.GetBytes($$"""
            {"id":"x","applicationName":"X","businessName":"X","businessAddress":"X","logoDescription":"X",
             "installer":{"appId":"{D8DAB31B-AAD9-4095-BEFF-AAD58A834DFB}","fileName":"X","images":null},
             "licensing":{"required":true,"reason":null},"updates":{ "manifestUrl": "{{url}}" } }
            """)));
        Assert.Equal("https://updates.example.com/x.apexupdate", Read("https://updates.example.com/x.apexupdate").Updates!.ManifestUrl);
        Assert.Throws<InvalidOperationException>(() => Read("http://updates.example.com/x.apexupdate"));
        Assert.Throws<InvalidOperationException>(() => Read("x.apexupdate"));
        Assert.False(Read("https://updates.example.com/x.apexupdate").Updates!.Automatic); // only when the brand pack says so
    }

    private sealed class Answer(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(reply(request));
        }
    }

    [Fact]
    public async Task The_download_is_https_only_limited_in_size_and_says_nothing_about_the_shop()
    {
        var token = TestContext.Current.CancellationToken;
        var address = new Uri("https://updates.example.com/a");
        using var good = new Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[50]) });
        using var source = new HttpsUpdateSource(good);
        using var file = new MemoryStream();
        await source.DownloadAsync(address, file, 50, null, token);
        Assert.Equal(50, file.Length);
        Assert.Equal("ApexSolePOS", good.Requests[0].Headers.UserAgent.ToString());
        Assert.Equal(["User-Agent"], good.Requests[0].Headers.Select(h => h.Key));

        await Assert.ThrowsAsync<AppValidationException>(() => source.DownloadAsync(address, new MemoryStream(), 49, null, token));
        await Assert.ThrowsAsync<AppValidationException>(() => source.ReadManifestAsync(new Uri("http://updates.example.com/a"), token));
        Assert.Equal(2, good.Requests.Count);

        using var moved = new Answer(_ => new HttpResponseMessage(HttpStatusCode.Redirect));
        using var redirected = new HttpsUpdateSource(moved);
        await Assert.ThrowsAsync<AppValidationException>(() => redirected.ReadManifestAsync(address, token));
        using var missing = new Answer(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var nothingYet = new HttpsUpdateSource(missing);
        Assert.Contains("published", (await Assert.ThrowsAsync<AppValidationException>(() => nothingYet.ReadManifestAsync(address, token))).Message, StringComparison.Ordinal);

        // The setup file may come from another https address (GitHub does this); its checksum is signed.
        foreach (var (next, allowed) in new[] { ("https://files.example.com/setup", true), ("http://files.example.com/setup", false), ("https://updates.example.com/a", false) })
        {
            using var pages = new Answer(r => r.RequestUri!.Host == "files.example.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[50]) }
                : new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(next) } });
            using var download = new HttpsUpdateSource(pages);
            using var setup = new MemoryStream();
            var error = await Record.ExceptionAsync(() => download.DownloadAsync(address, setup, 50, null, token));
            Assert.Equal(allowed, error is null);
            Assert.Equal(allowed ? 50 : 0, setup.Length);
            Assert.DoesNotContain(pages.Requests, r => r.RequestUri!.Scheme != Uri.UriSchemeHttps);
        }

        using var down = new Answer(_ => throw new HttpRequestException("no route"));
        using var offline = new HttpsUpdateSource(down);
        Assert.Contains("internet", (await Assert.ThrowsAsync<AppValidationException>(() => offline.ReadManifestAsync(address, token))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Setup_is_started_in_one_place_only_and_never_from_the_network()
    {
        var sources = Directory.EnumerateFiles(RepositoryFiles.Path("src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\", StringComparison.Ordinal) && !f.Contains(@"\bin\", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();
        Assert.Equal(["UpdateManager.cs"], sources.Where(s => s.Text.Contains("launcher.Launch(", StringComparison.Ordinal)).Select(s => s.Name));
        Assert.Equal(["UpdatesViewModel.cs"], sources.Where(s => s.Text.Contains(".InstallAsync(offer", StringComparison.Ordinal)).Select(s => s.Name));

        // Setup shows its progress and any problem; only the questions are left out, because the person pressed "Update now".
        Assert.DoesNotContain(sources, s => s.Text.Contains("/VERYSILENT", StringComparison.OrdinalIgnoreCase) || s.Text.Contains("/SUPPRESSMSGBOXES", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["SetupLauncher.cs"], sources.Where(s => s.Text.Contains("/SILENT", StringComparison.OrdinalIgnoreCase)).Select(s => s.Name));

        // Nothing about updates can be asked for through the shop server.
        Assert.DoesNotContain(ServiceContracts.All, c => c.Contract.Namespace!.Contains("Updates", StringComparison.Ordinal));
    }
}

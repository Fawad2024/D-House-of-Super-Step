using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;
using Microsoft.Extensions.DependencyInjection;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.LicenseGenerator;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Updates: a mock website, a mock setup file and a throwaway signing key. Nothing is ever started.</summary>
public sealed class UpdatesViewModelTests
{
    [Fact]
    public async Task An_update_is_checked_and_installed_after_a_backup()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var folder = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "update-" + Guid.NewGuid().ToString("N"));
        await Shop.Run(async shop =>
        {
            var page = shop.Get<UpdatesViewModel>();
            await page.LoadAsync();
            Assert.True(page.IsSetUp);
            await Refused(page, page.CheckCommand); // the website does not answer
            Assert.False(page.InstallCommand.CanExecute(null));

            shop.Updates.Setup = RandomNumberGenerator.GetBytes(5_000);
            var signed = await SignAsync(shop, key);
            shop.Updates.Manifest = string.Concat(signed.AsSpan(0, signed.Length / 2), signed[signed.Length / 2] == 'A' ? "B" : "A", signed.AsSpan(signed.Length / 2 + 1)) /* one letter changed by someone */;
            await Refused(page, page.CheckCommand);
            shop.Updates.Manifest = signed;
            await Press(page, page.CheckCommand);
            Assert.True(page.CanInstall, page.Blocker);
            Assert.Equal(["Mock improvement"], page.ReleaseNotes);

            await Press(page, page.OpenFileCommand); // cancelled
            Outside.File = Path.Combine(shop.Folder, "wrong.apexupdate");
            File.WriteAllText(Outside.File, "not an update");
            await Refused(page, page.OpenFileCommand);

            await Press(page, page.CheckCommand);
            Outside.Answer = false;
            await Press(page, page.InstallCommand);
            Assert.Empty(shop.Updates.Launched);
            Outside.Answer = true;
            await Press(page, page.InstallCommand);
            Assert.Single(shop.Updates.Launched);
            Assert.True(Outside.Closed);
            Assert.Contains(Directory.EnumerateFiles(shop.Folder, "*", SearchOption.AllDirectories), f => f.Contains("Backup", StringComparison.OrdinalIgnoreCase));
        }, configure: services =>
        {
            services.AddSingleton(new UpdateVerifier(new Dictionary<string, string> { ["mock-key"] = key.ExportSubjectPublicKeyInfoPem() }));
            services.AddSingleton(new UpdateEnvironment("mock", "1.0.0", "https://updates.example.com/update.json", folder));
        });
    }

    internal static async Task<string> SignAsync(Shop shop, ECDsa key)
    {
        var manifest = new UpdateManifest(UpdateManifest.CurrentFormat, UpdateManifest.UpdateKind, ProductInfo.EngineName, "mock", "2.0.0", new DateOnly(2026, 12, 12), "1.0.0",
            "Mock-Setup.exe", "https://updates.example.com/Mock-Setup.exe", shop.Updates.Setup.Length, Convert.ToHexStringLower(SHA256.HashData(shop.Updates.Setup)),
            await shop.Get<IDatabaseBackup>().GetAppliedMigrationsAsync(default), ["Mock improvement"], "Mock issuer");
        return UpdateSigner.Sign(manifest, "mock-key", key).ToText();
    }
}

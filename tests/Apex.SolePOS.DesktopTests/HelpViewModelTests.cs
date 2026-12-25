using System.Security.Cryptography;
using Apex.SolePOS.Application.Licensing;
using Apex.SolePOS.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Domain.SystemData;
using Apex.SolePOS.LicenseGenerator;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Help topics and the licence.</summary>
public sealed class HelpViewModelTests
{
    [Fact]
    public Task Topics_are_found_and_their_pages_opened() => Shop.Run(async shop =>
    {
        List<string> opened = [];
        shop.Get<ShellNavigator>().NavigationRequested += (_, key) => opened.Add(key!);
        var page = await shop.OpenAsync<HelpViewModel>();
        var all = page.Topics.Count;
        page.Search = "backup";
        Assert.InRange(page.Topics.Count, 1, all - 1);
        await Press(page, page.ClearSearchCommand);
        Assert.Equal(all, page.Topics.Count);
        foreach (var topic in page.Topics.ToList())
        {
            page.Topic = topic;
            Assert.True(page.Steps.Count > 0 || page.IsShortcuts, topic.Title);
        }

        page.Topic = page.Topics.First(t => t.ModuleKey is not null);
        await Press(page, page.OpenTopicPageCommand);
        Assert.Equal(page.Topic.ModuleKey, Assert.Single(opened));
    });

    [Fact]
    public async Task A_licence_is_asked_for_and_installed()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); // thrown away after the test
        await Shop.Run(async shop =>
        {
            var page = await shop.OpenAsync<HelpViewModel>();
            Assert.True(page.LicensingRequired);
            Assert.True(page.LicenseNeedsAttention);
            await Press(page, page.CopyActivationRequestCommand);
            Assert.Equal(page.ActivationCode, Outside.Copied);

            await Press(page, page.InstallLicenseCommand); // cancelled
            Outside.File = Path.Combine(shop.Folder, "wrong.lic");
            File.WriteAllText(Outside.File, "not a licence");
            await Refused(page, page.InstallLicenseCommand);

            var today = DateOnly.FromDateTime(shop.Today);
            var installation = (await shop.Get<ILicenseService>().GetDetailsAsync()).Request.InstallationId;
            File.WriteAllText(Outside.File, LicenseSigner.Sign(new LicenseDocument(LicenseDocument.CurrentFormat, "MOCK-0001", "Mock Shoe Shop", installation,
                LicenseType.Annual, LicenseScope.SinglePc, today, today, today.AddYears(1), 30, 1, 1, [], null, "Mock issuer"), "mock-key", key).ToText());
            var installed = 0;
            EventHandler count = (_, _) => installed++;
            HelpViewModel.LicenseInstalled += count;
            await Press(page, page.InstallLicenseCommand);
            HelpViewModel.LicenseInstalled -= count;
            Assert.Equal(1, installed);
            Assert.False(page.LicenseNeedsAttention);
            Assert.Single(page.LicenseHistory);
        }, configure: services =>
        {
            services.AddSingleton(new LicensingPolicy(true, string.Empty));
            services.AddSingleton(new LicenseVerifier(new Dictionary<string, string> { ["mock-key"] = key.ExportSubjectPublicKeyInfoPem() }));
        });
    }
}

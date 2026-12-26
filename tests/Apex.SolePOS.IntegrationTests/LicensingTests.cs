using System.Security.Cryptography;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Licensing;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.SystemData;
using Apex.SolePOS.LicenseGenerator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Licensing against a real database: the authorised perpetual build needs nothing; a licensed build installs signed
/// files, refuses changed ones, and after expiry keeps every record but saves nothing new (sign-in, backup and
/// export still work).
/// </summary>
public sealed class LicensingTests
{
    private const string KeyId = "test-key";
    private static readonly DateOnly Today = new(2026, 12, 13);   // TestHost's clock, Asia/Karachi

    private sealed class Licensed : IAsyncDisposable
    {
        private Licensed(TestHost host, ECDsa key)
        {
            Host = host;
            Key = key;
        }

        public TestHost Host { get; }
        public ECDsa Key { get; }
        public ILicenseService Licenses => Host.Get<LicenseService>();

        public static async Task<Licensed> CreateAsync(LicensingPolicy? policy = null)
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var verifier = new LicenseVerifier(new Dictionary<string, string> { [KeyId] = key.ExportSubjectPublicKeyInfoPem() });
            var host = await TestHost.CreateAsync(configure: services =>
            {
                services.AddSingleton(policy ?? new LicensingPolicy(true, string.Empty));
                services.AddSingleton(verifier);
            });
            await host.SetUpAndSignInAsAdminAsync();
            return new Licensed(host, key);
        }

        public async Task<Guid> InstallationAsync() => (await Licenses.GetDetailsAsync()).Request.InstallationId;

        public string Sign(LicenseDocument document) => LicenseSigner.Sign(document, KeyId, Key).ToText();

        public async Task<string> AnnualAsync(int months = 12, int grace = 30, string id = "APX-TEST-0001", LicenseScope scope = LicenseScope.SinglePc,
            int terminals = 1, string? replaces = null) =>
            Sign(new LicenseDocument(LicenseDocument.CurrentFormat, id, "Test Footwear", await InstallationAsync(), LicenseType.Annual, scope, Today, Today,
                Today.AddMonths(months).AddDays(-1), grace, terminals, 1, scope == LicenseScope.SinglePc ? [] : [LicenseFeatures.Network], replaces,
                "Apex Integrated Services (Pvt.) Ltd."));

        public async ValueTask DisposeAsync()
        {
            Key.Dispose();
            await Host.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_authorised_perpetual_build_needs_no_licence_and_never_turns_read_only()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var licenses = host.Get<LicenseService>();

        var status = await licenses.GetStatusAsync();
        Assert.Equal(LicenseState.NotRequired, status.State);
        Assert.Equal("Authorised perpetual licence", status.Title);
        Assert.False((await licenses.GetDetailsAsync()).LicensingRequired);
        await Assert.ThrowsAsync<AppValidationException>(() => licenses.InstallAsync("{}"));

        host.Clock.Advance(TimeSpan.FromDays(3650));
        await licenses.GetStatusAsync();
        Assert.Null(host.Get<LicenseRestriction>().ReadOnlyFromUtc);
        await host.Get<CatalogService>().CreateCategoryAsync("Ten years later");
    }

    [Fact]
    public async Task This_edition_needs_a_licence_after_14_days_and_a_perpetual_one_never_ends()
    {
        Assert.True(LicensingPolicy.FromBrand(BrandInfo.Current).Required);
        await using var licensed = await Licensed.CreateAsync(LicensingPolicy.FromBrand(BrandInfo.Current));
        var catalog = licensed.Host.Get<CatalogService>();
        Assert.Equal(LicenseState.Evaluation, (await licensed.Licenses.GetStatusAsync()).State);
        await catalog.CreateCategoryAsync("During the evaluation");

        licensed.Host.Clock.Advance(TimeSpan.FromDays(LicenseEvaluator.EvaluationDays));
        Assert.Equal(LicenseState.EvaluationEnded, (await licensed.Licenses.GetStatusAsync()).State);
        await Assert.ThrowsAnyAsync<Exception>(() => catalog.CreateCategoryAsync("Too late"));
        Assert.Contains(await catalog.GetCategoriesAsync(), c => c.Name == "During the evaluation"); // records can still be read

        // A free or paid licence for ever: the same kind of file, without an end date.
        var today = DateOnly.FromDateTime(licensed.Host.Clock.GetUtcNow().UtcDateTime);
        await licensed.Licenses.InstallAsync(licensed.Sign(new LicenseDocument(LicenseDocument.CurrentFormat, "TEST-FREE", "A friend's shop",
            await licensed.InstallationAsync(), LicenseType.Perpetual, LicenseScope.SinglePc, today, today, null, 0, 1, 1, [], null, "Test issuer")));
        licensed.Host.Clock.Advance(TimeSpan.FromDays(3650));
        var status = await licensed.Licenses.GetStatusAsync();
        Assert.Equal(LicenseState.Active, status.State);
        Assert.Null(status.EndsOn);
        Assert.False(status.NeedsAttention);
        await catalog.CreateCategoryAsync("Ten years later");
    }

    [Fact]
    public async Task A_new_shop_runs_the_evaluation_then_a_valid_licence_is_installed_and_audited()
    {
        await using var licensed = await Licensed.CreateAsync();
        var licenses = licensed.Licenses;
        Assert.Equal(LicenseState.Evaluation, (await licenses.GetStatusAsync()).State);

        var details = await licenses.GetDetailsAsync();
        Assert.True(details.LicensingRequired);
        Assert.NotEqual(Guid.Empty, details.Request.InstallationId);
        Assert.Equal(details.Request, ActivationRequest.TryParse(details.ActivationCode));
        Assert.Equal(details.Request.InstallationId, await licensed.InstallationAsync());   // made once, then kept

        var status = await licenses.InstallAsync(await licensed.AnnualAsync());
        Assert.Equal(LicenseState.Active, status.State);
        Assert.Equal("APX-TEST-0001", status.License!.LicenseId);
        Assert.Equal("Test Footwear", status.License.Customer);
        Assert.Single(await licensed.Host.Get<AuditLogService>().GetRecentAsync(null, action: AuditActions.LicenseActivated));

        await using var db = licensed.Host.CreateDbContext();
        var row = await db.Licenses.SingleAsync();
        Assert.True(row.IsActive);
        Assert.Equal(LicenseType.Annual, row.Type);
        Assert.Equal(Today.AddMonths(12).AddDays(-1), row.ExpiresOn);

        // Installing the same file again is refused; it changes nothing.
        await Assert.ThrowsAsync<AppValidationException>(async () => await licenses.InstallAsync(await licensed.AnnualAsync()));
    }

    [Fact]
    public async Task Tampered_and_foreign_licences_are_refused_and_recorded()
    {
        await using var licensed = await Licensed.CreateAsync();
        var licenses = licensed.Licenses;
        var good = LicenseFile.TryParse(await licensed.AnnualAsync())!;
        var signature = Convert.FromBase64String(good.Signature);
        signature[0] ^= 0xFF;

        var tampered = await Assert.ThrowsAsync<AppValidationException>(() => licenses.InstallAsync((good with { Signature = Convert.ToBase64String(signature) }).ToText()));
        Assert.Equal(LicenseVerifier.TamperedMessage, tampered.Message);

        // Correctly signed, but for another installation.
        var other = licensed.Sign(new LicenseDocument(LicenseDocument.CurrentFormat, "APX-TEST-0002", "Someone Else", Guid.CreateVersion7(), LicenseType.Perpetual,
            LicenseScope.SinglePc, Today, Today, null, 0, 1, 1, [], null, "Apex Integrated Services (Pvt.) Ltd."));
        var foreign = await Assert.ThrowsAsync<AppValidationException>(() => licenses.InstallAsync(other));
        Assert.Contains("another installation", foreign.Message, StringComparison.Ordinal);

        Assert.Equal(2, (await licensed.Host.Get<AuditLogService>().GetRecentAsync(null, action: AuditActions.LicenseRejected)).Count);
        await using var db = licensed.Host.CreateDbContext();
        Assert.Empty(await db.Licenses.ToListAsync());
        Assert.Equal(LicenseState.Evaluation, (await licenses.GetStatusAsync()).State);
    }

    [Fact]
    public async Task After_expiry_and_grace_records_are_kept_read_only_until_a_renewal_is_installed()
    {
        await using var licensed = await Licensed.CreateAsync();
        var host = licensed.Host;
        var licenses = licensed.Licenses;
        await host.Get<CatalogService>().CreateCategoryAsync("Before expiry");
        await licenses.InstallAsync(await licensed.AnnualAsync(months: 1, grace: 5));   // ends 12-Jan-2027, grace to 17-Jan

        // In the grace period everything still works.
        host.Clock.Advance(TimeSpan.FromDays(33));
        Assert.Equal(LicenseState.GracePeriod, (await licenses.GetStatusAsync()).State);
        await host.Get<CatalogService>().CreateCategoryAsync("In grace");

        // The day after the grace period: no refresh is needed, the rule already knows the date.
        host.Clock.Advance(TimeSpan.FromDays(3));
        var refused = await Assert.ThrowsAsync<AppValidationException>(() => host.Get<CatalogService>().CreateCategoryAsync("After expiry"));
        Assert.Contains("viewed, printed, exported and backed up", refused.Message, StringComparison.Ordinal);
        Assert.Equal(LicenseState.Expired, (await licenses.GetStatusAsync()).State);

        // Nothing was deleted, and the shop can still sign in, look things up, back up and see its history.
        Assert.Contains(await host.Get<CatalogService>().GetCategoriesAsync(), c => c.Name == "Before expiry");
        host.Session.SignOut();
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        var backup = await host.Get<BackupService>().CreateBackupAsync(Path.Combine(host.Directory, "backups"));
        Assert.True(File.Exists(backup));
        using (var export = new MemoryStream())
        {
            await host.Get<Application.Inventory.StockReportService>().ExportAsync(new Application.Inventory.StockReportQuery(Application.Inventory.StockReportKind.ArticleStock), export);
            Assert.True(export.Length > 0);
        }
        Assert.NotEmpty(await host.Get<AuditLogService>().GetRecentAsync(null, action: AuditActions.LicenseActivated));

        // A renewal is accepted while read-only and saving works again at once.
        var renewal = await licensed.AnnualAsync(id: "APX-TEST-0003", replaces: "APX-TEST-0001");
        Assert.Equal(LicenseState.Active, (await licenses.InstallAsync(renewal)).State);
        await host.Get<CatalogService>().CreateCategoryAsync("After renewal");
        var history = (await licenses.GetDetailsAsync()).History;
        Assert.Equal(["APX-TEST-0003", "APX-TEST-0001"], history.Select(h => h.LicenseId));
        Assert.Equal([true, false], history.Select(h => h.IsActive));
    }

    [Fact]
    public async Task When_the_evaluation_ends_without_a_licence_records_become_read_only()
    {
        await using var licensed = await Licensed.CreateAsync();
        var host = licensed.Host;
        await licensed.Licenses.GetStatusAsync();
        host.Clock.Advance(TimeSpan.FromDays(LicenseEvaluator.EvaluationDays + 1));
        await Assert.ThrowsAsync<AppValidationException>(() => host.Get<CatalogService>().CreateCategoryAsync("Too late"));
        Assert.Equal(LicenseState.EvaluationEnded, (await licensed.Licenses.GetStatusAsync()).State);
    }

    [Fact]
    public async Task Only_those_who_manage_the_licence_can_see_the_request_or_install_one()
    {
        await using var licensed = await Licensed.CreateAsync();
        var host = licensed.Host;
        var file = await licensed.AnnualAsync();
        var cashier = (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == SystemRoles.Cashier).Id;
        await host.CreateAndSignInAsync("cashier1", cashier);
        Assert.False(host.Session.HasPermission(Permissions.LicenseManage));

        Assert.Equal(LicenseState.Evaluation, (await licensed.Licenses.GetStatusAsync()).State);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => licensed.Licenses.GetDetailsAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => licensed.Licenses.InstallAsync(file));
    }

    [Fact]
    public async Task A_single_pc_licence_allows_one_active_computer()
    {
        await using var licensed = await Licensed.CreateAsync();
        var host = licensed.Host;
        await licensed.Licenses.InstallAsync(await licensed.AnnualAsync());
        await using (var db = host.CreateDbContext())
        {
            // Another computer is the active counter; this one is switched off.
            var mine = await db.Terminals.SingleAsync();
            var counterId = mine.CounterId;
            mine.AssignCounter(null);
            mine.SetActive(false);
            db.Terminals.Add(new Terminal(mine.BranchId, "OTHER-PC", "OTHER-PC", null));
            await db.SaveChangesAsync();
        }

        var refused = await Assert.ThrowsAsync<AppValidationException>(() => host.Get<ShiftService>().UseThisComputerAsCounterAsync());
        Assert.Contains("allows 1 computer", refused.Message, StringComparison.Ordinal);

        // A licence for two counters lets this computer be used too.
        await licensed.Licenses.InstallAsync(await licensed.AnnualAsync(id: "APX-TEST-0004", scope: LicenseScope.MultipleTerminals, terminals: 2));
        Assert.Equal("Counter 1", await host.Get<ShiftService>().UseThisComputerAsCounterAsync());
    }
}

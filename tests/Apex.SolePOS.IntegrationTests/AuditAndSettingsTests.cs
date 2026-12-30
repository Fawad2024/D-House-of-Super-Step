using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

public sealed class AuditAndSettingsTests
{
    [Fact]
    public async Task Audit_entries_cannot_be_modified_through_the_application()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();
        var entry = await db.AuditLogs.FirstAsync();

        db.Entry(entry).Property(nameof(AuditLogEntry.Action)).CurrentValue = "tampered";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Audit_entries_cannot_be_deleted_through_the_application()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();
        db.AuditLogs.Remove(await db.AuditLogs.FirstAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Theory]
    [InlineData("UPDATE \"AuditLogs\" SET \"Action\" = 'tampered';")]
    [InlineData("DELETE FROM \"AuditLogs\";")]
    public async Task Database_triggers_block_direct_sql_changes_to_the_audit_log(string sql)
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();
        var before = await db.AuditLogs.CountAsync();
        var ex = await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync(sql));
        Assert.Contains("append-only", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await db.AuditLogs.CountAsync());
        Assert.Equal(0, await db.AuditLogs.CountAsync(a => a.Action == "tampered"));
    }

    [Fact]
    public async Task Audit_log_search_returns_newest_first()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await host.Get<AuthenticationService>().LoginAsync("admin", "Wrong12345");

        var all = await host.Get<AuditLogService>().GetRecentAsync(null);
        Assert.Equal(AuditActions.LoginFailed, all[0].Action);
        Assert.True(all.Zip(all.Skip(1)).All(p => p.First.OccurredAtUtc >= p.Second.OccurredAtUtc));

        var filtered = await host.Get<AuditLogService>().GetRecentAsync("setup");
        Assert.Equal(AuditActions.SetupCompleted, Assert.Single(filtered).Action);
    }

    [Fact]
    public async Task An_organization_has_one_default_branch_and_each_branch_its_own_invoice_prefix()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();
        var organizationId = (await db.Organizations.SingleAsync()).Id.ToString().ToUpperInvariant();

        static FormattableString Insert(string id, string organization, string code, string prefix, int isDefault) =>
            $"INSERT INTO \"Branches\" (\"Id\", \"OrganizationId\", \"Code\", \"NormalizedCode\", \"Name\", \"Address\", \"InvoicePrefix\", \"IsDefault\", \"IsActive\", \"CreatedAtUtc\", \"Version\") VALUES ({id}, {organization}, {code}, {code}, 'Second', 'Somewhere', {prefix}, {isDefault}, 1, '2026-12-13 00:00:00', 1);";

        // A second default branch, a reused branch code and a reused invoice prefix are all refused.
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlAsync(Insert("11111111-1111-1111-1111-111111111111", organizationId, "B2", "B2-", 1)));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlAsync(Insert("11111111-1111-1111-1111-111111111111", organizationId, "MAIN", "B2-", 0)));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlAsync(Insert("11111111-1111-1111-1111-111111111111", organizationId, "B2", "DH-", 0)));
        await db.Database.ExecuteSqlAsync(Insert("11111111-1111-1111-1111-111111111111", organizationId, "B2", "B2-", 0));
        Assert.Equal(2, await db.Branches.CountAsync());
    }

    [Fact]
    public async Task Business_profile_update_requires_settings_permission_and_is_audited()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var profiles = host.Get<BusinessProfileService>();
        var updated = new BusinessDetails("D House of Super Steps", "BA Mall Branch", "BA Mall, Airport Road, Quetta", Phone: "081-2345678",
            TaxStatus: TaxRegistrationStatus.IncomeTax, TaxNumber: "NTN-1", ReceiptFooter: "Exchange within 7 days.");

        await profiles.UpdateAsync(updated);
        var stored = await profiles.GetAsync();
        Assert.Equal("081-2345678", stored!.Phone);
        Assert.Equal("Exchange within 7 days.", stored.ReceiptFooter);
        Assert.Equal("BA Mall Branch", stored.BranchName);

        await using (var db = host.CreateDbContext())
        {
            var organization = await db.Organizations.SingleAsync();
            var branch = await db.Branches.SingleAsync();
            Assert.Equal(host.Clock.Now.UtcDateTime, organization.UpdatedAtUtc);
            Assert.Equal(host.Session.CurrentUser!.UserId, organization.UpdatedByUserId);
            Assert.Equal(host.Session.CurrentUser!.UserId, branch.UpdatedByUserId);
            Assert.Equal(2, organization.Version); // created as version 1, one update
            Assert.Equal("BA Mall Branch", branch.Name);
            Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.BusinessProfileUpdated).ToListAsync());
        }

        var managerRole = (await host.Get<UserManagementService>().GetRolesAsync()).Single(r => r.Name == SystemRoles.Manager);
        await host.CreateAndSignInAsync("manager1", managerRole.Id);
        Assert.NotNull(await profiles.GetAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => profiles.UpdateAsync(updated));
    }

    [Fact]
    public async Task Public_profile_is_readable_before_sign_in_but_full_read_requires_a_session()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var profiles = host.Get<BusinessProfileService>();
        Assert.Equal("D House of Super Steps", (await profiles.GetPublicAsync())!.BusinessName);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => profiles.GetAsync());
    }
}

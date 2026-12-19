using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Domain.SystemData;
using Apex.SolePOS.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Apex.SolePOS.IntegrationTests;

public sealed class DatabaseTests
{
    [Fact]
    public async Task Migrations_apply_and_the_model_has_no_unmigrated_changes()
    {
        await using var host = await TestHost.CreateAsync();
        await using var db = host.CreateDbContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges(), "The EF model has changes that are not in a migration. Run 'dotnet ef migrations add'.");
    }

    [Fact]
    public async Task A_database_from_an_early_version_upgrades_with_sensible_values()
    {
        await using var host = await TestHost.CreateAsync(initialize: false);
        await using (var db = host.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261213065305_UserPreferencesAndBranch");
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"BusinessProfiles\" (\"Id\", \"BusinessName\", \"BranchName\", \"Address\", \"TaxNumber\", \"CurrencyCode\", \"CreatedAtUtc\") " +
                $"VALUES ('{OldProfileId}', 'D House of Super Steps', 'Main Branch', 'BA Mall, Airport Road, Quetta', '1234567-8', 'PKR', '2026-12-13 00:00:00');");
        }

        await host.Get<IDatabaseInitializer>().InitializeAsync();

        await using var upgraded = host.CreateDbContext();
        Assert.Empty(await upgraded.Database.GetPendingMigrationsAsync());
        var organization = await upgraded.Organizations.SingleAsync();
        var branch = await upgraded.Branches.SingleAsync();
        Assert.Equal(TaxRegistrationStatus.IncomeTax, organization.TaxStatus); // it already had an NTN
        Assert.Equal("1234567-8", organization.TaxNumber);
        Assert.Equal(7, organization.FinancialYearStartMonth);
        Assert.Equal("DH-", branch.InvoicePrefix);
        Assert.Null(branch.WhatsApp);
        var details = Branch.ToDetails(organization, branch);
        organization.Update(details); // the upgraded rows pass the current rules
        branch.Update(details);
    }

    private const string OldProfileId = "00000000-0000-0000-0000-000000000001";

    [Fact]
    public async Task A_shop_database_from_the_previous_version_keeps_every_record_through_the_upgrade()
    {
        const string roleId = "0193B2C4-0000-7000-8000-000000000001";
        const string userId = "0193B2C4-0000-7000-8000-000000000002";
        const string warehouseId = "0193B2C4-0000-7000-8000-000000000003";
        const string bankId = "0193B2C4-0000-7000-8000-000000000004";
        const string secondBankId = "0193B2C4-0000-7000-8000-000000000008";
        await using var host = await TestHost.CreateAsync(initialize: false);
        await using (var db = host.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261213081308_OpeningSetupAndSignIn");
            foreach (var sql in new[]
                     {
                         $"INSERT INTO \"Roles\" (\"Id\", \"Name\", \"NormalizedName\", \"Description\", \"IsSystem\", \"CreatedAtUtc\") VALUES ('{roleId}', '{SystemRoles.Administrator}', '{SystemRoles.Administrator.ToUpperInvariant()}', 'Full access', 1, '2026-12-13 08:00:00');",
                         $"INSERT INTO \"RolePermissions\" (\"RoleId\", \"Permission\") VALUES ('{roleId}', '{Permissions.UsersManage}'), ('{roleId}', '{Permissions.DashboardView}');",
                         "INSERT INTO \"Users\" (\"Id\", \"Username\", \"NormalizedUsername\", \"DisplayName\", \"PasswordHash\", \"RoleId\", \"IsActive\", \"MustChangePassword\", \"FailedLoginCount\", \"PasswordChangedAtUtc\", \"NavigationMode\", \"Theme\", \"CreatedAtUtc\") " +
                         $"VALUES ('{userId}', 'owner', 'OWNER', 'Shop Owner', 'not-a-real-hash', '{roleId}', 1, 0, 0, '2026-12-13 08:00:00', 'Advanced', 'Light', '2026-12-13 08:00:00');",
                         "INSERT INTO \"BusinessProfiles\" (\"Id\", \"BusinessName\", \"BranchName\", \"Address\", \"Phone\", \"CurrencyCode\", \"FinancialYearStartMonth\", \"InvoicePrefix\", \"TaxStatus\", \"CreatedAtUtc\") " +
                         $"VALUES ('{OldProfileId}', 'D House of Super Steps', 'BA Mall Branch', 'BA Mall, Airport Road, Quetta', '081 2345678', 'PKR', 7, 'DHS-', 'NotRegistered', '2026-12-13 08:00:00');",
                         $"INSERT INTO \"BusinessLogos\" (\"Id\", \"ContentType\", \"Data\", \"CreatedAtUtc\") VALUES ('{OldProfileId}', 'image/png', X'89504E470D0A1A0A01020304', '2026-12-13 08:00:00');",
                         $"INSERT INTO \"Warehouses\" (\"Id\", \"Name\", \"NormalizedName\", \"IsDefault\", \"IsActive\", \"CreatedAtUtc\") VALUES ('{warehouseId}', 'Main Store', 'MAIN STORE', 1, 1, '2026-12-13 08:00:00');",
                         $"INSERT INTO \"BankAccounts\" (\"Id\", \"BankName\", \"AccountTitle\", \"AccountNumber\", \"IsActive\", \"CreatedAtUtc\") VALUES ('{bankId}', 'Meezan Bank', 'D House of Super Steps', '0123456789', 1, '2026-12-13 08:00:00'), ('{secondBankId}', 'HBL', 'D House of Super Steps', '9876543210', 1, '2026-12-13 08:00:00');",
                         // Amounts as the previous version stored them: decimal text.
                         "INSERT INTO \"OpeningBalances\" (\"Id\", \"Kind\", \"Amount\", \"AsOfDate\", \"BankAccountId\", \"RecordedAtUtc\") VALUES " +
                         $"('0193B2C4-0000-7000-8000-000000000005', 'Cash', '25000.5', '2026-12-13', NULL, '2026-12-13 08:00:00'), ('0193B2C4-0000-7000-8000-000000000006', 'Bank', '150000.75', '2026-12-13', '{bankId}', '2026-12-13 08:00:00'), ('0193B2C4-0000-7000-8000-000000000007', 'Bank', '7.0', '2026-12-13', '{secondBankId}', '2026-12-13 08:00:00');",
                     })
            {
                await db.Database.ExecuteSqlRawAsync(sql);
            }
        }

        await host.Get<IDatabaseInitializer>().InitializeAsync();

        await using var upgraded = host.CreateDbContext();
        Assert.Empty(await upgraded.Database.GetPendingMigrationsAsync());

        // The profile became the organization (same id as the logo) and its main branch.
        var organization = await upgraded.Organizations.SingleAsync();
        Assert.Equal(Guid.Parse(OldProfileId), organization.Id);
        Assert.Equal("D House of Super Steps", organization.Name);
        var branch = await upgraded.Branches.SingleAsync();
        Assert.Equal((organization.Id, "MAIN", "BA Mall Branch", "DHS-", "081 2345678", true), (branch.OrganizationId, branch.Code, branch.Name, branch.InvoicePrefix, branch.Phone, branch.IsDefault));
        Assert.Equal(organization.Id, (await upgraded.BusinessLogos.SingleAsync()).Id);
        Assert.Equal(branch.Id, (await upgraded.Counters.SingleAsync()).BranchId);
        var sequence = await upgraded.DocumentSequences.SingleAsync(s => s.DocumentType != DocumentType.JournalEntry);
        Assert.Equal((branch.Id, DocumentType.Sale, "DHS-", 1L), (sequence.BranchId, sequence.DocumentType, sequence.Prefix, sequence.NextNumber));

        // The administrator who set up the shop becomes its owner (the Owner role replaces Administrator) and works in
        // the main branch.
        var user = await upgraded.Users.Include(u => u.Roles).ThenInclude(r => r.Role!).ThenInclude(r => r.Permissions).Include(u => u.Branches).SingleAsync();
        Assert.Equal(SystemRoles.Owner, Assert.Single(user.Roles).Role!.Name);
        var administrator = await upgraded.Roles.SingleAsync(r => r.Id == Guid.Parse(roleId));
        Assert.Equal(SystemRoles.Administrator, administrator.Name);
        Assert.Equal(SystemRoles.Descriptions[SystemRoles.Administrator], administrator.Description); // the old "Full access" is refreshed
        Assert.Equal(branch.Id, Assert.Single(user.Branches).BranchId);
        Assert.True(user.HasPermission(Permissions.UsersManage));
        Assert.Equal(SystemRoles.All.Count, await upgraded.Roles.CountAsync()); // the existing roles were not duplicated

        // Stock and money stay where they were, amounts converted exactly to paisa.
        Assert.Equal(branch.Id, (await upgraded.Warehouses.SingleAsync()).BranchId);
        Assert.All(await upgraded.BankAccounts.ToListAsync(), b => Assert.Equal(organization.Id, b.OrganizationId));
        var balances = await upgraded.OpeningBalances.OrderBy(b => b.RecordedAtUtc).ThenBy(b => b.Id).ToListAsync();
        Assert.Equal([25_000.50m, 150_000.75m, 7m], balances.Select(b => b.Amount));
        Assert.All(balances, b => Assert.Equal(branch.Id, b.BranchId));
        Assert.Equal(2_500_050L, await ScalarAsync<long>(upgraded, "SELECT \"Amount\" FROM \"OpeningBalances\" WHERE \"Kind\" = 'Cash';"));
        Assert.Equal("integer", await ScalarAsync<string>(upgraded, "SELECT DISTINCT typeof(\"Amount\") FROM \"OpeningBalances\";"));

        // Each opening balance has its entry in the accounts, in a financial year that covers it, and each bank its own account.
        Assert.Equal(3, await upgraded.JournalEntries.CountAsync(j => j.SourceDocumentType == DocumentType.OpeningBalance && j.Status == DocumentStatus.Posted));
        Assert.Equal(2, (await upgraded.BankAccounts.Select(b => b.LedgerAccountId).ToListAsync()).Distinct().Count(id => id is not null));
        Assert.True(await upgraded.FiscalYears.AnyAsync(y => y.StartDate == new DateOnly(2026, 7, 1) && y.EndDate == new DateOnly(2027, 6, 30)));
        Assert.Equal(0L, await ScalarAsync<long>(upgraded, "SELECT SUM(\"Debit\") - SUM(\"Credit\") FROM \"JournalEntryLines\";"));

        // The rebuilt table is protected again, and nothing points nowhere.
        await Assert.ThrowsAsync<SqliteException>(() => upgraded.Database.ExecuteSqlRawAsync("UPDATE \"OpeningBalances\" SET \"Amount\" = 1;"));
        await Assert.ThrowsAsync<SqliteException>(() => upgraded.Database.ExecuteSqlRawAsync("DELETE FROM \"OpeningBalances\";"));
        Assert.Equal(0L, await ScalarAsync<long>(upgraded, "SELECT COUNT(*) FROM pragma_foreign_key_check;"));
        Assert.Equal("ok", await ScalarAsync<string>(upgraded, "PRAGMA integrity_check;"));
        Assert.Equal(0L, await ScalarAsync<long>(upgraded, "SELECT COUNT(*) FROM sqlite_master WHERE \"name\" LIKE '__Upgrade%';"));

        // A copy of the database as it was before the upgrade was kept and recorded.
        var backup = await upgraded.BackupHistories.SingleAsync();
        Assert.Equal((BackupKind.BeforeUpgrade, true), (backup.Kind, backup.Succeeded));
        Assert.True(File.Exists(backup.FilePath));
        await using var copy = new SqliteConnection($"Data Source={backup.FilePath};Pooling=False");
        await copy.OpenAsync();
        await using var command = copy.CreateCommand();
        command.CommandText = "SELECT \"BusinessName\" FROM \"BusinessProfiles\";";
        Assert.Equal("D House of Super Steps", (string?)await command.ExecuteScalarAsync());
    }

    private static async Task<T> ScalarAsync<T>(AppDbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync())!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Built_in_roles_are_seeded_with_their_default_permissions()
    {
        await using var host = await TestHost.CreateAsync();
        await using var db = host.CreateDbContext();
        var roles = await db.Roles.Include(r => r.Permissions).ToListAsync();

        Assert.Equal(SystemRoles.All.Count, roles.Count);
        Assert.Equal(SystemRoles.All.Order(), SystemRoles.DefaultPermissions.Keys.Order());
        foreach (var (name, permissions) in SystemRoles.DefaultPermissions)
        {
            var role = Assert.Single(roles, r => r.Name == name);
            Assert.True(role.IsSystem);
            Assert.Equal(permissions.Order(), role.Permissions.Select(p => p.Permission).Order());
        }
    }

    [Fact]
    public async Task Initialization_is_idempotent()
    {
        await using var host = await TestHost.CreateAsync();
        await host.Get<IDatabaseInitializer>().InitializeAsync();
        await host.Get<IDatabaseInitializer>().InitializeAsync();
        await using var db = host.CreateDbContext();
        Assert.Equal(SystemRoles.All.Count, await db.Roles.CountAsync());
        Assert.Equal(SystemRoles.DefaultPermissions.Values.Sum(p => p.Length), await db.RolePermissions.CountAsync());
        Assert.Equal(Permissions.All.Count, await db.Permissions.CountAsync());
    }

    [Fact]
    public async Task Database_uses_wal_journal_and_enforces_foreign_keys()
    {
        await using var host = await TestHost.CreateAsync();
        await using var db = host.CreateDbContext();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", (string?)await command.ExecuteScalarAsync());
        command.CommandText = "PRAGMA foreign_keys;";
        Assert.Equal(1L, (long?)await command.ExecuteScalarAsync());
    }
}

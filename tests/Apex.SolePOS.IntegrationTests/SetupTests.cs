using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.IntegrationTests;

public sealed class SetupTests
{
    private static readonly byte[] PngLogo = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [Fact]
    public async Task Fresh_database_requires_setup_and_contains_no_business_data()
    {
        await using var host = await TestHost.CreateAsync();
        Assert.True(await host.Get<SetupService>().IsSetupRequiredAsync());
        await using var db = host.CreateDbContext();
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.Equal(0, await db.Organizations.CountAsync());
        Assert.Equal(0, await db.Branches.CountAsync());
        Assert.Equal(0, await db.AuditLogs.CountAsync());
        Assert.Equal(0, await db.Warehouses.CountAsync());
        Assert.Equal(0, await db.OpeningBalances.CountAsync());
        Assert.Equal(0, await db.BankAccounts.CountAsync());
    }

    [Fact]
    public async Task Setup_creates_profile_administrator_and_audit_entry()
    {
        await using var host = await TestHost.CreateAsync();
        var result = await host.CompleteSetupAsync();

        Assert.False(await host.Get<SetupService>().IsSetupRequiredAsync());
        await using var db = host.CreateDbContext();
        var organization = await db.Organizations.SingleAsync();
        var branch = await db.Branches.SingleAsync();
        Assert.Equal("D House of Super Steps", organization.Name);
        Assert.Equal("BA Mall, Airport Road, Quetta", branch.Address);
        Assert.Equal("Main Branch", branch.Name);
        Assert.Equal("PKR", organization.CurrencyCode);
        Assert.Equal(organization.Id, branch.OrganizationId);
        Assert.True(branch.IsDefault);
        Assert.Null(branch.Phone); // never invented

        // The branch's first counter, this computer as its terminal, and invoice numbering from DH-000001.
        var counter = await db.Counters.SingleAsync();
        Assert.Equal(branch.Id, counter.BranchId);
        var terminal = await db.Terminals.SingleAsync();
        Assert.Equal(Environment.MachineName, terminal.MachineName);
        Assert.Equal(counter.Id, terminal.CounterId);
        var sequence = await db.DocumentSequences.SingleAsync();
        Assert.Equal((DocumentType.Sale, "DH-", 1L), (sequence.DocumentType, sequence.Prefix, sequence.NextNumber));

        var admin = await db.Users.Include(u => u.Roles).ThenInclude(r => r.Role).Include(u => u.Branches).SingleAsync();
        Assert.Equal(SystemRoles.Owner, Assert.Single(admin.Roles).Role!.Name);
        Assert.Equal(branch.Id, Assert.Single(admin.Branches, b => b.IsDefault).BranchId);
        Assert.Equal("Shop Owner", admin.DisplayName);
        Assert.Equal(NavigationMode.Advanced, admin.NavigationMode);
        Assert.Equal(UiTheme.Light, admin.Theme);
        Assert.False(admin.MustChangePassword);
        Assert.False(admin.HasPin);
        Assert.DoesNotContain(TestHost.AdminPassword, admin.PasswordHash, StringComparison.Ordinal);
        Assert.Equal(host.Clock.Now.UtcDateTime, admin.CreatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, admin.CreatedAtUtc.Kind);

        // The recovery key is returned once and stored only as a hash.
        Assert.Matches("^[0-9A-Z]{5}(-[0-9A-Z]{5}){4}$", result.RecoveryKey);
        Assert.True(admin.HasRecoveryKey);
        Assert.DoesNotContain(RecoveryKey.Normalize(result.RecoveryKey)!, admin.RecoveryKeyHash!, StringComparison.Ordinal);

        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.SetupCompleted).ToListAsync());
        Assert.Single(await db.AuditLogs.Where(a => a.Action == AuditActions.OpeningBalanceRecorded).ToListAsync());
    }

    [Fact]
    public async Task Setup_saves_every_wizard_step_in_one_go()
    {
        await using var host = await TestHost.CreateAsync();
        var request = host.SetupRequest() with
        {
            Business = new BusinessDetails("D House of Super Steps", "BA Mall Branch", "BA Mall, Airport Road, Quetta",
                Phone: "081 2345678", WhatsApp: "0300 1234567", Email: "shop@example.com", TaxStatus: TaxRegistrationStatus.SalesTax,
                TaxNumber: "1234567-8", SalesTaxNumber: "17-00-1234-567-89", ExchangePolicy: "Exchange within 7 days with the receipt.",
                ReceiptFooter: "Thank you!", FinancialYearStartMonth: 7, InvoicePrefix: "dh-"),
            Logo = PngLogo,
            Opening = new OpeningSetup("  Main Store ", 25_000.50m, new BankAccountSetup("Meezan Bank", "D House of Super Steps", "PK36 MEZN 0001 2345 6789 0123", 150_000m)),
            Hardware = new HardwareSettings("EPSON TM-T20", "Zebra GK420t", BarcodeScanner: true, CashDrawer: true),
            Backup = new BackupSettings(Path.Combine(host.Directory, "USB", "Backups"), BackupSchedule.Daily, new TimeOnly(20, 30), 14),
        };
        await host.CompleteSetupAsync(request);

        await using var db = host.CreateDbContext();
        Assert.Equal(request.Business with { InvoicePrefix = "DH-" }, Branch.ToDetails(await db.Organizations.SingleAsync(), await db.Branches.SingleAsync()));

        var logo = await db.BusinessLogos.SingleAsync();
        Assert.Equal(BusinessLogo.Png, logo.ContentType);
        Assert.Equal(PngLogo, logo.Data);

        var warehouse = await db.Warehouses.SingleAsync();
        Assert.Equal("Main Store", warehouse.Name);
        Assert.True(warehouse.IsDefault);

        var bank = await db.BankAccounts.SingleAsync();
        Assert.Equal("PK36MEZN0001234567890123", bank.AccountNumber);

        var balances = (await db.OpeningBalances.ToListAsync()).OrderBy(b => b.Kind).ToList();
        Assert.Equal(2, balances.Count);
        Assert.Equal((OpeningBalanceKind.Cash, 25_000.50m, (Guid?)null), (balances[0].Kind, balances[0].Amount, balances[0].BankAccountId));
        Assert.Equal((OpeningBalanceKind.Bank, 150_000m, (Guid?)bank.Id), (balances[1].Kind, balances[1].Amount, balances[1].BankAccountId));
        var admin = await db.Users.SingleAsync();
        Assert.All(balances, b =>
        {
            Assert.Equal(new DateOnly(2026, 12, 13), b.AsOfDate); // business date in Pakistan time
            Assert.Equal(admin.Id, b.RecordedByUserId);
        });

        Assert.True(Directory.Exists(request.Backup.Folder));
        host.Session.SignIn((await host.Get<AuthenticationService>().LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword)).User!);
        var settings = host.Get<SystemSettingsService>();
        Assert.Equal(request.Hardware, await settings.GetHardwareAsync());
        Assert.Equal(request.Backup, await settings.GetBackupSettingsAsync());
        Assert.Equal(InstallationMode.Standalone, await settings.GetInstallationModeAsync());
        Assert.False(await settings.GetPinSignInEnabledAsync());
    }

    [Fact]
    public async Task Setup_cannot_run_twice()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        var ex = await Assert.ThrowsAsync<AppValidationException>(() => host.CompleteSetupAsync());
        Assert.Contains("already", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Admin12345", "Admin54321")]
    [InlineData("short", "short")]
    [InlineData("admin", "admin")]
    [InlineData("", "")]
    public async Task Invalid_passwords_are_rejected_and_nothing_is_saved(string password, string confirm)
    {
        await using var host = await TestHost.CreateAsync();
        var request = host.SetupRequest() with { Administrator = new AdministratorAccount("Shop Owner", "owner", password, confirm) };
        await Assert.ThrowsAsync<AppValidationException>(() => host.CompleteSetupAsync(request));
        Assert.True(await host.Get<SetupService>().IsSetupRequiredAsync());
    }

    public static TheoryData<string> InvalidRequests => new()
    {
        "business name",
        "owner name",
        "network mode",
        "negative cash",
        "bank number",
        "strn",
        "logo",
        "drawer without printer",
        "relative backup folder",
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Any_invalid_detail_rolls_back_the_whole_setup(string problem)
    {
        await using var host = await TestHost.CreateAsync();
        var valid = host.SetupRequest();
        var request = problem switch
        {
            "business name" => valid with { Business = valid.Business with { BusinessName = " " } },
            "owner name" => valid with { Administrator = valid.Administrator with { OwnerName = " " } },
            "network mode" => valid with { Mode = InstallationMode.NetworkServer },
            "negative cash" => valid with { Opening = valid.Opening with { OpeningCash = -1m } },
            "bank number" => valid with { Opening = valid.Opening with { BankAccount = new BankAccountSetup("Bank", "Title", "12#34", 0m) } },
            "strn" => valid with { Business = valid.Business with { TaxStatus = TaxRegistrationStatus.SalesTax, TaxNumber = "1234567-8" } },
            "logo" => valid with { Logo = "GIF89a"u8.ToArray() },
            "drawer without printer" => valid with { Hardware = new HardwareSettings(null, null, false, CashDrawer: true) },
            "relative backup folder" => valid with { Backup = valid.Backup with { Folder = "Backups" } },
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };

        int settingsBefore;
        await using (var before = host.CreateDbContext())
        {
            settingsBefore = await before.AppSettings.CountAsync(); // the database's own bookkeeping rows
        }

        await Assert.ThrowsAsync<AppValidationException>(() => host.CompleteSetupAsync(request));
        await using var db = host.CreateDbContext();
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.Equal(0, await db.Organizations.CountAsync());
        Assert.Equal(0, await db.Warehouses.CountAsync());
        Assert.Equal(0, await db.OpeningBalances.CountAsync());
        Assert.Equal(settingsBefore, await db.AppSettings.CountAsync());
    }

    [Fact]
    public async Task A_database_failure_part_way_rolls_back_the_whole_setup()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        // A database error on the last table setup writes (simulated with a trigger): everything written before it in
        // the same transaction (organization, branch, administrator…) must be rolled back.
        await using (var db = host.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER \"TR_Test_Fail\" BEFORE INSERT ON \"OpeningBalances\" BEGIN SELECT RAISE(ABORT, 'disk full'); END;");
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => host.CompleteSetupAsync());

        await using var check = host.CreateDbContext();
        Assert.Equal(0, await check.Users.CountAsync());
        Assert.Equal(0, await check.Organizations.CountAsync());
        Assert.Equal(0, await check.Branches.CountAsync());
        Assert.Equal(0, await check.Terminals.CountAsync());
        Assert.Equal(0, await check.OpeningBalances.CountAsync());
        Assert.True(await host.Get<SetupService>().IsSetupRequiredAsync());
    }

    [Fact]
    public async Task Opening_balances_cannot_be_changed_or_deleted()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync(host.SetupRequest() with { Opening = new OpeningSetup("Main Store", 5_000m, null) });

        // Through the application's data layer.
        await using (var db = host.CreateDbContext())
        {
            var balance = await db.OpeningBalances.SingleAsync();
            db.OpeningBalances.Remove(balance);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        // And directly in the database (triggers).
        await using (var db = host.CreateDbContext())
        {
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"OpeningBalances\" SET \"Amount\" = '1';"));
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"OpeningBalances\";"));

            // Only one opening cash balance can exist.
            var branchId = (await db.Branches.SingleAsync()).Id;
            db.OpeningBalances.Add(OpeningBalance.ForCash(branchId, 1m, new DateOnly(2026, 12, 13), host.Clock.Now.UtcDateTime, null));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using var check = host.CreateDbContext();
        Assert.Equal(5_000m, (await check.OpeningBalances.SingleAsync()).Amount);
    }

    [Fact]
    public async Task Database_constraints_back_up_the_domain_rules()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();

        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Organizations\" SET \"TaxStatus\" = 'Exempt';"));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Organizations\" SET \"FinancialYearStartMonth\" = 13;"));

        // A second warehouse in the branch is fine; a second default warehouse is refused.
        var branchId = (await db.Branches.SingleAsync()).Id.ToString().ToUpperInvariant();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO \"Warehouses\" (\"Id\", \"BranchId\", \"Name\", \"NormalizedName\", \"IsDefault\", \"IsActive\", \"CreatedAtUtc\", \"Version\") VALUES ('22222222-2222-2222-2222-222222222222', {branchId}, 'Godown', 'GODOWN', 0, 1, '2026-12-13 00:00:00', 1);");
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlAsync(
            $"INSERT INTO \"Warehouses\" (\"Id\", \"BranchId\", \"Name\", \"NormalizedName\", \"IsDefault\", \"IsActive\", \"CreatedAtUtc\", \"Version\") VALUES ('11111111-1111-1111-1111-111111111111', {branchId}, 'Second', 'SECOND', 1, 1, '2026-12-13 00:00:00', 1);"));

        // A warehouse must belong to an existing branch (foreign keys are on).
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Warehouses\" (\"Id\", \"BranchId\", \"Name\", \"NormalizedName\", \"IsDefault\", \"IsActive\", \"CreatedAtUtc\", \"Version\") " +
            "VALUES ('33333333-3333-3333-3333-333333333333', '99999999-9999-9999-9999-999999999999', 'Ghost', 'GHOST', 0, 1, '2026-12-13 00:00:00', 1);"));
    }

    [Fact]
    public async Task A_standalone_pc_is_set_up_as_standalone_and_a_shop_server_only_from_a_connected_counter()
    {
        // "Network client" is not a kind of shop; standalone and shop server are.
        Assert.Throws<AppValidationException>(() => SetupService.Validate(RequestWithMode(InstallationMode.NetworkClient)));
        SetupService.Validate(RequestWithMode(InstallationMode.NetworkServer));
        SetupService.Validate(RequestWithMode(InstallationMode.Standalone));

        // On a standalone PC (not connected to a server) the shop cannot be set up as a shop server, and nothing is saved.
        await using var host = await TestHost.CreateAsync();
        var refused = await Assert.ThrowsAsync<AppValidationException>(() => host.CompleteSetupAsync(host.SetupRequest() with { Mode = InstallationMode.NetworkServer }));
        Assert.Contains("connected to the server", refused.Message, StringComparison.Ordinal);
        Assert.True(await host.Get<SetupService>().IsSetupRequiredAsync());
    }

    /// <summary>A valid request that needs no database (for <see cref="SetupService.Validate"/>).</summary>
    private static SetupRequest RequestWithMode(InstallationMode mode) => new(
            mode,
            new BusinessDetails("D House of Super Steps", "Main Branch", "BA Mall, Airport Road, Quetta"),
            null,
            new AdministratorAccount("Shop Owner", "owner", "Owner12345", "Owner12345"),
            new OpeningSetup("Main Store", 0m, null),
            HardwareSettings.None,
            BackupSettings.Default(Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "unused")));
}

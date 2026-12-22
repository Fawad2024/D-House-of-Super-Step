using Apex.SolePOS.Api;
using Apex.SolePOS.Application.Backups;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using static Apex.SolePOS.IntegrationTests.ProductCatalogTests;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>Prompt 24: the details kept with audit entries, who may read them, and the network and account safeguards.</summary>
public sealed class SecurityAuditTests
{
    private const string StaffPassword = "Staff12345";

    [Fact]
    public async Task Product_changes_keep_old_and_new_values_and_hide_costs_from_people_without_the_cost_permission()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var id = await CreateHeelAsync(host);
        var category = await CategoryAsync(host);
        await host.Get<ProductService>().UpdateAsync(id, new ProductInput("1056", "Ladies Formal Heel", category, 2600m, 4500m));
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await host.Get<ProductService>().UpdateAsync(id, new ProductInput("1056-B", "Ladies Formal Heel", category, 2750m, 4800m));

        var owner = (await host.Get<AuditLogService>().GetRecentAsync(null, action: AuditActions.ProductUpdated))[0];
        Assert.Contains("Article number: 1056", owner.OldValues, StringComparison.Ordinal);
        Assert.Contains("Article number: 1056-B", owner.NewValues, StringComparison.Ordinal);
        Assert.Contains("Retail price: 4500.00", owner.OldValues, StringComparison.Ordinal);
        Assert.Contains("Retail price: 4800.00", owner.NewValues, StringComparison.Ordinal);
        Assert.Contains("Cost (purchase): 2600.00", owner.OldValues, StringComparison.Ordinal);
        Assert.Contains("Cost (purchase): 2750.00", owner.NewValues, StringComparison.Ordinal);
        Assert.DoesNotContain("Name:", owner.NewValues, StringComparison.Ordinal); // unchanged values are left out

        // A manager reads the audit log but may not see purchase costs.
        await host.CreateAndSignInAsync("manager1", await RoleIdAsync(host, SystemRoles.Manager), StaffPassword);
        Assert.False(host.Get<IUserContext>().CurrentUser!.HasPermission(Permissions.DashboardPurchaseCosts));
        var manager = (await host.Get<AuditLogService>().GetRecentAsync(null, action: AuditActions.ProductUpdated))[0];
        Assert.Contains("Retail price: 4800.00", manager.NewValues, StringComparison.Ordinal);
        Assert.Contains($"Cost (purchase): {AuditLogService.Hidden}", manager.NewValues, StringComparison.Ordinal);
        Assert.DoesNotContain("2750", manager.NewValues, StringComparison.Ordinal);
        Assert.DoesNotContain("2600", manager.OldValues, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_entry_has_an_event_id_and_the_branch_of_the_computer()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.Get<AuthenticationService>().LoginAsync(TestHost.AdminUsername, "Wrong12345");

        var entries = await host.Get<AuditLogService>().GetRecentAsync(null);
        await using var db = host.CreateDbContext();
        var branch = await db.Branches.SingleAsync();
        var failure = entries.First(e => e.Action == AuditActions.LoginFailed);
        Assert.NotEqual(Guid.Empty, failure.Id);
        Assert.Equal(branch.Name, failure.Branch);
        Assert.Equal(entries.Count, entries.Select(e => e.Id).Distinct().Count());
        Assert.All(await db.AuditLogs.Where(a => a.Action == AuditActions.LoginSucceeded || a.Action == AuditActions.LoginFailed).ToListAsync(),
            a => Assert.Equal(branch.Id, a.BranchId));
    }

    [Fact]
    public async Task Manager_approvals_name_the_approving_manager_and_the_reason()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.CreateAndSignInAsync("manager1", await RoleIdAsync(host, SystemRoles.Manager), StaffPassword);
        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);

        await host.Get<ManagerApprovalService>().ApproveAsync(
            new ManagerApprovalRequest(Permissions.SalesDiscountOverride, "Sale discount", "manager1", StaffPassword, "Old customer, damaged box"));

        await host.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        var entry = (await host.Get<AuditLogService>().GetRecentAsync(null, action: AuditActions.ManagerApprovalGranted))[0];
        Assert.Equal("cashier1", entry.Username);
        Assert.Contains("manager1", entry.ApprovedBy, StringComparison.Ordinal);
        Assert.Equal("Old customer, damaged box", entry.Reason);
        Assert.Contains(Permissions.SalesDiscountOverride, entry.NewValues, StringComparison.Ordinal);
        Assert.Single(await host.Get<AuditLogService>().GetRecentAsync("damaged box"));
    }

    [Fact]
    public async Task Settings_changes_keep_old_and_new_values_but_never_a_secret()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        var settings = host.Get<SystemSettingsService>();
        await settings.SaveSalesAsync(new SalesSettings(15m, ReceiptPrinting.Always));
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await settings.SaveSalesAsync(new SalesSettings(7.5m, ReceiptPrinting.Always));

        var change = (await host.Get<AuditLogService>().GetRecentAsync(null, action: AuditActions.SettingsChanged))[0];
        Assert.Contains($"{AppSettingKeys.MaxDiscountPercent}: 15", change.OldValues, StringComparison.Ordinal);
        Assert.Contains($"{AppSettingKeys.MaxDiscountPercent}: 7.5", change.NewValues, StringComparison.Ordinal);
        Assert.DoesNotContain(AppSettingKeys.ReceiptPrinting, change.NewValues, StringComparison.Ordinal); // unchanged

        const string backupPassword = "Quetta-Backup-2026";
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await settings.SaveBackupSettingsAsync(BackupSettings.Default(host.BackupFolder) with { Encrypt = true }, backupPassword);
        var backup = (await host.Get<AuditLogService>().GetRecentAsync(null, action: AuditActions.SettingsChanged))[0];
        Assert.Contains($"{AppSettingKeys.BackupPassword}: (changed)", backup.NewValues, StringComparison.Ordinal);
        await using var db = host.CreateDbContext();
        var everything = string.Join("|", await db.AuditLogs.Select(a => a.Details + a.OldValues + a.NewValues + a.Reason).ToListAsync());
        Assert.DoesNotContain(backupPassword, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(TestHost.AdminPassword, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(StaffPassword, everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task New_audit_details_are_also_protected_from_changes()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.Get<SystemSettingsService>().SaveSalesAsync(new SalesSettings(12m, ReceiptPrinting.Always));
        await using var db = host.CreateDbContext();
        var entry = await db.AuditLogs.OrderByDescending(a => a.OccurredAtUtc).FirstAsync(a => a.NewValues != null);

        entry.With(reason: "edited later");
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"AuditLogs\" SET \"NewValues\" = NULL, \"ApprovedBy\" = 'nobody';"));
        Assert.Equal(0, await db.AuditLogs.CountAsync(a => a.ApprovedBy == "nobody"));
    }

    [Fact]
    public async Task People_without_the_audit_permission_cannot_read_the_audit_log()
    {
        await using var host = await TestHost.CreateAsync();
        await host.SetUpAndSignInAsAdminAsync();
        await host.CreateAndSignInAsync("cashier1", await RoleIdAsync(host, SystemRoles.Cashier), StaffPassword);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<AuditLogService>().GetRecentAsync(null));
    }

    [Fact]
    public async Task Setup_creates_only_the_owner_account_with_no_hidden_or_default_accounts()
    {
        await using var host = await TestHost.CreateAsync();
        await host.CompleteSetupAsync();
        await using var db = host.CreateDbContext();
        var user = await db.Users.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(TestHost.AdminUsername, user.Username);
        Assert.DoesNotContain(TestHost.AdminPassword, user.PasswordHash, StringComparison.Ordinal);

        // Well-known default names cannot sign in.
        foreach (var name in new[] { "administrator", "support", "developer", "apex", "root", "sa" })
        {
            var result = await host.Get<AuthenticationService>().LoginAsync(name, TestHost.AdminPassword);
            Assert.NotEqual(LoginStatus.Success, result.Status);
        }
    }

    [Theory]
    [InlineData("http://localhost:5080", true)]
    [InlineData("http://127.0.0.1:5080", true)]
    [InlineData("http://[::1]:5080", true)]
    [InlineData("https://0.0.0.0:5443", true)]
    [InlineData("https://*:5443", true)]
    [InlineData("http://0.0.0.0:5080", false)]
    [InlineData("http://*:5080", false)]
    [InlineData("http://192.168.1.20:5080", false)]
    [InlineData("http://shop-server:5080", false)]
    public void The_api_serves_plain_http_only_to_this_computer(string url, bool safe)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kestrel:Endpoints:Main:Url"] = url,
            ["Database:Provider"] = "PostgreSql",
            ["ConnectionStrings:Apex"] = "Host=localhost;Database=apex;Username=apex",
        }).Build();
        Assert.Equal(safe, NetworkSecurity.Check(configuration).Count == 0);

        var urls = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["urls"] = $"http://localhost:5080;{url}",
            ["Database:Provider"] = "PostgreSql",
            ["ConnectionStrings:Apex"] = "Host=localhost;Database=apex;Username=apex",
        }).Build();
        Assert.Equal(safe, NetworkSecurity.Check(urls).Count == 0);
    }

    [Theory]
    [InlineData("http://localhost:5080", null, true)]
    [InlineData("https://0.0.0.0:5443", null, false)]
    [InlineData("https://shop-server:5443", "Sqlite", false)]
    [InlineData("https://shop-server:5443", "PostgreSql", true)]
    public void A_server_other_computers_reach_never_shares_a_sqlite_file(string url, string? provider, bool safe)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kestrel:Endpoints:Main:Url"] = url,
            ["Database:Provider"] = provider,
            ["ConnectionStrings:Apex"] = provider == "PostgreSql" ? "Host=localhost;Database=apex;Username=apex" : null,
        }).Build();
        var problems = NetworkSecurity.Check(configuration);
        Assert.Equal(safe, problems.Count == 0);
        Assert.True(safe || problems.Any(p => p.Contains("PostgreSQL", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_shop_server_settings_template_is_safe_and_holds_no_password()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "ApexSolePOS.sln")))
        {
            folder = folder.Parent!;
        }

        var path = Path.Combine(folder.FullName, "build", "server", "appsettings.Server.json");
        Assert.DoesNotContain("Password", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
        var configuration = new ConfigurationBuilder().AddJsonFile(path, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Apex"] = "Host=localhost;Database=apexsolepos;Username=apex_api" })
            .Build();
        Assert.Empty(NetworkSecurity.Check(configuration));
    }

    [Theory]
    [InlineData("Host=localhost;Database=apex;Username=apex", true)]
    [InlineData("Host=127.0.0.1;Database=apex;Username=apex", true)]
    [InlineData("Host=db.shop.local;Database=apex;Username=apex;SSL Mode=VerifyFull", true)]
    [InlineData("Host=192.168.1.5;Database=apex;Username=apex;SSL Mode=Require", true)]
    [InlineData("Host=192.168.1.5;Database=apex;Username=apex", false)]
    [InlineData("Host=db.shop.local;Database=apex;Username=apex;SSL Mode=Prefer", false)]
    [InlineData("Host=db.shop.local;Database=apex;Username=apex;SSL Mode=Disable", false)]
    public void A_postgresql_server_on_another_computer_needs_an_encrypted_connection(string connectionString, bool safe)
    {
        Assert.Equal(safe, NetworkSecurity.CheckDatabase(connectionString).Count == 0);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "PostgreSql",
            ["ConnectionStrings:Apex"] = connectionString,
        }).Build();
        Assert.Equal(safe, NetworkSecurity.Check(configuration).Count == 0);
    }

    [Fact]
    public void The_shipped_api_settings_are_safe()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "ApexSolePOS.sln")))
        {
            folder = folder.Parent!;
        }

        var path = Path.Combine(folder.FullName, "src", "Apex.SolePOS.Api", "appsettings.json");
        var configuration = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build();
        Assert.Empty(NetworkSecurity.Check(configuration));
    }
}

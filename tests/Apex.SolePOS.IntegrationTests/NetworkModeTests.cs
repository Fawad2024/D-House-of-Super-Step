using System.Net;
using System.Text;
using Apex.SolePOS.Api;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Network;
using Apex.SolePOS.Application.Reports;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Infrastructure.Network;
using Apex.SolePOS.Infrastructure.Security;
using Apex.SolePOS.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>The API tests set the API's data folder through the environment, so they never run at the same time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ApiCollection
{
    public const string Name = "Network API";
}

/// <summary>
/// Network mode end to end: the real API in memory over its own database, and desktops that reach every service only
/// through the network proxies, exactly as a billing counter does. The same rules apply as on a standalone PC.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class NetworkModeTests
{
    private const string CashierPassword = "Staff12345";

    private sealed class Factory(string dataRoot) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Storage:DataRoot", dataRoot);
            builder.UseSetting("Server:AutomaticBackups", "false");
            builder.ConfigureTestServices(services => services.AddSingleton<IPasswordHasher>(new Pbkdf2PasswordHasher(iterations: 10_000)));
        }
    }

    /// <summary>A desktop in network mode: only proxies, no database of its own.</summary>
    private sealed class Desktop(ServiceProvider services, ApiConnection connection) : IDisposable
    {
        public ApiConnection Connection { get; } = connection;
        public string? SavedKey { get; set; }

        public T Get<T>() where T : notnull => services.GetRequiredService<T>();

        public async Task SignInAsync(string username, string password) =>
            Assert.True((await Get<IAuthenticationService>().LoginAsync(username, password)).Succeeded, $"{username} could not sign in");

        public void Dispose() => services.Dispose();
    }

    private sealed class Server : IAsyncDisposable
    {
        private readonly string _previousDataRoot;
        private readonly string? _postgreSql;

        /// <param name="postgreSql">On a real PostgreSQL server, as in a shop; skipped when the tests have none.</param>
        public Server(bool postgreSql)
        {
            if (postgreSql)
            {
                Assert.SkipWhen(PostgreSqlTestDatabase.Server is null, $"Set {PostgreSqlSchemaTests.ServerVariable} to a PostgreSQL connection string to run this test.");
                _postgreSql = PostgreSqlTestDatabase.NewConnection();
                Environment.SetEnvironmentVariable("Database__Provider", "PostgreSql");
                Environment.SetEnvironmentVariable("ConnectionStrings__Apex", _postgreSql);
            }

            DataRoot = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "net-" + Guid.NewGuid().ToString("N"));
            _previousDataRoot = Environment.GetEnvironmentVariable("Storage__DataRoot") ?? string.Empty;
            Environment.SetEnvironmentVariable("Storage__DataRoot", DataRoot);
            App = new Factory(DataRoot);
            Http = App.CreateClient();
        }

        public string DataRoot { get; }
        public Factory App { get; }
        public HttpClient Http { get; }

        public Desktop Desktop(string machine, string? key = null)
        {
            var connection = new ApiConnection(new Uri("http://localhost/"), machine, key, App.Server.CreateHandler());
            Desktop? desktop = null;
            var services = new ServiceCollection().AddNetworkClient(connection, saved => desktop!.SavedKey = saved).BuildServiceProvider();
            desktop = new Desktop(services, connection);
            return desktop;
        }

        public IAppDbContext Database() => App.Services.GetRequiredService<IAppDbContextFactory>().CreateDbContext();

        /// <summary>The shop set up from the first counter, as the owner does right after installing the server.</summary>
        public async Task<Desktop> SetUpFromFirstCounterAsync()
        {
            var first = Desktop("COUNTER-PC1");
            Assert.True(await first.Get<ISetupService>().IsSetupRequiredAsync());
            await first.Get<ISetupService>().CompleteSetupAsync(SetupRequest(InstallationMode.NetworkServer, Path.Combine(DataRoot, "Backups")));
            await first.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
            var counter = (await first.Get<ITerminalService>().GetOverviewAsync()).Counters.Single();
            await first.Get<ITerminalService>().RegisterThisComputerAsync(counter.Id);
            return first;
        }

        public async ValueTask DisposeAsync()
        {
            WorkstationIdentity.ForgetVerifiedKeys();
            Http.Dispose();
            await App.DisposeAsync();
            Environment.SetEnvironmentVariable("Storage__DataRoot", _previousDataRoot.Length == 0 ? null : _previousDataRoot);
            SqliteConnection.ClearAllPools();
            if (_postgreSql is not null)
            {
                Environment.SetEnvironmentVariable("Database__Provider", null);
                Environment.SetEnvironmentVariable("ConnectionStrings__Apex", null);
                await PostgreSqlTestDatabase.DropAsync(_postgreSql);
            }

            try
            {
                Directory.Delete(DataRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: the log file may still be open briefly.
            }
        }
    }

    private static SetupRequest SetupRequest(InstallationMode mode, string backupFolder) => new(
        mode,
        new BusinessDetails("D House of Super Steps", "Main Branch", "BA Mall, Airport Road, Quetta"),
        Logo: null,
        new AdministratorAccount("Shop Owner", TestHost.AdminUsername, TestHost.AdminPassword, TestHost.AdminPassword),
        new OpeningSetup("Main Store", 0m, BankAccount: null),
        HardwareSettings.None,
        new BackupSettings(backupFolder, BackupSchedule.Daily, new TimeOnly(21, 0), 30));

    /// <summary>Article 1056 with <paramref name="pairs"/> pairs of Black 36, created and stocked from a counter.</summary>
    private static async Task<Guid> StockedHeelAsync(Desktop desktop, int pairs)
    {
        var category = (await desktop.Get<ICatalogService>().GetCategoriesAsync()).Single(c => c.Name == "Ladies Heels").Id;
        var heel = await desktop.Get<IProductService>().CreateAsync(
            new ProductInput("1056", "Ladies Formal Heel", category, 2500m, 4500m, Brand: "Stylo", Material: "Leather", Gender: ProductAudience.Women),
            new VariantPlan(SizeSystem.EU, ["Black"], ["36"]));
        var variant = Assert.Single((await desktop.Get<IProductService>().GetDetailsAsync(heel)).Variants).Id;
        var warehouse = Assert.Single(await desktop.Get<IStockService>().GetWarehousesAsync()).Id;
        await desktop.Get<IStockService>().PostOpeningStockAsync(new OpeningStockRequest(heel, warehouse, [new OpeningStockLine(variant, pairs)]));
        return variant;
    }

    private static async Task<Guid> CashierAsync(Desktop owner)
    {
        var users = owner.Get<IUserManagementService>();
        var role = (await users.GetRolesAsync()).Single(r => r.Name == SystemRoles.Cashier).Id;
        return await users.CreateUserAsync(new CreateUserRequest("cashier1", "Cashier One", role, "Temp12345", "Temp12345"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_desktop_reaches_every_service_through_the_api_with_the_same_rules(bool postgreSql)
    {
        await using var server = new Server(postgreSql);
        using var anonymous = server.Desktop("COUNTER-PC1");

        // Before anyone signs in only the sign-in screen's calls are answered.
        var signedOut = await Assert.ThrowsAsync<PermissionDeniedException>(() => anonymous.Get<IProductService>().SearchAsync(new ProductQuery()));
        Assert.Contains("sign in", signedOut.Message, StringComparison.OrdinalIgnoreCase);
        // A network desktop sets the shop up as "Shop server", never as a standalone PC.
        await Assert.ThrowsAsync<AppValidationException>(() =>
            anonymous.Get<ISetupService>().CompleteSetupAsync(SetupRequest(InstallationMode.Standalone, Path.Combine(server.DataRoot, "Backups"))));

        using var owner = await server.SetUpFromFirstCounterAsync();
        Assert.False(await owner.Get<ISetupService>().IsSetupRequiredAsync());
        Assert.NotNull(owner.Connection.Token);
        Assert.NotNull(owner.SavedKey);
        Assert.Equal(owner.SavedKey, owner.Connection.TerminalKey);
        var overview = await owner.Get<ITerminalService>().GetOverviewAsync();
        Assert.True(overview.NetworkMode);
        Assert.Equal(("COUNTER-PC1", "Counter 1"), (overview.ThisComputer, overview.ThisComputerCounter));
        await using (var db = server.Database())
        {
            // Only the key's hash is kept on the server.
            var terminal = await db.Terminals.SingleAsync();
            Assert.Equal(TerminalService.HashKey(owner.SavedKey!), terminal.KeyHash);
        }

        // Each person's permissions are checked on the server.
        await CashierAsync(owner);
        await owner.Get<IAuthenticationService>().LogoutAsync();
        Assert.Null(owner.Connection.Token);
        await owner.SignInAsync("cashier1", "Temp12345");
        await owner.Get<IAuthenticationService>().ChangePasswordAsync("Temp12345", CashierPassword, CashierPassword);
        var denied = await Assert.ThrowsAsync<PermissionDeniedException>(() => owner.Get<IUserManagementService>().GetUsersAsync());
        Assert.NotNull(denied.Permission);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => owner.Get<ITerminalService>().AddCounterAsync(overview.Branches[0].Id, "Counter 2"));

        // Server-only operations and unknown names are not reachable at all; restoring is never done from a till.
        foreach (var path in new[] { "/api/rpc/IRestoreService/RestoreAsync.2", "/api/rpc/IAppDbContextFactory/CreateDbContext.0",
                     "/api/rpc/IAuthenticationService/ResolveApiSessionAsync.2", "/api/rpc/IProductService/NoSuchMethod.1" })
        {
            using var response = await server.Http.PostAsync(new Uri(path, UriKind.Relative), new StringContent("[]", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        await Assert.ThrowsAsync<AppValidationException>(() => owner.Get<Application.Backups.IRestoreService>().InspectAsync("x.apexbak", null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_counters_share_one_stock_and_never_sell_the_same_pair_twice(bool postgreSql)
    {
        await using var server = new Server(postgreSql);
        using var first = await server.SetUpFromFirstCounterAsync();
        var variant = await StockedHeelAsync(first, pairs: 1);
        var branch = (await first.Get<ITerminalService>().GetOverviewAsync()).Branches[0].Id;
        var counter2 = await first.Get<ITerminalService>().AddCounterAsync(branch, "Counter 2");
        await CashierAsync(first);

        // The second computer is registered by the owner, then the cashier works on it.
        using var second = server.Desktop("COUNTER-PC2");
        await second.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        await second.Get<ITerminalService>().RegisterThisComputerAsync(counter2);
        await second.Get<IAuthenticationService>().LogoutAsync();
        await second.SignInAsync("cashier1", "Temp12345");
        await second.Get<IAuthenticationService>().ChangePasswordAsync("Temp12345", CashierPassword, CashierPassword);
        Assert.Equal("Counter 2", (await second.Get<ISaleService>().GetTillAsync()).CounterName);

        // A computer that only claims the first counter's name (no key) is not that counter.
        using (var impostor = server.Desktop("COUNTER-PC1", key: "guessed"))
        {
            await impostor.SignInAsync(TestHost.AdminUsername, TestHost.AdminPassword);
            Assert.Null((await impostor.Get<ITerminalService>().GetOverviewAsync()).ThisComputerCounter);
        }

        await first.Get<IShiftService>().OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(5_000m)));
        await second.Get<IShiftService>().OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(5_000m)));
        var tills = new[] { first, second };
        var requests = await Task.WhenAll(tills.Select(async d =>
        {
            var till = await d.Get<ISaleService>().GetTillAsync();
            var cash = till.PaymentMethods.Single(m => m.Name == SystemPaymentMethods.Cash).Id;
            return new CompleteSaleRequest(Guid.CreateVersion7(), [new SaleLineInput(variant, 1, 4_500m, 0m)], [new SalePaymentInput(cash, 4_500m, null, null)]);
        }));

        // Both counters add a customer at the same moment: each customer gets their own number.
        await Task.WhenAll(tills.Select((d, i) => Task.Run(() => d.Get<ISaleService>().AddCustomerAsync(new NewCustomerRequest($"Customer {i}", $"0333-444555{i}", 0m)))));
        await using (var customers = server.Database())
        {
            Assert.Equal(["C0001", "C0002"], await customers.Customers.OrderBy(c => c.Code).Select(c => c.Code).ToListAsync());
        }

        // Both counters sell the last pair at the same moment: exactly one bill is posted.
        var attempts = await Task.WhenAll(tills.Select((d, i) => Task.Run(async () =>
        {
            try
            {
                return (Desktop: i, Sale: (SaleResult?)await d.Get<ISaleService>().CompleteAsync(requests[i]), Error: (string?)null);
            }
            catch (AppValidationException ex)
            {
                return (Desktop: i, Sale: (SaleResult?)null, Error: ex.Message);
            }
        })));
        var won = Assert.Single(attempts, a => a.Sale is not null);
        Assert.Single(attempts, a => a.Error is not null);

        // The counter whose answer was lost tries again with the same bill: the same sale comes back, nothing is posted twice.
        var again = await tills[won.Desktop].Get<ISaleService>().CompleteAsync(requests[won.Desktop]);
        Assert.Equal(won.Sale!.Number, again.Number);
        await using var db = server.Database();
        var sale = await db.Sales.AsNoTracking().SingleAsync();
        var counters = await db.Counters.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
        Assert.Equal(won.Desktop == 0 ? "Counter 1" : "Counter 2", counters[sale.CounterId!.Value]);
        var balance = await db.InventoryBalances.AsNoTracking().SingleAsync(b => b.ProductVariantId == variant);
        Assert.Equal(0, balance.QuantityOnHand);
    }

    /// <summary>PostgreSQL refuses text with a zero character, so a computer that is not registered yet could not even finish setup.</summary>
    [Fact]
    public void An_unregistered_computer_matches_no_terminal_with_text_every_database_accepts()
    {
        using (Workstation.Use("COUNTER-PC1", trusted: false))
        {
            var match = Workstation.TerminalMatch;
            Assert.DoesNotContain(match, char.IsControl);
            Assert.NotEqual(Domain.Common.Check.NormalizeKey(match), match); // never the stored form of a name
        }
    }

    [Fact]
    public void The_central_database_never_retries_a_posting_by_itself()
    {
        // A retrying strategy refuses the transactions every sale and stock posting uses.
        using var db = new AppDbContext(Persistence.PostgreSql.DependencyInjection.CreateOptions("Host=localhost;Database=none"), TimeProvider.System, null);
        Assert.False(db.Database.CreateExecutionStrategy().RetriesOnFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reports_and_files_come_from_the_central_database_unchanged(bool postgreSql)
    {
        await using var server = new Server(postgreSql);
        using var owner = await server.SetUpFromFirstCounterAsync();
        await StockedHeelAsync(owner, pairs: 12);

        var reports = owner.Get<IReportCenterService>();
        Assert.True(reports.CanExport);
        var definition = reports.GetCatalog().First(d => d.Id == ReportId.AvailableStock);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var report = await reports.RunAsync(new ReportRequest(definition.Id, today, today));
        Assert.Contains(report.Table.Rows, row => row.Contains("1056"));
        Assert.Contains(report.Table.Rows.SelectMany(r => r), cell => cell is int or decimal);

        using var file = new MemoryStream();
        await reports.ExportAsync(report, report.Table, ReportFileFormat.Excel, file,
            new ReportBranding(ReportBranding.DefaultShopName, ReportBranding.DefaultShopAddress, []));
        Assert.True(file.Length > 1000);
        Assert.Equal("PK"u8.ToArray(), file.ToArray()[..2]);

        using var health = await server.Http.GetAsync(new Uri("/health", UriKind.Relative));
        var body = await health.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("\"database\":\"Connected\"", body, StringComparison.Ordinal);
        Assert.Contains("\"version\"", body, StringComparison.Ordinal);
    }
}

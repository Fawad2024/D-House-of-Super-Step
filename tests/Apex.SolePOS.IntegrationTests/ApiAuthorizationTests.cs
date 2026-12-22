using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Apex.SolePOS.Api;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Infrastructure.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// The network API hosted in memory against its own SQLite file: bearer-token sign-in, permissions applied by the
/// same application services as the desktop, and sessions that end when access changes or when idle.
/// All API tests are in this one class so they run one after another (the data folder is set per test).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ApiAuthorizationTests
{
    private const string StaffPassword = "Staff12345";

    private sealed class ApiFactory(string dataRoot, ManualTimeProvider clock) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Storage:DataRoot", dataRoot);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IPasswordHasher>(new Pbkdf2PasswordHasher(iterations: 10_000));
            });
        }
    }

    /// <summary>An API over a new data folder, with the shop set up and a cashier who has chosen their own password.</summary>
    private sealed class Api : IAsyncDisposable
    {
        private readonly string _previousDataRoot;

        private Api(string dataRoot)
        {
            DataRoot = dataRoot;
            // The API reads its data folder before the test settings are applied, so the folder is also given through
            // the environment (restored afterwards). Without it the API would open the real shop data folder.
            _previousDataRoot = Environment.GetEnvironmentVariable("Storage__DataRoot") ?? string.Empty;
            Environment.SetEnvironmentVariable("Storage__DataRoot", dataRoot);
            Factory = new ApiFactory(dataRoot, Clock);
            Client = Factory.CreateClient();
        }

        public string DataRoot { get; }
        public ManualTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 13, 5, 0, 0, TimeSpan.Zero));
        public ApiFactory Factory { get; }
        public HttpClient Client { get; }
        public Guid CashierId { get; private set; }

        public static async Task<Api> CreateAsync()
        {
            var api = new Api(Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "api-" + Guid.NewGuid().ToString("N")));
            Assert.Equal(HttpStatusCode.OK, (await api.Client.GetAsync(new Uri("/health", UriKind.Relative))).StatusCode);
            Assert.True(File.Exists(Path.Combine(api.DataRoot, "Data", "apexsolepos.db")), "The API must use the test data folder.");

            using var scope = api.Factory.Services.CreateScope();
            var services = scope.ServiceProvider;
            await services.GetRequiredService<SetupService>().CompleteSetupAsync(SetupRequest(Path.Combine(api.DataRoot, "Backups")));
            var context = services.GetRequiredService<RequestUserContext>();
            context.CurrentUser = (await services.GetRequiredService<AuthenticationService>().LoginAsync(TestHost.AdminUsername, TestHost.AdminPassword)).User;
            var users = services.GetRequiredService<UserManagementService>();
            var cashierRole = (await users.GetRolesAsync()).Single(r => r.Name == SystemRoles.Cashier).Id;
            api.CashierId = await users.CreateUserAsync(new CreateUserRequest("cashier1", "Cashier One", cashierRole, "Temp12345", "Temp12345"));
            context.CurrentUser = (await services.GetRequiredService<AuthenticationService>().LoginAsync("cashier1", "Temp12345")).User;
            await services.GetRequiredService<AuthenticationService>().ChangePasswordAsync("Temp12345", StaffPassword, StaffPassword);
            await services.GetRequiredService<AuthenticationService>().LogoutAsync();
            return api;
        }

        public async Task<HttpResponseMessage> SignInAsync(string username, string password) =>
            await Client.PostAsJsonAsync(new Uri("/api/auth/sign-in", UriKind.Relative), new { username, password });

        public async Task<string> TokenAsync(string username, string password)
        {
            var response = await SignInAsync(username, password);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("token").GetString()!;
        }

        public async Task<HttpStatusCode> GetAsync(string path, string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await Client.SendAsync(request);
            return response.StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
            Environment.SetEnvironmentVariable("Storage__DataRoot", _previousDataRoot.Length == 0 ? null : _previousDataRoot);
            SqliteConnection.ClearAllPools();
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

    /// <summary>The same first-run request as <see cref="TestHost"/>.</summary>
    private static SetupRequest SetupRequest(string backupFolder) => new(
            InstallationMode.Standalone,
            new BusinessDetails("D House of Super Steps", "Main Branch", "BA Mall, Airport Road, Quetta"),
            Logo: null,
            new AdministratorAccount("Shop Owner", TestHost.AdminUsername, TestHost.AdminPassword, TestHost.AdminPassword),
            new OpeningSetup("Main Store", 0m, BankAccount: null),
            HardwareSettings.None,
            new BackupSettings(backupFolder, BackupSchedule.Daily, new TimeOnly(21, 0), 30));

    [Fact]
    public async Task The_api_needs_a_token_and_applies_each_users_permissions()
    {
        await using var api = await Api.CreateAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, await api.GetAsync("/api/users", token: null));
        Assert.Equal(HttpStatusCode.Unauthorized, await api.GetAsync("/api/me", token: null));
        Assert.Equal(HttpStatusCode.Unauthorized, await api.GetAsync("/api/users", token: "made-up-token"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.SignInAsync(TestHost.AdminUsername, "Wrong12345")).StatusCode);

        var owner = await api.TokenAsync(TestHost.AdminUsername, TestHost.AdminPassword);
        var cashier = await api.TokenAsync("cashier1", StaffPassword);
        Assert.Equal(HttpStatusCode.OK, await api.GetAsync("/api/users", owner));
        Assert.Equal(HttpStatusCode.OK, await api.GetAsync("/api/roles", owner));
        Assert.Equal(HttpStatusCode.OK, await api.GetAsync("/api/sessions", owner));
        Assert.Equal(HttpStatusCode.OK, await api.GetAsync("/api/me", cashier));
        Assert.Equal(HttpStatusCode.Forbidden, await api.GetAsync("/api/users", cashier));
        Assert.Equal(HttpStatusCode.Forbidden, await api.GetAsync("/api/sessions", cashier));
        Assert.Equal(HttpStatusCode.NotFound, await api.GetAsync($"/api/users/{Guid.NewGuid()}", owner));
    }

    [Fact]
    public async Task An_api_session_ends_when_the_users_access_changes_or_they_sign_out()
    {
        await using var api = await Api.CreateAsync();
        var cashier = await api.TokenAsync("cashier1", StaffPassword);
        Assert.Equal(HttpStatusCode.OK, await api.GetAsync("/api/me", cashier));

        // The owner makes the cashier a manager: the old token stops working at once.
        using (var scope = api.Factory.Services.CreateScope())
        {
            var services = scope.ServiceProvider;
            services.GetRequiredService<RequestUserContext>().CurrentUser =
                await services.GetRequiredService<AuthenticationService>().ResolveApiSessionAsync(await api.TokenAsync(TestHost.AdminUsername, TestHost.AdminPassword));
            var users = services.GetRequiredService<UserManagementService>();
            var managerRole = (await users.GetRolesAsync()).Single(r => r.Name == SystemRoles.Manager).Id;
            await users.SetRolesAsync(api.CashierId, [managerRole]);
            services.GetRequiredService<RequestUserContext>().CurrentUser = null;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await api.GetAsync("/api/me", cashier));
        var manager = await api.TokenAsync("cashier1", StaffPassword);
        Assert.Equal(HttpStatusCode.OK, await api.GetAsync("/api/users", manager)); // the Manager role may view users

        using var signOut = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/auth/sign-out", UriKind.Relative));
        signOut.Headers.Authorization = new AuthenticationHeaderValue("Bearer", manager);
        Assert.Equal(HttpStatusCode.NoContent, (await api.Client.SendAsync(signOut)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await api.GetAsync("/api/me", manager));
    }

    [Fact]
    public async Task Api_sessions_expire_when_idle_and_sign_in_is_rate_limited()
    {
        await using var api = await Api.CreateAsync();
        var token = await api.TokenAsync("cashier1", StaffPassword);
        api.Clock.Advance(SecurityPolicy.ApiIdleTimeout - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, await api.GetAsync("/api/me", token)); // use keeps it alive
        api.Clock.Advance(SecurityPolicy.ApiIdleTimeout - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, await api.GetAsync("/api/me", token));
        api.Clock.Advance(SecurityPolicy.ApiIdleTimeout);
        Assert.Equal(HttpStatusCode.Unauthorized, await api.GetAsync("/api/me", token));

        for (var i = 0; i < SecurityPolicy.MachineFailureLimit; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.SignInAsync($"guess{i}", "Wrong12345")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await api.SignInAsync("cashier1", StaffPassword)).StatusCode);
    }
}

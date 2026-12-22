using System.Net;
using System.Text;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Infrastructure.Network;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.UnitTests;

/// <summary>
/// The desktop's side of network mode when the server is not there: a plain message, nothing saved anywhere else, and
/// a clear difference between "not sent" and "sent but no answer" (safe to retry because sales carry a posting key).
/// </summary>
public sealed class NetworkClientTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static readonly Uri Server = new("https://shop-server:5443/");

    private static ApiConnection Connection(HttpMessageHandler handler, string? key = null) => new(Server, "COUNTER-PC1", key, handler);

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task A_server_that_cannot_be_reached_gives_a_plain_message_and_nothing_is_saved_elsewhere()
    {
        using var connection = Connection(new FakeHandler(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused")));
        var changes = new List<bool>();
        connection.ReachabilityChanged += (_, reachable) => changes.Add(reachable);
        var sales = RemoteServiceProxy.Create<ISaleService>(connection);

        var notSent = await Assert.ThrowsAsync<ServerUnavailableException>(() => sales.CompleteAsync(new CompleteSaleRequest(Guid.CreateVersion7(), [], [])));
        Assert.False(notSent.MayHaveCompleted);
        Assert.Contains("Nothing was saved", notSent.Message, StringComparison.Ordinal);
        Assert.Equal([false], changes);

        var health = await connection.CheckHealthAsync();
        Assert.False(health.Reachable);
    }

    [Fact]
    public async Task A_lost_answer_says_the_sale_may_be_saved_and_that_trying_again_is_safe()
    {
        using var connection = Connection(new FakeHandler(_ => throw new TaskCanceledException("timed out", new TimeoutException())));
        var sales = RemoteServiceProxy.Create<ISaleService>(connection);
        var lost = await Assert.ThrowsAsync<ServerUnavailableException>(() => sales.CompleteAsync(new CompleteSaleRequest(Guid.CreateVersion7(), [], [])));
        Assert.True(lost.MayHaveCompleted);
        Assert.Contains("never posted twice", lost.Message, StringComparison.Ordinal);

        // Only reading: nothing can have changed.
        var reading = await Assert.ThrowsAsync<ServerUnavailableException>(() => sales.SearchCustomersAsync("0333"));
        Assert.False(reading.MayHaveCompleted);
    }

    [Fact]
    public async Task Each_call_carries_the_session_token_and_the_computers_identity()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, """{"r":true}"""));
        using var connection = Connection(handler, key: "computer-key");
        connection.Token = "session-token";
        Assert.True(await RemoteServiceProxy.Create<IAuthenticationService>(connection).IsPinSignInEnabledAsync());

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/api/rpc/IAuthenticationService/IsPinSignInEnabledAsync.1", request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer session-token", request.Headers.Authorization!.ToString());
        Assert.Equal("COUNTER-PC1", Assert.Single(request.Headers.GetValues("X-Apex-Workstation")));
        Assert.Equal("computer-key", Assert.Single(request.Headers.GetValues("X-Apex-Terminal-Key")));
    }

    [Fact]
    public async Task Errors_from_the_server_are_the_same_errors_as_on_a_standalone_pc()
    {
        using var refused = Connection(new FakeHandler(_ =>
            Json(HttpStatusCode.Forbidden, """{"fault":{"kind":"PermissionDeniedException","message":"You do not have permission.","permission":"users.view"}}""")));
        var denied = await Assert.ThrowsAsync<PermissionDeniedException>(() => RemoteServiceProxy.Create<IUserManagementService>(refused).GetUsersAsync());
        Assert.Equal("users.view", denied.Permission);

        using var broken = Connection(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)));
        await Assert.ThrowsAsync<ServerUnavailableException>(() => RemoteServiceProxy.Create<IUserManagementService>(broken).GetUsersAsync());

        using var garbage = Connection(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("<html>") }));
        await Assert.ThrowsAsync<Apex.SolePOS.Application.Remote.RemoteServerException>(() => RemoteServiceProxy.Create<IUserManagementService>(garbage).GetUsersAsync());
    }

    [Fact]
    public async Task Sign_in_keeps_the_token_for_later_calls_and_sign_out_forgets_it_even_when_the_server_is_away()
    {
        var up = true;
        var handler = new FakeHandler(request =>
        {
            if (!up)
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, "refused");
            }

            return request.RequestUri!.AbsolutePath.EndsWith("LoginAsync.3", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, """{"r":{"status":0,"message":"","user":null,"sessionToken":"abc","expiresAtUtc":null}}""")
                : Json(HttpStatusCode.OK, """{"r":{"state":0,"message":null}}""");
        });
        using var connection = Connection(handler);
        var services = new ServiceCollection().AddNetworkClient(connection, saveTerminalKey: null).BuildServiceProvider();
        var auth = services.GetRequiredService<IAuthenticationService>();

        var login = await auth.LoginAsync("owner", "typed-password");
        Assert.Null(login.SessionToken); // never handed to the screens
        Assert.Equal("abc", connection.Token);

        // The server goes away: the session is not ended because of that (the next save says what happened).
        up = false;
        Assert.True((await auth.CheckSessionAsync()).IsActive);
        await auth.LogoutAsync();
        Assert.Null(connection.Token);
        Assert.False((await auth.CheckSessionAsync()).IsActive);
    }

    [Fact]
    public void Server_addresses_must_use_https_except_on_this_computer()
    {
        Assert.Equal(new Uri("https://shop-server:5443/"), NetworkSettings.ParseAddress(" shop-server:5443 "));
        Assert.Equal(new Uri("https://10.0.0.5/"), NetworkSettings.ParseAddress("https://10.0.0.5/api"));
        Assert.Equal(new Uri("http://localhost:5080/"), NetworkSettings.ParseAddress("http://localhost:5080"));
        Assert.Throws<AppValidationException>(() => NetworkSettings.ParseAddress("http://shop-server:5080"));
        Assert.Throws<AppValidationException>(() => NetworkSettings.ParseAddress(""));
        Assert.Throws<AppValidationException>(() => NetworkSettings.ParseAddress("https://user:pw@shop-server"));
    }

    [Fact]
    public void Network_settings_keep_the_computer_key_encrypted_and_forget_it_for_another_server()
    {
        var folder = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "net-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new NetworkSettingsStore(folder, new ReversingProtector());
            Assert.False(store.Load().IsNetwork);
            store.Save(new NetworkSettings(DeploymentMode.Network, Server, "ABCD"));
            store.SaveTerminalKey("computer-key");
            Assert.Equal("computer-key", store.LoadTerminalKey());
            Assert.DoesNotContain("computer-key", File.ReadAllText(Path.Combine(folder, NetworkSettingsStore.FileName)), StringComparison.Ordinal);
            Assert.Equal(new NetworkSettings(DeploymentMode.Network, Server, "ABCD"), store.Load());

            store.Save(new NetworkSettings(DeploymentMode.Network, new Uri("https://other-server/"), null));
            Assert.Null(store.LoadTerminalKey());
            store.Save(NetworkSettings.Standalone);
            Assert.False(store.Load().IsNetwork);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private sealed class ReversingProtector : Apex.SolePOS.Application.Abstractions.ISecretProtector
    {
        public string Protect(string secret) => new([.. secret.Reverse()]);

        public string? Unprotect(string protectedSecret) => new([.. protectedSecret.Reverse()]);
    }
}

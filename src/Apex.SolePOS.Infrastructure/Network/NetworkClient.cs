using Apex.SolePOS.Application.Backups;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Network;
using Apex.SolePOS.Application.Remote;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.Infrastructure.Network;

public static class NetworkClientRegistration
{
    /// <summary>
    /// Network mode: every application service the desktop uses is replaced by a proxy to the server. Register after
    /// AddApplication (the later registration wins). No database is registered on the desktop.
    /// </summary>
    /// <param name="saveTerminalKey">Keeps the computer key given at registration (encrypted for this computer).</param>
    public static IServiceCollection AddNetworkClient(this IServiceCollection services, ApiConnection connection, Action<string>? saveTerminalKey)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connection);
        services.AddSingleton(connection);
        var special = new[] { typeof(IAuthenticationService), typeof(ITerminalService), typeof(IRestoreService) };
        foreach (var (contract, _) in ServiceContracts.All.Where(c => !special.Contains(c.Contract)))
        {
            var proxy = RemoteServiceProxy.Create(contract, connection);
            services.AddSingleton(contract, proxy);
        }

        services.AddSingleton<IAuthenticationService>(new NetworkAuthenticationService(RemoteServiceProxy.Create<IAuthenticationService>(connection), connection));
        services.AddSingleton<ITerminalService>(new NetworkTerminalService(RemoteServiceProxy.Create<ITerminalService>(connection), connection, saveTerminalKey));
        services.AddSingleton<IRestoreService>(new NetworkRestoreService());
        return services;
    }
}

/// <summary>Sign-in through the server: keeps the session token for the following calls and forgets it at sign-out.</summary>
public sealed class NetworkAuthenticationService(IAuthenticationService remote, ApiConnection connection) : IAuthenticationService
{
    public async Task<LoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken = default) =>
        Keep(await remote.LoginAsync(username, password, cancellationToken));

    public Task<LoginResult> LoginForApiAsync(string username, string password, string clientAddress, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Only the server signs in API clients.");

    public async Task<LoginResult> LoginWithPinAsync(string username, string pin, CancellationToken cancellationToken = default) =>
        Keep(await remote.LoginWithPinAsync(username, pin, cancellationToken));

    public Task<bool> IsPinSignInEnabledAsync(CancellationToken cancellationToken = default) => remote.IsPinSignInEnabledAsync(cancellationToken);

    public Task LogoutAsync(CancellationToken cancellationToken = default) => LogoutAsync(Domain.Identity.SessionEndReason.SignedOut, cancellationToken);

    public async Task LogoutAsync(Domain.Identity.SessionEndReason reason, CancellationToken cancellationToken = default)
    {
        try
        {
            if (connection.Token is not null)
            {
                await remote.LogoutAsync(reason, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is ServerUnavailableException or PermissionDeniedException)
        {
            // Signing out always works on this computer; the server ends the session when it expires.
        }
        finally
        {
            connection.Token = null;
        }
    }

    public Task<AuthenticatedUser> ChangePasswordAsync(string currentPassword, string newPassword, string confirmPassword, CancellationToken cancellationToken = default) =>
        remote.ChangePasswordAsync(currentPassword, newPassword, confirmPassword, cancellationToken);

    public Task<AuthenticatedUser> SetPinAsync(string currentPassword, string pin, string confirmPin, CancellationToken cancellationToken = default) =>
        remote.SetPinAsync(currentPassword, pin, confirmPin, cancellationToken);

    public Task<AuthenticatedUser> RemovePinAsync(CancellationToken cancellationToken = default) => remote.RemovePinAsync(cancellationToken);

    public Task<string> CreateRecoveryKeyAsync(string currentPassword, CancellationToken cancellationToken = default) =>
        remote.CreateRecoveryKeyAsync(currentPassword, cancellationToken);

    public Task<string> RecoverAccountAsync(string username, string recoveryKey, string newPassword, string confirmPassword,
        CancellationToken cancellationToken = default) => remote.RecoverAccountAsync(username, recoveryKey, newPassword, confirmPassword, cancellationToken);

    /// <summary>A session the server no longer knows has ended; a server that cannot be reached does not end it (the next save will say so).</summary>
    public async Task<SessionCheck> CheckSessionAsync(CancellationToken cancellationToken = default)
    {
        if (connection.Token is null)
        {
            return new SessionCheck(SessionState.Ended, "You are not signed in.");
        }

        try
        {
            return await remote.CheckSessionAsync(cancellationToken);
        }
        catch (PermissionDeniedException ex)
        {
            return new SessionCheck(SessionState.Ended, ex.Message);
        }
        catch (ServerUnavailableException)
        {
            return new SessionCheck(SessionState.Active);
        }
    }

    public Task RecordScreenLockedAsync(bool automatic, CancellationToken cancellationToken = default) => remote.RecordScreenLockedAsync(automatic, cancellationToken);

    public Task<LoginResult> UnlockScreenAsync(string secret, bool usePin, CancellationToken cancellationToken = default) =>
        remote.UnlockScreenAsync(secret, usePin, cancellationToken);

    public Task UnlockAccountWithApprovalAsync(string lockedUsername, string managerUsername, string managerPassword, string? reason,
        CancellationToken cancellationToken = default) => remote.UnlockAccountWithApprovalAsync(lockedUsername, managerUsername, managerPassword, reason, cancellationToken);

    public Task<AuthenticatedUser?> ResolveApiSessionAsync(string? token, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Only the server resolves API sessions.");

    private LoginResult Keep(LoginResult result)
    {
        if (result.Succeeded && result.SessionToken is { Length: > 0 } token)
        {
            connection.Token = token;
        }

        return result with { SessionToken = null };
    }
}

/// <summary>Registering this computer stores the key the server issued (it is never shown).</summary>
public sealed class NetworkTerminalService(ITerminalService remote, ApiConnection connection, Action<string>? saveTerminalKey) : ITerminalService
{
    public Task<CountersOverview> GetOverviewAsync(CancellationToken cancellationToken = default) => remote.GetOverviewAsync(cancellationToken);

    public Task<Guid> AddCounterAsync(Guid branchId, string name, CancellationToken cancellationToken = default) =>
        remote.AddCounterAsync(branchId, name, cancellationToken);

    public Task RenameCounterAsync(Guid counterId, string name, CancellationToken cancellationToken = default) =>
        remote.RenameCounterAsync(counterId, name, cancellationToken);

    public Task SetCounterActiveAsync(Guid counterId, bool active, CancellationToken cancellationToken = default) =>
        remote.SetCounterActiveAsync(counterId, active, cancellationToken);

    public async Task<TerminalRegistration> RegisterThisComputerAsync(Guid counterId, CancellationToken cancellationToken = default)
    {
        var registration = await remote.RegisterThisComputerAsync(counterId, cancellationToken);
        if (registration.Key is { Length: > 0 } key)
        {
            saveTerminalKey?.Invoke(key);
            connection.TerminalKey = key;
        }

        return registration with { Key = null };
    }

    public Task AssignComputerAsync(Guid terminalId, Guid branchId, Guid? counterId, CancellationToken cancellationToken = default) =>
        remote.AssignComputerAsync(terminalId, branchId, counterId, cancellationToken);

    public Task SetComputerActiveAsync(Guid terminalId, bool active, CancellationToken cancellationToken = default) =>
        remote.SetComputerActiveAsync(terminalId, active, cancellationToken);
}

/// <summary>In network mode the central database is restored on the server by its administrator (RECOVERY.md), never from a till.</summary>
public sealed class NetworkRestoreService : IRestoreService
{
    public const string Message = "In network mode the shop's database is restored on the server by the person who looks after it (see the recovery guide). It cannot be restored from this computer.";

    public Task<RestorePreview> InspectAsync(string path, string? backupPassword, CancellationToken cancellationToken = default) =>
        throw new AppValidationException(Message);

    public Task<RestoreResult> RestoreAsync(RestoreRequest request, CancellationToken cancellationToken = default) => throw new AppValidationException(Message);

    public Task<string?> ReviewInterruptedRestoreAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;

namespace Apex.SolePOS.Api;

/// <summary>
/// The user of the current request; null until a valid bearer token is presented. A singleton (the database factory
/// that stamps audit fields is one) whose value lives in the request's own async flow, so concurrent requests never
/// see each other's user.
/// </summary>
public sealed class RequestUserContext : IUserContext
{
    private readonly AsyncLocal<AuthenticatedUser?> _current = new();

    public AuthenticatedUser? CurrentUser
    {
        get => _current.Value;
        set => _current.Value = value;
    }
}

public sealed record SignInRequest(string? Username, string? Password);

public sealed record UserResponse(Guid Id, string Username, string DisplayName, string Roles, bool MustChangePassword, IReadOnlyList<string> Permissions)
{
    public static UserResponse From(AuthenticatedUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new UserResponse(user.UserId, user.Username, user.DisplayName, user.RoleName, user.MustChangePassword,
            [.. user.Permissions.Order(StringComparer.Ordinal)]);
    }
}

public sealed record SignInResponse(string Token, DateTime ExpiresAtUtc, UserResponse User);

/// <summary>
/// Reads "Authorization: Bearer &lt;token&gt;" and resolves the session with the permissions stored now. A token that is
/// unknown, ended or expired is refused with 401 at once; requests without a token continue as anonymous (the
/// application services refuse protected work).
/// </summary>
public sealed class ApiAuthentication(RequestDelegate next)
{
    private const string Scheme = "Bearer ";

    /// <summary>HttpContext item telling the outer error handler that the request carried a valid session.</summary>
    public const string SignedInKey = "apex.signed-in";

    public async Task InvokeAsync(HttpContext context, RequestUserContext userContext, AuthenticationService authentication)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(userContext);
        ArgumentNullException.ThrowIfNull(authentication);
        userContext.CurrentUser = null;
        var header = context.Request.Headers.Authorization.ToString();
        if (header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            userContext.CurrentUser = await authentication.ResolveApiSessionAsync(header[Scheme.Length..].Trim(), context.RequestAborted);
            context.Items[SignedInKey] = userContext.CurrentUser is not null;
            if (userContext.CurrentUser is null)
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await ApiErrors.Problem(StatusCodes.Status401Unauthorized, "Your session has ended or expired. Please sign in again.")
                    .ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }
}

/// <summary>Turns the application's exceptions into HTTP answers with a plain-language message (never internals).</summary>
public sealed class ApiErrors(RequestDelegate next, ILogger<ApiErrors> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            await next(context);
        }
        catch (PermissionDeniedException ex)
        {
            var signedIn = context.Items.TryGetValue(ApiAuthentication.SignedInKey, out var value) && value is true;
            var status = signedIn ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
            await Problem(status, ex.Message).ExecuteAsync(context);
        }
        catch (AppValidationException ex)
        {
            await Problem(StatusCodes.Status400BadRequest, ex.Message).ExecuteAsync(context);
        }
        catch (NotFoundException ex)
        {
            await Problem(StatusCodes.Status404NotFound, ex.Message).ExecuteAsync(context);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Unhandled API error on {Path}", context.Request.Path);
            await Problem(StatusCodes.Status500InternalServerError, "Something went wrong. The details were written to the log.").ExecuteAsync(context);
        }
    }

    public static IResult Problem(int status, string message) => Results.Json(new { error = message }, statusCode: status);
}

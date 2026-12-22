using Apex.SolePOS.Api;
using Apex.SolePOS.Application;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Infrastructure;
using Apex.SolePOS.Infrastructure.Environment;
using Apex.SolePOS.Persistence;
using Apex.SolePOS.Persistence.PostgreSql;
using Serilog;

// Network deployment API. It authenticates staff with bearer tokens (POST /api/auth/sign-in) and exposes the user
// list, roles and the caller's own identity. Every endpoint goes through the same application services as the
// desktop, so the same permission checks apply; the permissions are read from the database on every request, so a
// change of roles or permissions (which also ends the user's sessions) takes effect at once. By default the API
// listens on localhost only (see appsettings.json). For network use it must be given an https:// endpoint with a
// certificate: NetworkSecurity refuses to start with plain HTTP on a network address, or with an unencrypted
// connection to a PostgreSQL server on another computer.

var builder = WebApplication.CreateBuilder(args);
var unsafeSetup = NetworkSecurity.Check(builder.Configuration);
if (unsafeSetup.Count > 0)
{
    throw new InvalidOperationException("The API will not start in an unsafe network setup: " + string.Join(" ", unsafeSetup));
}

var paths = new AppPaths(builder.Configuration["Storage:DataRoot"]);
paths.EnsureCreated();

builder.Host.UseSerilog((context, configuration) => configuration
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .Enrich.With<Apex.SolePOS.Infrastructure.Security.SensitiveLogRedactor>()
    .WriteTo.Console()
    .WriteTo.File(Path.Combine(paths.LogsDirectory, "api-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30));

// The signed-in user of each request (set from the bearer token by ApiAuthentication).
builder.Services.AddSingleton<RequestUserContext>();
builder.Services.AddSingleton<IUserContext>(sp => sp.GetRequiredService<RequestUserContext>());
builder.Services.AddApplication(builder.Configuration["Regional:TimeZone"]);
builder.Services.AddInfrastructure(paths);

// Database: the local SQLite file by default. A network installation sets Database:Provider to "PostgreSql" and
// supplies ConnectionStrings:Apex through the environment (ConnectionStrings__Apex) or user secrets, never in this
// repository.
var provider = builder.Configuration["Database:Provider"] ?? "Sqlite";
if (provider.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase))
{
    var connectionString = builder.Configuration.GetConnectionString("Apex")
        ?? throw new InvalidOperationException("Database:Provider is PostgreSql but no ConnectionStrings:Apex is configured.");
    builder.Services.AddPostgreSqlPersistence(connectionString);
}
else if (provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSqlitePersistence(paths.DatabaseFile);
}
else
{
    throw new InvalidOperationException($"Unknown Database:Provider '{provider}'. Use Sqlite or PostgreSql.");
}

var app = builder.Build();
await app.Services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts(); // sent only over HTTPS: browsers then refuse plain HTTP to this host
}

app.UseSerilogRequestLogging();
app.UseMiddleware<ApiErrors>();
app.UseMiddleware<ApiAuthentication>();

app.MapGet("/health", async (IAppDbContextFactory dbFactory, CancellationToken ct) =>
{
    await using var db = dbFactory.CreateDbContext();
    var canConnect = await db.Database.CanConnectAsync(ct);
    return canConnect
        ? Results.Ok(new { status = "Healthy", database = "Connected" })
        : Results.Json(new { status = "Unhealthy", database = "Unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapGet("/api/version", () => Results.Ok(new
{
    engine = ProductInfo.EngineName,
    version = ProductInfo.Version,
    developer = ProductInfo.DeveloperName,
}));

app.MapPost("/api/auth/sign-in", async (SignInRequest request, HttpContext http, AuthenticationService auth, CancellationToken ct) =>
{
    var client = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    var result = await auth.LoginForApiAsync(request.Username ?? string.Empty, request.Password ?? string.Empty, client, ct);
    return result.Status switch
    {
        LoginStatus.Success => Results.Ok(new SignInResponse(result.SessionToken!, result.ExpiresAtUtc!.Value, UserResponse.From(result.User!))),
        LoginStatus.RateLimited => ApiErrors.Problem(StatusCodes.Status429TooManyRequests, result.Message),
        _ => ApiErrors.Problem(StatusCodes.Status401Unauthorized, result.Message),
    };
});

app.MapPost("/api/auth/sign-out", async (IUserContext user, AuthenticationService auth, CancellationToken ct) =>
{
    user.DemandAuthenticated();
    await auth.LogoutAsync(ct);
    return Results.NoContent();
});

app.MapGet("/api/me", (IUserContext user) => Results.Ok(UserResponse.From(user.DemandAuthenticated())));
app.MapGet("/api/users", async (UserManagementService users, CancellationToken ct) => Results.Ok(await users.GetUsersAsync(ct)));
app.MapGet("/api/users/{id:guid}", async (Guid id, UserManagementService users, CancellationToken ct) => Results.Ok(await users.GetUserAsync(id, ct)));
app.MapGet("/api/roles", async (UserManagementService users, CancellationToken ct) => Results.Ok(await users.GetRolesAsync(ct)));
app.MapGet("/api/sessions", async (UserManagementService users, CancellationToken ct) => Results.Ok(await users.GetOpenSessionsAsync(null, ct)));
app.MapDelete("/api/sessions/{id:guid}", async (Guid id, UserManagementService users, CancellationToken ct) =>
{
    await users.TerminateSessionAsync(id, ct);
    return Results.NoContent();
});

await app.RunAsync();

/// <summary>The API's entry point (public so the integration tests can host it in memory).</summary>
public partial class Program;

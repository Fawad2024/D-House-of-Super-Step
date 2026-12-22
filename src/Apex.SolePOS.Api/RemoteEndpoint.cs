using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Network;
using Apex.SolePOS.Application.Remote;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Api;

/// <summary>
/// The single door desktops in network mode use: POST /api/rpc/{contract}/{method} runs one method of an application
/// service contract (IProductService, ISaleService, …) for the signed-in user. Only the contracts in
/// <see cref="ServiceContracts"/> are reachable; methods kept for the server are refused; everything except the
/// sign-in screen's calls needs a session token. The services check each permission exactly as on a standalone PC.
/// </summary>
public static class RemoteEndpoint
{
    public const string Route = "/api/rpc";

    public static void MapRemoteServices(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapPost(Route + "/{contract}/{method}", InvokeAsync).DisableAntiforgery();
    }

    private static async Task InvokeAsync(string contract, string method, HttpContext http, IUserContext user, ILogger<RemoteCall> logger)
    {
        var type = ServiceContracts.Find(contract);
        var target = type is null ? null : RemoteMethods.Find(type, method);
        if (target is null || RemoteMethods.IsServerOnly(target))
        {
            await WriteFaultAsync(http, StatusCodes.Status404NotFound, new RemoteFault(nameof(NotFoundException), "This operation is not available over the network."));
            return;
        }

        if (user.CurrentUser is null && !RemoteMethods.AllowsAnonymous(target))
        {
            await WriteFaultAsync(http, StatusCodes.Status401Unauthorized, new RemoteFault(RemoteFault.SignedOut, "Please sign in again."));
            return;
        }

        object?[] arguments;
        MemoryStream? output = null;
        try
        {
            (arguments, output) = await ReadArgumentsAsync(http, target);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidDataException)
        {
            logger.LogWarning(ex, "Unreadable network call {Contract}.{Method}", contract, method);
            await WriteFaultAsync(http, StatusCodes.Status400BadRequest, new RemoteFault(nameof(AppValidationException), "The request could not be read."));
            return;
        }

        try
        {
            var service = http.RequestServices.GetRequiredService(type!);
            var result = await InvokeTargetAsync(target, service, arguments);
            using var answer = Answer(target, result, output);
            http.Response.ContentType = "application/json";
            http.Response.ContentLength = answer.Length;
            await http.Response.Body.WriteAsync(answer.GetBuffer().AsMemory(0, (int)answer.Length), http.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            var fault = RemoteFault.From(ex);
            var status = fault.Kind switch
            {
                RemoteFault.Unexpected => StatusCodes.Status500InternalServerError,
                nameof(PermissionDeniedException) => StatusCodes.Status403Forbidden,
                nameof(NotFoundException) => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status400BadRequest,
            };
            if (status == StatusCodes.Status500InternalServerError)
            {
                logger.LogError(ex, "Network call {Contract}.{Method} failed", contract, method);
            }

            if (!http.Response.HasStarted)
            {
                await WriteFaultAsync(http, status, fault);
            }
        }
        finally
        {
            if (output is not null)
            {
                await output.DisposeAsync();
            }

            foreach (var stream in arguments.OfType<Stream>())
            {
                await stream.DisposeAsync();
            }
        }
    }

    /// <summary>The answer, built in memory first: {"r": result, "o": file written by the method}.</summary>
    private static MemoryStream Answer(MethodInfo target, object? result, MemoryStream? output)
    {
        var answer = new MemoryStream();
        using var writer = new Utf8JsonWriter(answer);
        writer.WriteStartObject();
        if (RemoteMethods.ResultType(target) is { } resultType)
        {
            writer.WritePropertyName("r");
            JsonSerializer.Serialize(writer, result, resultType, RemoteJson.Options);
        }

        if (output is not null)
        {
            writer.WriteBase64String("o", output.ToArray());
        }

        writer.WriteEndObject();
        writer.Flush();
        return answer;
    }

    private static async Task<(object?[] Arguments, MemoryStream? Output)> ReadArgumentsAsync(HttpContext http, MethodInfo target)
    {
        using var document = await JsonDocument.ParseAsync(http.Request.Body, new JsonDocumentOptions { MaxDepth = 64 }, http.RequestAborted);
        var parameters = target.GetParameters();
        if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() != parameters.Length)
        {
            throw new JsonException("Wrong number of arguments.");
        }

        var arguments = new object?[parameters.Length];
        MemoryStream? output = null;
        var index = 0;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var type = parameters[index].ParameterType;
            if (type == typeof(CancellationToken))
            {
                arguments[index] = http.RequestAborted;
            }
            else if (type == typeof(Stream))
            {
                if (RemoteMethods.IsInputStream(target))
                {
                    arguments[index] = new MemoryStream(element.ValueKind == JsonValueKind.String ? element.GetBytesFromBase64() : [], writable: false);
                }
                else
                {
                    output = new MemoryStream();
                    arguments[index] = output;
                }
            }
            else
            {
                arguments[index] = element.Deserialize(type, RemoteJson.Options);
            }

            index++;
        }

        return (arguments, output);
    }

    private static async Task<object?> InvokeTargetAsync(MethodInfo target, object service, object?[] arguments)
    {
        object? returned;
        try
        {
            returned = target.Invoke(service, arguments);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }

        if (returned is not Task task)
        {
            return returned;
        }

        await task;
        return task.GetType().IsGenericType ? task.GetType().GetProperty(nameof(Task<object>.Result))!.GetValue(task) : null;
    }

    private static async Task WriteFaultAsync(HttpContext http, int status, RemoteFault fault)
    {
        http.Response.StatusCode = status;
        await http.Response.WriteAsJsonAsync(new { fault }, RemoteJson.Options, http.RequestAborted);
    }

    /// <summary>Logger category of network calls.</summary>
    public sealed class RemoteCall;
}

/// <summary>
/// Runs each request as the desktop computer that sent it (header X-Apex-Workstation). The computer is trusted only
/// when it also sends the key it got when it was registered (X-Apex-Terminal-Key) and its terminal is switched on;
/// otherwise it works as an unregistered computer: default branch, no counter. Trusted computers' "last seen" time is
/// kept for the Counters and computers page.
/// </summary>
public sealed class WorkstationIdentity(RequestDelegate next)
{
    public const string WorkstationHeader = "X-Apex-Workstation";
    public const string TerminalKeyHeader = "X-Apex-Terminal-Key";

    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);
    private static readonly ConcurrentDictionary<string, (bool Trusted, Guid? TerminalId, DateTime Until)> Verified = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Guid, DateTime> Touched = new();

    public async Task InvokeAsync(HttpContext context, IAppDbContextFactory dbFactory, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(dbFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        var name = context.Request.Headers[WorkstationHeader].ToString().Trim();
        if (name.Length == 0 || name.Length > Workstation.MaxNameLength || name.Any(char.IsControl))
        {
            await next(context);
            return;
        }

        var key = context.Request.Headers[TerminalKeyHeader].ToString();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var (trusted, terminalId) = await VerifyAsync(dbFactory, name, key, now, context.RequestAborted);
        if (trusted && terminalId is { } id && (!Touched.TryGetValue(id, out var last) || now - last >= TouchInterval))
        {
            Touched[id] = now;
            await using var db = dbFactory.CreateDbContext();
            if (await db.Terminals.SingleOrDefaultAsync(t => t.Id == id, context.RequestAborted) is { } terminal)
            {
                terminal.Touch(now);
                await db.SaveChangesAsync(context.RequestAborted);
            }
        }

        using (Workstation.Use(name, trusted))
        {
            await next(context);
        }
    }

    /// <summary>Forgets verified keys, so a computer switched off or registered again is checked at once.</summary>
    public static void ForgetVerifiedKeys() => Verified.Clear();

    private static async Task<(bool Trusted, Guid? TerminalId)> VerifyAsync(IAppDbContextFactory dbFactory, string name, string key, DateTime now,
        CancellationToken cancellationToken)
    {
        if (key.Length == 0)
        {
            return (false, null);
        }

        var cacheKey = $"{Check.NormalizeKey(name)}\n{TerminalService.HashKey(key)}";
        if (Verified.TryGetValue(cacheKey, out var cached) && cached.Until > now)
        {
            return (cached.Trusted, cached.TerminalId);
        }

        await using var db = dbFactory.CreateDbContext();
        var machine = Check.NormalizeKey(name);
        var terminal = await db.Terminals.AsNoTracking().Where(t => t.NormalizedMachineName == machine && t.IsActive)
            .Select(t => new { t.Id, t.KeyHash }).SingleOrDefaultAsync(cancellationToken);
        var trusted = terminal is not null && TerminalService.KeyMatches(key, terminal.KeyHash);
        Verified[cacheKey] = (trusted, terminal?.Id, now + CacheTime);
        return (trusted, trusted ? terminal!.Id : null);
    }
}

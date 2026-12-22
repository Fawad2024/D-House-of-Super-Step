using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Apex.SolePOS.Application.Remote;

namespace Apex.SolePOS.Infrastructure.Network;

/// <summary>
/// Stands in for an application service on a desktop in network mode: each call of the interface is sent to the API,
/// where the real service runs for the signed-in person, and the result (or the same error) comes back. Files that the
/// service writes (exports) arrive with the answer and are written into the stream the screen passed.
/// </summary>
public class RemoteServiceProxy : DispatchProxy
{
    private static readonly ConcurrentDictionary<MethodInfo, Plan> Plans = new();
    private static readonly MethodInfo TypedCall = typeof(RemoteServiceProxy).GetMethod(nameof(CallTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private ApiConnection _connection = null!;
    private Type _contract = null!;

    /// <summary>A proxy for <paramref name="contract"/> (one of <see cref="ServiceContracts"/>).</summary>
    public static object Create(Type contract, ApiConnection connection)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(connection);
        var proxy = (RemoteServiceProxy)DispatchProxy.Create(contract, typeof(RemoteServiceProxy));
        proxy._connection = connection;
        proxy._contract = contract;
        return proxy;
    }

    public static T Create<T>(ApiConnection connection) where T : class => (T)Create(typeof(T), connection);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        args ??= [];
        var plan = Plans.GetOrAdd(targetMethod, m => new Plan(m));
        if (plan.ReturnsTask)
        {
            return plan.ResultType is null ? CallAsync(plan, args) : plan.Typed!.Invoke(this, [plan, args]);
        }

        // Synchronous members (a few properties and lookups): run off the UI thread and wait.
        return Task.Run(() => CallAsync(plan, args, returnValue: true)).GetAwaiter().GetResult();
    }

    private async Task<T> CallTypedAsync<T>(Plan plan, object?[] args) => (T)(await CallAsync(plan, args, returnValue: true).ConfigureAwait(false))!;

    private async Task<object?> CallAsync(Plan plan, object?[] args, bool returnValue = false)
    {
        var cancellationToken = plan.TokenIndex is { } t && args[t] is CancellationToken token ? token : CancellationToken.None;
        var body = Serialize(plan, args);
        var (result, output) = await _connection.CallAsync(_contract.Name, plan.WireName, body, plan.ChangesData, cancellationToken).ConfigureAwait(false);
        if (plan.StreamIndex is { } s && !plan.InputStream && output is not null && args[s] is Stream destination)
        {
            await destination.WriteAsync(output, cancellationToken).ConfigureAwait(false);
        }

        if (!returnValue || plan.ResultType is null)
        {
            return null;
        }

        return result is { } element ? element.Deserialize(plan.ResultType, RemoteJson.Options) : null;
    }

    private static byte[] Serialize(Plan plan, object?[] args)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            for (var i = 0; i < plan.Parameters.Length; i++)
            {
                var type = plan.Parameters[i].ParameterType;
                if (type == typeof(CancellationToken) || (type == typeof(Stream) && !plan.InputStream))
                {
                    writer.WriteNullValue();
                }
                else if (type == typeof(Stream))
                {
                    if (args[i] is Stream source)
                    {
                        using var copy = new MemoryStream();
                        source.CopyTo(copy);
                        writer.WriteBase64StringValue(copy.ToArray());
                    }
                    else
                    {
                        writer.WriteNullValue();
                    }
                }
                else
                {
                    JsonSerializer.Serialize(writer, args[i], type, RemoteJson.Options);
                }
            }

            writer.WriteEndArray();
        }

        return buffer.ToArray();
    }

    private sealed class Plan
    {
        private static readonly string[] ReadingPrefixes = ["Get", "Find", "Search", "Lookup", "Check", "Is", "Run", "Prepare", "Read", "For", "Suggest"];

        public Plan(MethodInfo method)
        {
            Parameters = method.GetParameters();
            WireName = RemoteMethods.WireName(method);
            ReturnsTask = typeof(Task).IsAssignableFrom(method.ReturnType);
            ResultType = RemoteMethods.ResultType(method);
            TokenIndex = Array.FindIndex(Parameters, p => p.ParameterType == typeof(CancellationToken)) is var t and >= 0 ? t : null;
            StreamIndex = Array.FindIndex(Parameters, p => p.ParameterType == typeof(Stream)) is var s and >= 0 ? s : null;
            InputStream = RemoteMethods.IsInputStream(method);
            ChangesData = !ReadingPrefixes.Any(p => method.Name.StartsWith(p, StringComparison.Ordinal)) && !method.IsSpecialName;
            Typed = ReturnsTask && ResultType is not null ? TypedCall.MakeGenericMethod(ResultType) : null;
        }

        public ParameterInfo[] Parameters { get; }
        public string WireName { get; }
        public bool ReturnsTask { get; }
        public Type? ResultType { get; }
        public int? TokenIndex { get; }
        public int? StreamIndex { get; }
        public bool InputStream { get; }
        public bool ChangesData { get; }
        public MethodInfo? Typed { get; }
    }
}

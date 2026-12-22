using System.Collections;
using System.Reflection;
using System.Text.Json;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Remote;
using Apex.SolePOS.Application.Inventory;

namespace Apex.SolePOS.UnitTests;

/// <summary>
/// Network mode sends every argument and result of the service interfaces as JSON. These tests walk all those types
/// and fail on anything JSON cannot carry back exactly (object values, abstract types, values only settable privately,
/// constructors whose parameters match no property).
/// </summary>
public sealed class RemoteContractTests
{
    private static readonly HashSet<Type> Simple =
    [
        typeof(string), typeof(decimal), typeof(Guid), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly),
        typeof(TimeSpan), typeof(Uri), typeof(byte[]), typeof(bool), typeof(int), typeof(long), typeof(short), typeof(byte), typeof(double),
    ];

    /// <summary>Collection interfaces System.Text.Json fills (or RemoteJson does: read-only sets).</summary>
    private static readonly HashSet<Type> ReadableCollections =
    [
        typeof(IEnumerable<>), typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>), typeof(IList<>), typeof(ICollection<>),
        typeof(IReadOnlyDictionary<,>), typeof(IDictionary<,>), typeof(IReadOnlySet<>), typeof(ISet<>),
    ];

    internal static IEnumerable<Type> SignatureTypes()
    {
        foreach (var (contract, _) in ServiceContracts.All)
        {
            foreach (var method in contract.GetMethods())
            {
                foreach (var parameter in method.GetParameters())
                {
                    if (parameter.ParameterType != typeof(CancellationToken) && parameter.ParameterType != typeof(Stream))
                    {
                        yield return parameter.ParameterType;
                    }
                }

                var result = method.ReturnType;
                if (result.IsGenericType && result.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    yield return result.GetGenericArguments()[0];
                }
                else if (result != typeof(Task) && result != typeof(void))
                {
                    yield return result;
                }
            }
        }
    }

    internal static List<string> Problems()
    {
        var problems = new List<string>();
        var seen = new HashSet<Type>();
        var queue = new Queue<(Type Type, string Path)>(SignatureTypes().Distinct().Select(t => (t, t.Name)));
        while (queue.Count > 0)
        {
            var (type, path) = queue.Dequeue();
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (!seen.Add(type) || type.IsPrimitive || type.IsEnum || Simple.Contains(type))
            {
                continue;
            }

            if (type == typeof(object))
            {
                // Report cells: RemoteJson writes each with its type (see the round-trip test below).
                continue;
            }

            if (type.IsArray)
            {
                queue.Enqueue((type.GetElementType()!, path + "[]"));
                continue;
            }

            if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
            {
                if (type.IsInterface && !ReadableCollections.Contains(type.GetGenericTypeDefinition()))
                {
                    problems.Add($"{path}: JSON cannot create a {type.Name}");
                }

                foreach (var argument in type.GetGenericArguments())
                {
                    queue.Enqueue((argument, $"{path}<{argument.Name}>"));
                }

                continue;
            }

            if (type.IsGenericType && type.FullName!.StartsWith("System.ValueTuple", StringComparison.Ordinal))
            {
                // RemoteJson includes fields, so a tuple travels as {"Item1":…}: only its parts need checking.
                foreach (var argument in type.GetGenericArguments())
                {
                    queue.Enqueue((argument, $"{path}<{argument.Name}>"));
                }

                continue;
            }

            if (type.IsInterface || type.IsAbstract)
            {
                problems.Add($"{path}: abstract type {type.Name}");
                continue;
            }

            var constructors = type.GetConstructors();
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0).ToList();
            ConstructorInfo? used = null;
            if (!type.IsValueType && constructors.Length == 0)
            {
                problems.Add($"{path}: {type.Name} has no public constructor");
            }
            else if (constructors.Length > 1 && constructors.All(c => c.GetParameters().Length > 0)
                     && !constructors.Any(c => c.GetCustomAttributes().Any(a => a.GetType().Name == "JsonConstructorAttribute")))
            {
                problems.Add($"{path}: {type.Name} has several constructors");
            }
            else
            {
                used = constructors.FirstOrDefault(c => c.GetCustomAttributes().Any(a => a.GetType().Name == "JsonConstructorAttribute"))
                       ?? constructors.FirstOrDefault(c => c.GetParameters().Length == 0) ?? constructors.FirstOrDefault();
            }

            var byConstructor = (used?.GetParameters() ?? []).Select(p => p.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in byConstructor.Where(n => !properties.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))))
            {
                problems.Add($"{path}: constructor parameter '{name}' of {type.Name} matches no property");
            }

            foreach (var property in properties)
            {
                var autoProperty = type.GetField($"<{property.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic) is not null;
                var settable = property.SetMethod is { IsPublic: true };
                if (autoProperty && !settable && !byConstructor.Contains(property.Name))
                {
                    problems.Add($"{path}.{property.Name}: {type.Name}.{property.Name} cannot be set when reading the JSON");
                }

                if (autoProperty || settable)
                {
                    queue.Enqueue((property.PropertyType, $"{path}.{property.Name}"));
                }
            }
        }

        return problems;
    }

    [Fact]
    public void Every_service_has_a_contract_the_desktop_can_call_remotely()
    {
        Assert.True(ServiceContracts.All.Count >= 55, $"only {ServiceContracts.All.Count} contracts");
        Assert.All(ServiceContracts.All, p => Assert.True(p.Contract.IsAssignableFrom(p.Implementation)));
    }

    [Fact]
    public void Every_value_crossing_the_network_survives_json()
    {
        var problems = Problems();
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Each_method_has_one_wire_name_and_the_special_lists_name_real_methods()
    {
        foreach (var (contract, _) in ServiceContracts.All)
        {
            var names = contract.GetMethods().Select(RemoteMethods.WireName).ToList();
            Assert.True(names.Count == names.Distinct().Count(), $"{contract.Name} has two methods with the same name and number of parameters");
            Assert.Same(contract, ServiceContracts.Find(contract.Name));
        }

        var methods = ServiceContracts.All.SelectMany(c => c.Contract.GetMethods()).ToList();
        Assert.Equal(9, methods.Count(RemoteMethods.AllowsAnonymous));
        Assert.Equal(8, methods.Count(RemoteMethods.IsServerOnly));
        Assert.DoesNotContain(methods, m => RemoteMethods.AllowsAnonymous(m) && RemoteMethods.IsServerOnly(m));
        Assert.Null(ServiceContracts.Find("IAppDbContextFactory"));
    }

    [Fact]
    public void Report_cells_and_tuples_come_back_with_their_exact_types()
    {
        var table = new ReportTable("Sales", "December 2026",
            [new ReportColumn("Article", ReportColumnKind.Text), new ReportColumn("Total", ReportColumnKind.Money)],
            [["1056", 4_500.10m], [null, 3], ["x", new DateOnly(2026, 12, 22)], [true, new DateTime(2026, 12, 22, 5, 0, 0, DateTimeKind.Utc)], [Guid.Empty, 2.5d]],
            ["Total", 9_000.20m]);
        var back = JsonSerializer.Deserialize<ReportTable>(JsonSerializer.Serialize(table, RemoteJson.Options), RemoteJson.Options)!;
        Assert.Equal(4_500.10m, Assert.IsType<decimal>(back.Rows[0][1]));
        Assert.Null(back.Rows[1][0]);
        Assert.Equal(3, Assert.IsType<int>(back.Rows[1][1]));
        Assert.Equal(new DateOnly(2026, 12, 22), Assert.IsType<DateOnly>(back.Rows[2][1]));
        Assert.Equal(DateTimeKind.Utc, Assert.IsType<DateTime>(back.Rows[3][1]).Kind);
        Assert.IsType<bool>(back.Rows[3][0]);
        Assert.IsType<Guid>(back.Rows[4][0]);
        Assert.Equal(9_000.20m, Assert.IsType<decimal>(back.Totals![1]));

        (Guid Id, string Name) pair = (Guid.CreateVersion7(), "Heels");
        Assert.Equal(pair, JsonSerializer.Deserialize<(Guid, string)>(JsonSerializer.Serialize(pair, RemoteJson.Options), RemoteJson.Options));
    }

    [Fact]
    public void Server_errors_come_back_as_the_same_exceptions_without_internal_details()
    {
        var approval = RemoteFault.From(new ManagerApprovalRequiredException("Needs a manager.", "sales.discount")).ToException();
        Assert.Equal("sales.discount", Assert.IsType<ManagerApprovalRequiredException>(approval).Permission);
        var denied = RemoteFault.From(new PermissionDeniedException("No.") { Permission = "users.view" }).ToException();
        Assert.Equal("users.view", Assert.IsType<PermissionDeniedException>(denied).Permission);
        Assert.IsType<BillChangedException>(RemoteFault.From(new BillChangedException("Changed.")).ToException());
        Assert.IsType<AppValidationException>(RemoteFault.From(new AppValidationException("Bad.")).ToException());
        Assert.IsType<NotFoundException>(RemoteFault.From(new NotFoundException("Gone.")).ToException());

        var crash = RemoteFault.From(new InvalidOperationException("Connection string Host=db;Password=secret"));
        Assert.Equal(RemoteFault.Unexpected, crash.Kind);
        Assert.DoesNotContain("secret", crash.Message, StringComparison.Ordinal);
        Assert.IsType<RemoteServerException>(crash.ToException());
    }
}

namespace Apex.SolePOS.Application.Remote;

/// <summary>
/// The application services the desktop uses, each with its interface (IProductService for ProductService, …). In
/// network mode these interfaces are the only things the API lets a desktop call; nothing else is reachable.
/// </summary>
public static class ServiceContracts
{
    public static IReadOnlyList<(Type Contract, Type Implementation)> All { get; } =
    [
        .. typeof(ServiceContracts).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } && t.Name.EndsWith("Service", StringComparison.Ordinal))
            .Select(t => (Contract: t.GetInterface("I" + t.Name), Implementation: t))
            .Where(p => p.Contract is not null && p.Contract.Namespace == p.Implementation.Namespace)
            .Select(p => (p.Contract!, p.Implementation))
            .OrderBy(p => p.Item1.Name, StringComparer.Ordinal),
    ];

    private static readonly Dictionary<string, Type> ByName = All.ToDictionary(p => p.Contract.Name, p => p.Contract, StringComparer.Ordinal);

    /// <summary>The contract with this interface name (e.g. "IProductService"), or null.</summary>
    public static Type? Find(string name) => ByName.GetValueOrDefault(name);
}

using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Identity;

public sealed class Role : AuditableEntity
{
    public const int NameMaxLength = 50;
    public const int DescriptionMaxLength = 300;

    private readonly List<RolePermission> _permissions = [];

    private Role()
    {
        Name = string.Empty;
        NormalizedName = string.Empty;
        Description = string.Empty;
    }

    public Role(string name, string description, bool isSystem)
    {
        Name = ValidateName(name);
        NormalizedName = Normalize(Name);
        Description = ValidateDescription(description);
        IsSystem = isSystem;
    }

    public string Name { get; private set; }
    public string NormalizedName { get; private set; }
    public string Description { get; private set; }
    public bool IsSystem { get; private set; }
    public IReadOnlyCollection<RolePermission> Permissions => _permissions;

    /// <summary>The Owner role always holds every permission and cannot be edited.</summary>
    public bool IsOwner => SystemRoles.IsOwner(NormalizedName);

    public static string Normalize(string name) => name.Trim().ToUpperInvariant();

    public bool HasPermission(string permission) => _permissions.Any(p => p.Permission == permission);

    public IReadOnlySet<string> PermissionCodes => _permissions.Select(p => p.Permission).ToHashSet(StringComparer.Ordinal);

    public void Grant(string permission)
    {
        if (!Identity.Permissions.All.ContainsKey(permission))
        {
            throw new DomainException($"Unknown permission '{permission}'.");
        }

        if (!HasPermission(permission))
        {
            _permissions.Add(new RolePermission(Id, permission));
        }
    }

    public void Revoke(string permission)
    {
        if (IsOwner)
        {
            throw new DomainException("The Owner role always has every permission.");
        }

        _permissions.RemoveAll(p => p.Permission == permission);
    }

    /// <summary>Makes the role's permissions exactly <paramref name="permissions"/>.</summary>
    public void SetPermissions(IEnumerable<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var wanted = permissions.ToHashSet(StringComparer.Ordinal);
        if (IsOwner && wanted.Count != Identity.Permissions.All.Count)
        {
            throw new DomainException("The Owner role always has every permission.");
        }

        foreach (var code in wanted)
        {
            Grant(code);
        }

        _permissions.RemoveAll(p => !wanted.Contains(p.Permission));
    }

    /// <summary>Renames a custom role and changes its description. Built-in roles keep their name.</summary>
    public void Update(string name, string description)
    {
        var newName = ValidateName(name);
        if (IsSystem && Normalize(newName) != NormalizedName)
        {
            throw new DomainException("Built-in roles cannot be renamed. Create a custom role instead.");
        }

        Name = newName;
        NormalizedName = Normalize(newName);
        Description = ValidateDescription(description);
    }

    private static string ValidateName(string name) => Check.Required(name, NameMaxLength, "Role name");

    private static string ValidateDescription(string? description) => Check.Optional(description, DescriptionMaxLength, "Role description") ?? string.Empty;
}

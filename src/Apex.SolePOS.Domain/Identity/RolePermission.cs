namespace Apex.SolePOS.Domain.Identity;

public sealed class RolePermission
{
    private RolePermission()
    {
        Permission = string.Empty;
    }

    public RolePermission(Guid roleId, string permission)
    {
        RoleId = roleId;
        Permission = permission;
    }

    public Guid RoleId { get; private set; }
    public string Permission { get; private set; }
}

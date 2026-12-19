using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Inventory;

/// <summary>
/// A place where a branch keeps stock (the shop floor, a store room). Stock balances are per warehouse, so a branch's
/// stock is the sum of its warehouses. The first one is created during setup.
/// </summary>
public sealed class Warehouse : SoftDeletableEntity
{
    public const int NameMaxLength = 100;
    public const string DefaultName = "Main Store";

    private Warehouse()
    {
        Name = string.Empty;
        NormalizedName = string.Empty;
    }

    public Warehouse(Guid branchId, string name, bool isDefault)
    {
        BranchId = Check.Id(branchId, "branch");
        Name = string.Empty;
        NormalizedName = string.Empty;
        Rename(name);
        IsDefault = isDefault;
        IsActive = true;
    }

    public Guid BranchId { get; private set; }
    public string Name { get; private set; }
    public string NormalizedName { get; private set; }

    /// <summary>The branch's warehouse used when none is chosen (one per branch; enforced by a filtered unique index).</summary>
    public bool IsDefault { get; private set; }
    public bool IsActive { get; private set; }

    public static string Normalize(string name) => Check.NormalizeKey(name);

    public void Rename(string name)
    {
        Name = Check.Required(name, NameMaxLength, "Warehouse name");
        NormalizedName = Normalize(Name);
    }

    public void SetActive(bool active)
    {
        if (!active && IsDefault)
        {
            throw new DomainException("The main stock location cannot be switched off. Make another location the main one first.");
        }

        IsActive = active;
    }

    /// <summary>Makes this the branch's main location (the caller clears the old one first).</summary>
    public void SetDefault(bool isDefault)
    {
        if (isDefault && !IsActive)
        {
            throw new DomainException("Switch the location on before making it the main one.");
        }

        IsDefault = isDefault;
    }
}

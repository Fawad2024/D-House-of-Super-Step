namespace Apex.SolePOS.Domain.Common;

/// <summary>
/// Master data that is never physically deleted because documents refer to it (products, customers, suppliers…).
/// Removing it stamps <see cref="DeletedAtUtc"/>; such rows are hidden from normal queries but keep history intact.
/// Unique codes of deleted rows stay reserved: restore the old record instead of creating a new one.
/// </summary>
public interface ISoftDeletable
{
    DateTime? DeletedAtUtc { get; }
    Guid? DeletedByUserId { get; }
    void MarkDeleted(DateTime nowUtc, Guid? userId);
}

public abstract class SoftDeletableEntity : AuditableEntity, ISoftDeletable
{
    public DateTime? DeletedAtUtc { get; private set; }
    public Guid? DeletedByUserId { get; private set; }
    public bool IsDeleted => DeletedAtUtc is not null;

    public void MarkDeleted(DateTime nowUtc, Guid? userId)
    {
        DeletedAtUtc ??= nowUtc;
        DeletedByUserId ??= userId;
    }

    public void Restore()
    {
        DeletedAtUtc = null;
        DeletedByUserId = null;
    }
}

/// <summary>Named master data that belongs to an organization (brands, colours, categories…).</summary>
public abstract class NamedMasterEntity : SoftDeletableEntity
{
    public const int NameMaxLength = 100;

    protected NamedMasterEntity()
    {
        Name = string.Empty;
        NormalizedName = string.Empty;
    }

    protected NamedMasterEntity(Guid organizationId, string name)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Rename(name);
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public string Name { get; private set; }

    /// <summary>Upper-case, single-spaced form of the name, used to detect duplicates ("nike" = "NIKE").</summary>
    public string NormalizedName { get; private set; }
    public bool IsActive { get; private set; }

    public void Rename(string name)
    {
        Name = Check.Required(name, NameMaxLength, $"{GetType().Name} name");
        NormalizedName = Check.NormalizeKey(Name);
    }

    public void SetActive(bool active) => IsActive = active;
}

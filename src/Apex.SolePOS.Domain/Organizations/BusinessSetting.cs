using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Organizations;

/// <summary>
/// A business rule chosen by the owner (for example the maximum discount a cashier may give), for the whole
/// organization or for one branch (a branch value overrides the organization value). Technical, per-computer
/// settings live in <c>AppSetting</c> instead.
/// </summary>
public sealed class BusinessSetting : AuditableEntity
{
    public const int KeyMaxLength = 100;
    public const int ValueMaxLength = 2000;

    private BusinessSetting()
    {
        Key = string.Empty;
        Value = string.Empty;
    }

    public BusinessSetting(Guid organizationId, Guid? branchId, string key, string value)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        BranchId = Check.OptionalId(branchId);
        Key = Check.Required(key, KeyMaxLength, "Setting key").ToLowerInvariant();
        SetValue(value);
    }

    public Guid OrganizationId { get; private set; }

    /// <summary>Null for an organization-wide value.</summary>
    public Guid? BranchId { get; private set; }
    public string Key { get; private set; }
    public string Value { get; private set; }

    public void SetValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Value = value.Length > ValueMaxLength ? throw new DomainException($"A setting value must be at most {ValueMaxLength} characters.") : value;
    }
}

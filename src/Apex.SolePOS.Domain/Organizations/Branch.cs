using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Domain.Organizations;

/// <summary>
/// A shop location. Stock is held in the branch's warehouses; sales, returns and shifts belong to a branch.
/// The shop's contact details and receipt texts are per branch.
/// </summary>
public sealed class Branch : SoftDeletableEntity
{
    public const int CodeMaxLength = 10;
    public const string DefaultCode = "MAIN";

    private Branch()
    {
        Code = string.Empty;
        NormalizedCode = string.Empty;
        Name = string.Empty;
        Address = string.Empty;
        InvoicePrefix = BusinessProfile.DefaultInvoicePrefix;
    }

    public Branch(Guid organizationId, string code, BusinessDetails details, bool isDefault)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        SetCode(code);
        Update(details);
        IsDefault = isDefault;
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }

    /// <summary>Short code (for example MAIN), unique within the organization.</summary>
    public string Code { get; private set; }
    public string NormalizedCode { get; private set; }
    public string Name { get; private set; }
    public string Address { get; private set; }

    /// <summary>The shop's own telephone number (never invented: empty until the owner enters it).</summary>
    public string? Phone { get; private set; }
    public string? WhatsApp { get; private set; }
    public string? Email { get; private set; }

    /// <summary>Printed in front of every invoice number, e.g. "DH-" gives DH-000001.</summary>
    public string InvoicePrefix { get; private set; }
    public string? ExchangePolicy { get; private set; }
    public string? ReceiptFooter { get; private set; }

    /// <summary>The branch used when none is chosen (one per organization).</summary>
    public bool IsDefault { get; private set; }
    public bool IsActive { get; private set; }

    public void Update(BusinessDetails details)
    {
        var valid = BusinessProfile.Validate(details);
        Name = valid.BranchName;
        Address = valid.Address;
        Phone = valid.Phone;
        WhatsApp = valid.WhatsApp;
        Email = valid.Email;
        InvoicePrefix = valid.InvoicePrefix;
        ExchangePolicy = valid.ExchangePolicy;
        ReceiptFooter = valid.ReceiptFooter;
    }

    public void SetCode(string code)
    {
        Code = Check.Required(code, CodeMaxLength, "Branch code").ToUpperInvariant();
        NormalizedCode = Check.NormalizeKey(Code);
    }

    public void SetActive(bool active) => IsActive = active;

    /// <summary>The business details shown in Settings: the organization's plus this branch's.</summary>
    public static BusinessDetails ToDetails(Organization organization, Branch branch)
    {
        ArgumentNullException.ThrowIfNull(organization);
        ArgumentNullException.ThrowIfNull(branch);
        return new BusinessDetails(organization.Name, branch.Name, branch.Address, branch.Phone, branch.WhatsApp, branch.Email,
            organization.TaxStatus, organization.TaxNumber, organization.SalesTaxNumber, branch.ExchangePolicy, branch.ReceiptFooter,
            organization.FinancialYearStartMonth, branch.InvoicePrefix);
    }
}

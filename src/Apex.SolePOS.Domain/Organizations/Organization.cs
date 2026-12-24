using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Domain.Organizations;

/// <summary>
/// The business (the shop that uses this installation). It owns the master data (products, customers, suppliers, accounts) and its
/// branches. One database normally holds one organization; the schema keys master data by organization so that
/// article numbers and codes are unique within it.
/// </summary>
public sealed class Organization : AuditableEntity
{
    private Organization()
    {
        Name = string.Empty;
        Address = string.Empty;
        CurrencyCode = Money.CurrencyCode;
    }

    public Organization(BusinessDetails details)
        : this()
    {
        Update(details);
    }

    public string Name { get; private set; }

    /// <summary>Registered address of the business (each branch has its own address too).</summary>
    public string Address { get; private set; }
    public TaxRegistrationStatus TaxStatus { get; private set; }

    /// <summary>National Tax Number (NTN).</summary>
    public string? TaxNumber { get; private set; }

    /// <summary>Sales Tax Registration Number (STRN).</summary>
    public string? SalesTaxNumber { get; private set; }
    public string CurrencyCode { get; private set; }

    /// <summary>Month (1–12) in which the financial year starts.</summary>
    public int FinancialYearStartMonth { get; private set; } = BusinessProfile.DefaultFinancialYearStartMonth;

    public void Update(BusinessDetails details)
    {
        var valid = BusinessProfile.Validate(details);
        Name = valid.BusinessName;
        Address = valid.Address;
        TaxStatus = valid.TaxStatus;
        TaxNumber = valid.TaxNumber;
        SalesTaxNumber = valid.SalesTaxNumber;
        FinancialYearStartMonth = valid.FinancialYearStartMonth;
    }
}

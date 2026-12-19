using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Purchasing;

/// <summary>A company or person the shop buys from.</summary>
public sealed class Supplier : SoftDeletableEntity
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 150;
    public const int ContactMaxLength = 100;
    public const int PhoneMaxLength = 30;
    public const int EmailMaxLength = 150;
    public const int AddressMaxLength = 300;
    public const int TaxNumberMaxLength = 50;
    public const int NotesMaxLength = 500;

    /// <summary>Upper limit that catches typing mistakes (an extra zero) in amounts.</summary>
    public const decimal MaxAmount = 999_999_999.99m;

    private Supplier()
    {
        Code = string.Empty;
        NormalizedCode = string.Empty;
        Name = string.Empty;
    }

    public Supplier(Guid organizationId, string code, string name)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Code = Check.Required(code, CodeMaxLength, "Supplier code").ToUpperInvariant();
        NormalizedCode = Check.NormalizeKey(Code);
        Rename(name);
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public string Code { get; private set; }
    public string NormalizedCode { get; private set; }
    public string Name { get; private set; }
    public string? ContactPerson { get; private set; }
    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public string? Address { get; private set; }
    /// <summary>National tax number (NTN).</summary>
    public string? TaxNumber { get; private set; }

    /// <summary>Sales tax registration number (STRN), when the supplier is registered.</summary>
    public string? SalesTaxNumber { get; private set; }
    public string? CompanyName { get; private set; }
    public string? WhatsApp { get; private set; }

    /// <summary>The most the shop should owe this supplier; null = no limit.</summary>
    public decimal? CreditLimit { get; private set; }
    public string? Notes { get; private set; }

    /// <summary>Days of credit the supplier gives (0 = pay on delivery).</summary>
    public int PaymentTermsDays { get; private set; }

    /// <summary>The ledger account for amounts owed to this supplier.</summary>
    public Guid? PayableAccountId { get; private set; }
    public bool IsActive { get; private set; }

    public void Rename(string name) => Name = Check.Required(name, NameMaxLength, "Supplier name");

    public void SetContact(string? contactPerson, string? phone, string? email, string? address, string? taxNumber)
    {
        ContactPerson = Check.Optional(contactPerson, ContactMaxLength, "Contact person");
        Phone = Check.Optional(phone, PhoneMaxLength, "Phone");
        Email = Check.Optional(email, EmailMaxLength, "Email");
        Address = Check.Optional(address, AddressMaxLength, "Address");
        TaxNumber = Check.Optional(taxNumber, TaxNumberMaxLength, "NTN");
    }

    public void SetProfile(string? companyName, string? whatsApp, string? salesTaxNumber, string? notes)
    {
        CompanyName = Check.Optional(companyName, NameMaxLength, "Company name");
        WhatsApp = Check.Optional(whatsApp, PhoneMaxLength, "WhatsApp");
        SalesTaxNumber = Check.Optional(salesTaxNumber, TaxNumberMaxLength, "STRN");
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
    }

    public void SetCreditLimit(decimal? creditLimit) =>
        CreditLimit = creditLimit is { } limit
            ? limit > MaxAmount ? throw new DomainException("The credit limit is too large. Check the amount.") : Check.Amount(limit, "Credit limit")
            : null;

    public void SetTerms(int paymentTermsDays, Guid? payableAccountId)
    {
        PaymentTermsDays = paymentTermsDays is >= 0 and <= 365 ? paymentTermsDays : throw new DomainException("Payment terms must be 0 to 365 days.");
        PayableAccountId = Check.OptionalId(payableAccountId);
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>
/// The supplier's own reference for one of the shop's articles. Two suppliers may use the same reference for
/// different shoes, and a supplier's reference may differ from the shop's article number, so it is stored here and
/// not in the product. Unique per supplier (on the normalized form).
/// </summary>
public sealed class SupplierProductReference : AuditableEntity
{
    private SupplierProductReference()
    {
        SupplierArticleNumber = string.Empty;
        NormalizedSupplierArticleNumber = string.Empty;
    }

    public SupplierProductReference(Guid supplierId, Guid productId, string supplierArticleNumber, decimal? lastUnitCost = null)
        : this()
    {
        SupplierId = Check.Id(supplierId, "supplier");
        ProductId = Check.Id(productId, "product");
        (SupplierArticleNumber, NormalizedSupplierArticleNumber) = ArticleNumber.Parse(supplierArticleNumber);
        LastUnitCost = lastUnitCost is { } cost ? Check.UnitCost(cost, "Unit cost") : null;
    }

    public Guid SupplierId { get; private set; }
    public Guid ProductId { get; private set; }
    public string SupplierArticleNumber { get; private set; }
    public string NormalizedSupplierArticleNumber { get; private set; }
    public decimal? LastUnitCost { get; private set; }

    public void SetLastUnitCost(decimal cost) => LastUnitCost = Check.UnitCost(cost, "Unit cost");
}

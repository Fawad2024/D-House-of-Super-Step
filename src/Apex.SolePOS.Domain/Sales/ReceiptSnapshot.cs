using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Domain.Sales;

/// <summary>The documents whose receipt keeps the shop's details of the day it was made.</summary>
public enum ReceiptDocumentKind
{
    Sale = 0,
    Return = 1,
    CustomerPayment = 2,
    SupplierPayment = 3,
}

/// <summary>
/// The shop's details as they were printed on a receipt: name, branch, address, contact, tax numbers, exchange policy and
/// footer. Written once, in the same transaction as the sale, return or payment, and never changed: a receipt printed
/// again years later shows what the first one showed, even after the shop moved or changed its policy.
/// </summary>
public sealed class ReceiptSnapshot : Entity, IAppendOnly
{
    private ReceiptSnapshot()
    {
        ShopName = string.Empty;
        BranchName = string.Empty;
        Address = string.Empty;
    }

    private ReceiptSnapshot(ReceiptDocumentKind kind, Guid documentId, Guid branchId, DateTime createdAtUtc, string shopName, BusinessDetails details)
    {
        Kind = Check.Defined(kind, "receipt kind");
        DocumentId = Check.Id(documentId, "document");
        BranchId = Check.Id(branchId, "branch");
        CreatedAtUtc = createdAtUtc;
        ShopName = Check.Required(shopName, BusinessProfile.NameMaxLength, "Shop name");
        BranchName = Check.Required(details.BranchName, BusinessProfile.BranchNameMaxLength, "Branch");
        Address = Check.Required(details.Address, BusinessProfile.AddressMaxLength, "Address");
        Phone = Check.Optional(details.Phone, BusinessProfile.PhoneMaxLength, "Phone");
        WhatsApp = Check.Optional(details.WhatsApp, BusinessProfile.PhoneMaxLength, "WhatsApp");
        Email = Check.Optional(details.Email, BusinessProfile.EmailMaxLength, "Email");
        TaxNumber = Check.Optional(details.TaxNumber, BusinessProfile.TaxNumberMaxLength, "NTN");
        SalesTaxNumber = Check.Optional(details.SalesTaxNumber, BusinessProfile.TaxNumberMaxLength, "STRN");
        ExchangePolicy = Check.Optional(details.ExchangePolicy, BusinessProfile.ExchangePolicyMaxLength, "Exchange policy");
        ReceiptFooter = Check.Optional(details.ReceiptFooter, BusinessProfile.ReceiptFooterMaxLength, "Receipt footer");
    }

    public ReceiptDocumentKind Kind { get; private set; }

    /// <summary>The sale, return, customer payment or supplier payment.</summary>
    public Guid DocumentId { get; private set; }

    public Guid BranchId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public string ShopName { get; private set; }
    public string BranchName { get; private set; }
    public string Address { get; private set; }
    public string? Phone { get; private set; }
    public string? WhatsApp { get; private set; }
    public string? Email { get; private set; }
    public string? TaxNumber { get; private set; }
    public string? SalesTaxNumber { get; private set; }
    public string? ExchangePolicy { get; private set; }
    public string? ReceiptFooter { get; private set; }

    /// <param name="shopName">The business's name (the organization's).</param>
    /// <param name="details">The branch's details: name, address, contact, texts; the tax numbers of the business.</param>
    public static ReceiptSnapshot Take(ReceiptDocumentKind kind, Guid documentId, Guid branchId, DateTime createdAtUtc, string shopName, BusinessDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        return new ReceiptSnapshot(kind, documentId, branchId, createdAtUtc, shopName, details);
    }

    /// <summary>The snapshot as business details, for the receipt layouts.</summary>
    public BusinessDetails ToDetails() => new(ShopName, BranchName, Address, Phone, WhatsApp, Email, TaxNumber: TaxNumber, SalesTaxNumber: SalesTaxNumber,
        ExchangePolicy: ExchangePolicy, ReceiptFooter: ReceiptFooter);
}

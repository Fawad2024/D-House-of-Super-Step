using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>The business details are validated by <see cref="BusinessProfile"/> and stored in an organization and its branch.</summary>
public sealed class BusinessProfileTests
{
    private static BusinessDetails Valid => new("D House of Super Steps", "Main Branch", "BA Mall, Airport Road, Quetta");

    private static (Organization Organization, Branch Branch) Create(BusinessDetails details)
    {
        var organization = new Organization(details);
        return (organization, new Branch(organization.Id, Branch.DefaultCode, details, isDefault: true));
    }

    [Fact]
    public void Requires_name_branch_and_address_and_trims_values()
    {
        Assert.Throws<DomainException>(() => Create(Valid with { BusinessName = " " }));
        Assert.Throws<DomainException>(() => Create(Valid with { Address = "" }));
        Assert.Throws<DomainException>(() => Create(Valid with { BranchName = "  " }));

        var (organization, branch) = Create(new BusinessDetails("  D House of Super Steps ", " Main Branch ", " BA Mall, Airport Road, Quetta ", Phone: "  "));
        Assert.Equal("D House of Super Steps", organization.Name);
        Assert.Equal("Main Branch", branch.Name);
        Assert.Equal("BA Mall, Airport Road, Quetta", branch.Address);
        Assert.Equal("BA Mall, Airport Road, Quetta", organization.Address);
        Assert.Null(branch.Phone);
        Assert.Equal("PKR", organization.CurrencyCode);
        Assert.Equal(organization.Id, branch.OrganizationId);
        Assert.Equal("MAIN", branch.Code);
        Assert.True(branch.IsDefault);
    }

    [Fact]
    public void Defaults_follow_pakistan_practice_and_nothing_is_invented()
    {
        var (organization, branch) = Create(Valid);
        Assert.Equal(7, organization.FinancialYearStartMonth); // July – June
        Assert.Equal("DH-", branch.InvoicePrefix);
        Assert.Equal(TaxRegistrationStatus.NotRegistered, organization.TaxStatus);
        Assert.Null(branch.Phone);
        Assert.Null(branch.WhatsApp);
        Assert.Null(branch.Email);
        Assert.Null(branch.ExchangePolicy);
    }

    [Fact]
    public void Shop_contact_details_are_validated()
    {
        var (_, branch) = Create(Valid with { Phone = "081 2345678", WhatsApp = "+92 300 1234567", Email = " shop@example.com " });
        Assert.Equal("081 2345678", branch.Phone);
        Assert.Equal("+92 300 1234567", branch.WhatsApp);
        Assert.Equal("shop@example.com", branch.Email);

        Assert.Throws<DomainException>(() => Create(Valid with { Phone = "12345" }));
        Assert.Throws<DomainException>(() => Create(Valid with { Phone = "call me" }));
        Assert.Throws<DomainException>(() => Create(Valid with { WhatsApp = "0300-12345678901234" }));
        Assert.Throws<DomainException>(() => Create(Valid with { Email = "not-an-email" }));
    }

    [Fact]
    public void Tax_numbers_follow_the_registration_status()
    {
        Assert.Throws<DomainException>(() => Create(Valid with { TaxStatus = TaxRegistrationStatus.IncomeTax }));
        Assert.Throws<DomainException>(() => Create(Valid with { TaxStatus = TaxRegistrationStatus.SalesTax, TaxNumber = "1234567-8" }));

        var salesTax = Create(Valid with { TaxStatus = TaxRegistrationStatus.SalesTax, TaxNumber = "1234567-8", SalesTaxNumber = "17-00-1234-567-89" });
        Assert.Equal("17-00-1234-567-89", salesTax.Organization.SalesTaxNumber);

        // An STRN is only kept for sales-tax registered businesses.
        var incomeTax = Create(Valid with { TaxStatus = TaxRegistrationStatus.IncomeTax, TaxNumber = "1234567-8", SalesTaxNumber = "17-00" });
        Assert.Null(incomeTax.Organization.SalesTaxNumber);
        Assert.Equal("1234567-8", incomeTax.Organization.TaxNumber);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    public void Financial_year_month_must_be_a_month(int month) =>
        Assert.Throws<DomainException>(() => Create(Valid with { FinancialYearStartMonth = month }));

    [Theory]
    [InlineData("dh-", "DH-")]
    [InlineData(" INV ", "INV")]
    [InlineData("A1-B2", "A1-B2")]
    public void Invoice_prefix_is_stored_in_capitals(string input, string expected) =>
        Assert.Equal(expected, Create(Valid with { InvoicePrefix = input }).Branch.InvoicePrefix);

    [Theory]
    [InlineData("")]
    [InlineData("DH/")]
    [InlineData("TOO-LONG-PREFIX")]
    [InlineData("D H")]
    public void Invalid_invoice_prefixes_are_rejected(string prefix)
    {
        Assert.NotNull(BusinessProfile.CheckInvoicePrefix(prefix));
        Assert.Throws<DomainException>(() => Create(Valid with { InvoicePrefix = prefix }));
    }

    [Fact]
    public void Details_round_trip_through_the_organization_and_branch()
    {
        var details = Valid with
        {
            Phone = "081 2345678", WhatsApp = "0300 1234567", Email = "shop@example.com", TaxStatus = TaxRegistrationStatus.SalesTax,
            TaxNumber = "1234567-8", SalesTaxNumber = "17-00-1234", ExchangePolicy = "Exchange within 7 days with the receipt.",
            ReceiptFooter = "Thank you!", FinancialYearStartMonth = 1, InvoicePrefix = "DH-",
        };
        var (organization, branch) = Create(details);
        Assert.Equal(details, Branch.ToDetails(organization, branch));
    }
}

using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class OpeningSetupEntityTests
{
    private static readonly DateOnly Today = new(2026, 12, 13);
    private static readonly DateTime Now = new(2026, 12, 13, 5, 0, 0, DateTimeKind.Utc);
    private static readonly Guid BranchId = Guid.CreateVersion7();
    private static readonly Guid OrganizationId = Guid.CreateVersion7();

    [Fact]
    public void Warehouse_name_is_required_trimmed_and_normalized()
    {
        var warehouse = new Warehouse(BranchId, "  Main Store ", isDefault: true);
        Assert.Equal("Main Store", warehouse.Name);
        Assert.Equal("MAIN STORE", warehouse.NormalizedName);
        Assert.True(warehouse.IsDefault);
        Assert.True(warehouse.IsActive);
        Assert.Equal(BranchId, warehouse.BranchId);
        Assert.Throws<DomainException>(() => new Warehouse(Guid.Empty, "Main Store", isDefault: true));
        Assert.Throws<DomainException>(() => new Warehouse(BranchId, " ", isDefault: false));
        Assert.Throws<DomainException>(() => new Warehouse(BranchId, new string('x', Warehouse.NameMaxLength + 1), isDefault: false));
    }

    [Fact]
    public void Bank_account_number_is_normalized_and_masked()
    {
        var account = new BankAccount(OrganizationId, " Meezan Bank ", " D House of Super Steps ", "pk36 mezn 0001 2345 6789 0123");
        Assert.Equal("Meezan Bank", account.BankName);
        Assert.Equal("PK36MEZN0001234567890123", account.AccountNumber);
        Assert.EndsWith("0123", account.MaskedNumber, StringComparison.Ordinal);
        Assert.DoesNotContain("MEZN0001", account.MaskedNumber, StringComparison.Ordinal);

        Assert.Throws<DomainException>(() => new BankAccount(OrganizationId, "", "Title", "123456"));
        Assert.Throws<DomainException>(() => new BankAccount(OrganizationId, "Bank", " ", "123456"));
        Assert.Throws<DomainException>(() => new BankAccount(OrganizationId, "Bank", "Title", "12#45"));
        Assert.Throws<DomainException>(() => new BankAccount(OrganizationId, "Bank", "Title", new string('1', BankAccount.AccountNumberMaxLength + 1)));
    }

    [Fact]
    public void Opening_balances_are_exact_non_negative_rupee_amounts()
    {
        var cash = OpeningBalance.ForCash(BranchId, 25_000.50m, Today, Now, null);
        Assert.Equal(OpeningBalanceKind.Cash, cash.Kind);
        Assert.Null(cash.BankAccountId);
        Assert.Equal(25_000.50m, cash.Amount);
        Assert.Equal(Today, cash.AsOfDate);
        Assert.Equal(BranchId, cash.BranchId);
        Assert.IsAssignableFrom<IAppendOnly>(cash);

        var bankId = Guid.CreateVersion7();
        var bank = OpeningBalance.ForBank(BranchId, bankId, 0m, Today, Now, null);
        Assert.Equal(OpeningBalanceKind.Bank, bank.Kind);
        Assert.Equal(bankId, bank.BankAccountId);

        Assert.Throws<DomainException>(() => OpeningBalance.ForCash(BranchId, -1m, Today, Now, null));
        Assert.Throws<DomainException>(() => OpeningBalance.ForCash(BranchId, 10.005m, Today, Now, null));
        Assert.Throws<DomainException>(() => OpeningBalance.ForCash(BranchId, OpeningBalance.MaxAmount + 0.01m, Today, Now, null));
        Assert.Throws<DomainException>(() => OpeningBalance.ForBank(BranchId, Guid.Empty, 1m, Today, Now, null));
    }

    [Fact]
    public void Business_logo_accepts_png_and_jpeg_only_within_the_size_limit()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10];
        byte[] gif = "GIF89a"u8.ToArray();

        Assert.Equal(BusinessLogo.Png, new BusinessLogo(OrganizationId, png).ContentType);
        Assert.Equal(BusinessLogo.Jpeg, new BusinessLogo(OrganizationId, jpeg).ContentType);
        Assert.Null(BusinessLogo.DetectContentType(gif));
        Assert.Throws<DomainException>(() => new BusinessLogo(OrganizationId, gif));
        Assert.Throws<DomainException>(() => new BusinessLogo(OrganizationId, []));

        var tooLarge = new byte[BusinessLogo.MaxBytes + 1];
        jpeg.CopyTo(tooLarge, 0);
        Assert.Throws<DomainException>(() => new BusinessLogo(OrganizationId, tooLarge));
    }
}

using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("Customers");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Code).IsRequired();
        builder.Property(c => c.NormalizedCode).HasMaxLength(Customer.CodeMaxLength).IsRequired();
        builder.Property(c => c.Name).IsRequired();
        builder.HasIndex(c => new { c.OrganizationId, c.NormalizedCode }).IsUnique();
        builder.HasIndex(c => c.NormalizedPhone);
        builder.HasIndex(c => c.Name);
        builder.HasIndex(c => new { c.OrganizationId, c.MembershipNumber }).IsUnique().HasFilter("\"MembershipNumber\" IS NOT NULL");
        builder.HasOne<Organization>().WithMany().HasForeignKey(c => c.OrganizationId);
        builder.HasOne<Account>().WithMany().HasForeignKey(c => c.ReceivableAccountId);
    }
}

internal sealed class CustomerPaymentConfiguration : IEntityTypeConfiguration<CustomerPayment>
{
    public void Configure(EntityTypeBuilder<CustomerPayment> builder)
    {
        builder.ConfigureDocument("CustomerPayments");
        builder.HasIndex(p => p.IdempotencyKey).IsUnique();
        builder.HasIndex(p => p.CustomerId);
        builder.HasOne<Customer>().WithMany().HasForeignKey(p => p.CustomerId);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(p => p.PaymentMethodId);
        builder.HasOne<CashierShift>().WithMany().HasForeignKey(p => p.CashierShiftId);
        builder.HasOne<CashMovement>().WithMany().HasForeignKey(p => p.CashMovementId);
        builder.HasIndex(p => p.CashMovementId).IsUnique().HasFilter("\"CashMovementId\" IS NOT NULL");
        builder.Check("CK_CustomerPayments_Amount", "\"Amount\" > 0");
    }
}

internal sealed class CustomerAccountEntryConfiguration : IEntityTypeConfiguration<Domain.Finance.CustomerAccountEntry>
{
    public void Configure(EntityTypeBuilder<Domain.Finance.CustomerAccountEntry> builder)
    {
        builder.ToTable("CustomerAccountEntries");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Description).IsRequired();
        builder.Property(e => e.JournalNumber).IsRequired();
        builder.Property(e => e.Change).AllowsNegative();
        builder.HasIndex(e => e.IdempotencyKey).IsUnique();
        builder.HasIndex(e => new { e.CustomerId, e.Date });

        // A payment is taken back once, and a customer has one opening balance.
        builder.HasIndex(e => e.PaymentId).IsUnique().HasFilter("\"PaymentId\" IS NOT NULL");
        builder.HasIndex(e => e.CustomerId, "IX_CustomerAccountEntries_SingleOpening").IsUnique().HasFilter("\"Kind\" = 'OpeningBalance'");
        builder.HasOne<Domain.Organizations.Branch>().WithMany().HasForeignKey(e => e.BranchId);
        builder.HasOne<Customer>().WithMany().HasForeignKey(e => e.CustomerId);
        builder.HasOne<CustomerPayment>().WithMany().HasForeignKey(e => e.PaymentId);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId);
        builder.Check("CK_CustomerAccountEntries_Change", "\"Change\" <> 0");
        builder.Check("CK_CustomerAccountEntries_Payment", "(\"Kind\" = 'PaymentReversal') = (\"PaymentId\" IS NOT NULL)");
    }
}

internal sealed class LoyaltyTransactionConfiguration : IEntityTypeConfiguration<LoyaltyTransaction>
{
    public void Configure(EntityTypeBuilder<LoyaltyTransaction> builder)
    {
        builder.ToTable("LoyaltyTransactions");
        builder.HasKey(t => t.Id);
        builder.HasOne<Customer>().WithMany().HasForeignKey(t => t.CustomerId);
        builder.HasOne<Sale>().WithMany().HasForeignKey(t => t.SaleId);
        builder.HasOne<SaleReturn>().WithMany().HasForeignKey(t => t.SaleReturnId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);
        builder.HasIndex(t => new { t.CustomerId, t.OccurredAtUtc });

        // A sale earns and uses points once, and a return takes back and gives back points once.
        builder.HasIndex(t => new { t.SaleId, t.Type }).IsUnique().HasFilter("\"SaleId\" IS NOT NULL AND \"SaleReturnId\" IS NULL");
        builder.HasIndex(t => new { t.SaleReturnId, t.Type }).IsUnique().HasFilter("\"SaleReturnId\" IS NOT NULL");
        builder.Check("CK_LoyaltyTransactions_Points", "\"Points\" <> 0");
        builder.Check("CK_LoyaltyTransactions_Sign",
            "\"Type\" = 'Adjusted' OR (\"Points\" > 0) = (\"Type\" IN ('Earned', 'GivenBack'))");
    }
}

internal sealed class MembershipLevelConfiguration : IEntityTypeConfiguration<MembershipLevel>
{
    public void Configure(EntityTypeBuilder<MembershipLevel> builder)
    {
        builder.ConfigureNamedMaster("MembershipLevels");
        builder.Property(l => l.DiscountPercent).HasFourDecimals();
        builder.Property(l => l.PointsMultiplier).HasFourDecimals();
        builder.Check("CK_MembershipLevels_Rules", "\"MinimumPoints\" >= 0");
    }
}

internal sealed class PromotionConfiguration : IEntityTypeConfiguration<Promotion>
{
    public void Configure(EntityTypeBuilder<Promotion> builder)
    {
        builder.ToTable("Promotions");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Name).IsRequired();
        builder.Property(p => p.DiscountValue).HasFourDecimals();
        builder.HasOne<Organization>().WithMany().HasForeignKey(p => p.OrganizationId);
        builder.HasOne<Branch>().WithMany().HasForeignKey(p => p.BranchId);
        builder.HasIndex(p => new { p.OrganizationId, p.StartsOn, p.EndsOn });
        builder.Check("CK_Promotions_Dates", "\"EndsOn\" >= \"StartsOn\"");
        builder.Check("CK_Promotions_Scope", "(\"Scope\" = 'WholeBill') = (\"ScopeTargetId\" IS NULL)");
    }
}

internal sealed class CouponConfiguration : IEntityTypeConfiguration<Coupon>
{
    public void Configure(EntityTypeBuilder<Coupon> builder)
    {
        builder.ToTable("Coupons");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Code).IsRequired();
        builder.Property(c => c.NormalizedCode).HasMaxLength(Coupon.CodeMaxLength).IsRequired();
        builder.Property(c => c.DiscountValue).HasFourDecimals();
        builder.HasIndex(c => new { c.OrganizationId, c.NormalizedCode }).IsUnique();
        builder.HasOne<Organization>().WithMany().HasForeignKey(c => c.OrganizationId);
        builder.HasOne<Promotion>().WithMany().HasForeignKey(c => c.PromotionId);
        builder.Check("CK_Coupons_Uses", "\"TimesUsed\" >= 0 AND (\"MaxUses\" IS NULL OR \"TimesUsed\" <= \"MaxUses\")");
        builder.Check("CK_Coupons_Dates", "\"EndsOn\" >= \"StartsOn\"");
    }
}

internal sealed class GiftCardConfiguration : IEntityTypeConfiguration<GiftCard>
{
    public void Configure(EntityTypeBuilder<GiftCard> builder)
    {
        builder.ToTable("GiftCards");
        builder.HasKey(g => g.Id);
        builder.Property(g => g.CardNumber).IsRequired();
        builder.HasIndex(g => new { g.OrganizationId, g.CardNumber }).IsUnique();
        builder.HasOne<Organization>().WithMany().HasForeignKey(g => g.OrganizationId);
        builder.HasOne<Customer>().WithMany().HasForeignKey(g => g.CustomerId);
    }
}

internal sealed class GiftCardTransactionConfiguration : IEntityTypeConfiguration<GiftCardTransaction>
{
    public void Configure(EntityTypeBuilder<GiftCardTransaction> builder)
    {
        builder.ToTable("GiftCardTransactions");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.AmountChange).AllowsNegative();
        builder.HasOne<GiftCard>().WithMany().HasForeignKey(t => t.GiftCardId);
        builder.HasOne<Sale>().WithMany().HasForeignKey(t => t.SaleId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);
        builder.HasIndex(t => new { t.GiftCardId, t.OccurredAtUtc });
        builder.Check("CK_GiftCardTransactions_AmountChange", "\"AmountChange\" <> 0");
    }
}

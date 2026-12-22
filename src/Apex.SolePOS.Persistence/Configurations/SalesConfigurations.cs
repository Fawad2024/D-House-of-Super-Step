using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class SaleConfiguration : IEntityTypeConfiguration<Sale>
{
    public void Configure(EntityTypeBuilder<Sale> builder)
    {
        builder.ConfigureDocument("Sales");
        // Created by the till when the sale starts: a repeated save of the same sale is refused.
        builder.HasIndex(s => s.IdempotencyKey).IsUnique();
        builder.HasIndex(s => new { s.BranchId, s.BusinessDate });
        builder.HasIndex(s => s.CustomerId);
        builder.HasIndex(s => s.CashierShiftId);
        builder.Property(s => s.RoundingAdjustment).AllowsNegative();
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(s => s.WarehouseId);
        builder.HasOne<Counter>().WithMany().HasForeignKey(s => s.CounterId);
        builder.HasOne<CashierShift>().WithMany().HasForeignKey(s => s.CashierShiftId);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.CashierUserId);
        builder.HasOne<Customer>().WithMany().HasForeignKey(s => s.CustomerId);
        builder.HasOne<Employee>().WithMany().HasForeignKey(s => s.SalespersonEmployeeId);
        builder.HasOne<ManagerApproval>().WithMany().HasForeignKey(s => s.DiscountApprovalId);
        builder.HasIndex(s => new { s.CashierUserId, s.BusinessDate });
        builder.Check("CK_Sales_MembershipDiscount", "\"MembershipDiscount\" <= \"BillDiscount\" AND (\"MembershipDiscount\" > 0) = (\"MembershipName\" IS NOT NULL)");
        builder.HasLines(s => s.Lines, l => l.SaleId);
        builder.Check("CK_Sales_PromotionDiscount", "\"PromotionDiscount\" <= \"LineDiscountTotal\"");
        builder.HasLines(s => s.Payments, p => p.SaleId);
        builder.HasLines(s => s.Promotions, p => p.SaleId);
    }
}

internal sealed class SaleLineConfiguration : IEntityTypeConfiguration<SaleLine>
{
    public void Configure(EntityTypeBuilder<SaleLine> builder)
    {
        builder.ConfigureLine("SaleLines", l => new { l.SaleId, l.LineNumber });
        builder.Property(l => l.TaxRatePercent).HasFourDecimals();
        builder.Property(l => l.UnitCost).HasFourDecimals();
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.HasIndex(l => l.ProductVariantId);
        builder.Check("CK_SaleLines_Quantity", "\"Quantity\" > 0");
        builder.Check("CK_SaleLines_Discount", "\"DiscountAmount\" <= \"GrossAmount\"");
        builder.Check("CK_SaleLines_PromotionAmount", "\"PromotionAmount\" <= \"DiscountAmount\"");
        builder.HasOne<TaxCategory>().WithMany().HasForeignKey(l => l.TaxCategoryId);
        builder.Property(l => l.TaxIncluded).HasDefaultValue(true);

        // The customer pays the price after discounts, plus the tax when it is added on top of the price.
        builder.Check("CK_SaleLines_NetAmount",
            "\"NetAmount\" = \"GrossAmount\" - \"DiscountAmount\" - \"BillDiscountShare\" + CASE WHEN \"TaxIncluded\" THEN 0 ELSE \"TaxAmount\" END");
        builder.Check("CK_SaleLines_Tax", "\"TaxAmount\" <= \"NetAmount\" AND (\"TaxExempt\" = FALSE OR \"TaxAmount\" = 0)");
    }
}

internal sealed class SalePaymentConfiguration : IEntityTypeConfiguration<SalePayment>
{
    public void Configure(EntityTypeBuilder<SalePayment> builder)
    {
        builder.ConfigureLine("SalePayments", p => new { p.SaleId, p.LineNumber });
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(p => p.PaymentMethodId);
        builder.HasOne<GiftCard>().WithMany().HasForeignKey(p => p.GiftCardId);
        builder.Check("CK_SalePayments_Amount", "\"Amount\" > 0");
    }
}

internal sealed class SalePromotionConfiguration : IEntityTypeConfiguration<SalePromotion>
{
    public void Configure(EntityTypeBuilder<SalePromotion> builder)
    {
        builder.ConfigureLine("SalePromotions", p => new { p.SaleId, p.LineNumber });
        builder.Property(p => p.Name).HasMaxLength(Promotion.NameMaxLength).IsRequired();
        builder.HasOne<SaleLine>().WithMany().HasForeignKey(p => p.SaleLineId);
        builder.HasOne<Promotion>().WithMany().HasForeignKey(p => p.PromotionId);
        builder.HasOne<Coupon>().WithMany().HasForeignKey(p => p.CouponId);
        builder.HasIndex(p => p.PromotionId);
        builder.HasIndex(p => p.SaleLineId);
        builder.Check("CK_SalePromotions_Amount", "\"Amount\" > 0 AND \"Pieces\" > 0");
        builder.Check("CK_SalePromotions_Coupon", "\"CouponId\" IS NULL OR \"PromotionId\" IS NOT NULL");
    }
}

internal sealed class SaleReturnConfiguration : IEntityTypeConfiguration<SaleReturn>
{
    public void Configure(EntityTypeBuilder<SaleReturn> builder)
    {
        builder.ConfigureDocument("SaleReturns");
        builder.HasIndex(r => r.IdempotencyKey).IsUnique();
        builder.HasIndex(r => r.OriginalSaleId);
        builder.HasIndex(r => new { r.BranchId, r.BusinessDate });
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(r => r.WarehouseId);
        builder.HasOne<Sale>().WithMany().HasForeignKey(r => r.OriginalSaleId);
        builder.HasOne<Customer>().WithMany().HasForeignKey(r => r.CustomerId);
        builder.HasOne<CashierShift>().WithMany().HasForeignKey(r => r.CashierShiftId);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.CashierUserId);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(r => r.RefundPaymentMethodId);
        builder.HasOne<ManagerApproval>().WithMany().HasForeignKey(r => r.ApprovalId);
        builder.HasIndex(r => r.CustomerId);
        builder.HasIndex(r => new { r.CashierUserId, r.BusinessDate });
        builder.Check("CK_SaleReturns_Refund", "\"RefundPaid\" + \"ExchangeCredit\" + \"PointsBackValue\" = \"RefundTotal\"");
        builder.Check("CK_SaleReturns_Tax", "\"TaxTotal\" <= \"RefundTotal\"");
        builder.HasLines(r => r.Lines, l => l.SaleReturnId);
    }
}

internal sealed class SaleReturnLineConfiguration : IEntityTypeConfiguration<SaleReturnLine>
{
    public void Configure(EntityTypeBuilder<SaleReturnLine> builder)
    {
        builder.ConfigureLine("SaleReturnLines", l => new { l.SaleReturnId, l.LineNumber });
        builder.Property(l => l.UnitCost).HasFourDecimals();
        builder.HasOne<SaleLine>().WithMany().HasForeignKey(l => l.OriginalSaleLineId);
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.HasIndex(l => l.OriginalSaleLineId);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(l => l.StockWarehouseId);
        builder.Check("CK_SaleReturnLines_Quantity", "\"Quantity\" > 0");
        builder.Check("CK_SaleReturnLines_Tax", "\"TaxAmount\" <= \"RefundAmount\"");
        builder.Check("CK_SaleReturnLines_Restock", "(\"Condition\" = 'Resellable' AND \"Restock\") OR (\"Condition\" <> 'Resellable' AND NOT \"Restock\")");
    }
}

internal sealed class ExchangeConfiguration : IEntityTypeConfiguration<Exchange>
{
    public void Configure(EntityTypeBuilder<Exchange> builder)
    {
        builder.ConfigureDocument("Exchanges");
        builder.Property(e => e.DifferenceAmount).AllowsNegative();
        builder.HasOne<SaleReturn>().WithMany().HasForeignKey(e => e.SaleReturnId);
        builder.HasOne<Sale>().WithMany().HasForeignKey(e => e.NewSaleId);
        builder.HasIndex(e => e.SaleReturnId).IsUnique();
        builder.HasIndex(e => e.NewSaleId).IsUnique();
    }
}

internal sealed class HeldSaleConfiguration : IEntityTypeConfiguration<HeldSale>
{
    public void Configure(EntityTypeBuilder<HeldSale> builder)
    {
        builder.ToTable("HeldSales");
        builder.HasKey(h => h.Id);
        builder.Property(h => h.Label).IsRequired();
        builder.Property(h => h.CartJson).IsRequired();
        builder.HasOne<Branch>().WithMany().HasForeignKey(h => h.BranchId);
        builder.HasOne<Counter>().WithMany().HasForeignKey(h => h.CounterId);
        builder.HasOne<User>().WithMany().HasForeignKey(h => h.HeldByUserId);
        builder.HasOne<Customer>().WithMany().HasForeignKey(h => h.CustomerId);
        builder.HasOne<Sale>().WithMany().HasForeignKey(h => h.CompletedSaleId);
        builder.HasIndex(h => new { h.BranchId, h.ResumedAtUtc });
    }
}

internal sealed class CashierShiftConfiguration : IEntityTypeConfiguration<CashierShift>
{
    public void Configure(EntityTypeBuilder<CashierShift> builder)
    {
        builder.ToTable("CashierShifts");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Number).HasMaxLength(Domain.Common.PostableDocument.NumberMaxLength).IsRequired();
        builder.HasIndex(s => s.Number).IsUnique();
        // Only one open shift per counter.
        builder.HasIndex(s => s.CounterId).IsUnique().HasFilter("\"Status\" = 'Open'").HasDatabaseName("IX_CashierShifts_SingleOpenPerCounter");
        builder.HasIndex(s => new { s.BranchId, s.BusinessDate });
        builder.Property(s => s.ExpectedCash).AllowsNegative();
        builder.Property(s => s.CashDifference).AllowsNegative();
        builder.Property(s => s.OpeningDifference).AllowsNegative();
        builder.HasOne<CashierShift>().WithMany().HasForeignKey(s => s.PreviousShiftId);
        builder.HasIndex(s => s.PreviousShiftId).IsUnique().HasFilter("\"PreviousShiftId\" IS NOT NULL");
        builder.HasOne<ManagerApproval>().WithMany().HasForeignKey(s => s.ApprovalId);
        builder.HasIndex(s => new { s.CashierUserId, s.BusinessDate });
        builder.HasOne<Branch>().WithMany().HasForeignKey(s => s.BranchId);
        builder.HasOne<Counter>().WithMany().HasForeignKey(s => s.CounterId);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.CashierUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.ClosedByUserId);
        builder.Check("CK_CashierShifts_Closed",
            "(\"Status\" = 'Open' AND \"ClosedAtUtc\" IS NULL) OR (\"Status\" = 'Closed' AND \"ClosedAtUtc\" IS NOT NULL AND \"CountedCash\" IS NOT NULL)");
    }
}

internal sealed class CashMovementConfiguration : IEntityTypeConfiguration<CashMovement>
{
    public void Configure(EntityTypeBuilder<CashMovement> builder)
    {
        builder.ToTable("CashMovements");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Reason).IsRequired();
        builder.HasIndex(m => m.IdempotencyKey).IsUnique();
        builder.HasIndex(m => m.CashierShiftId);
        builder.Property(m => m.Reference).HasMaxLength(CashMovement.ReferenceMaxLength);
        builder.HasIndex(m => m.ReversesMovementId).IsUnique().HasFilter("\"ReversesMovementId\" IS NOT NULL");
        builder.HasOne<ManagerApproval>().WithMany().HasForeignKey(m => m.ApprovalId);
        builder.HasOne<CashierShift>().WithMany().HasForeignKey(m => m.CashierShiftId);
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId);
        builder.HasOne<CashMovement>().WithMany().HasForeignKey(m => m.ReversesMovementId);
        builder.Check("CK_CashMovements_Amount", "\"Amount\" > 0");
    }
}

internal sealed class CashCountConfiguration : IEntityTypeConfiguration<CashCount>
{
    public void Configure(EntityTypeBuilder<CashCount> builder)
    {
        builder.ToTable("CashCounts");
        builder.HasKey(c => c.Id);
        builder.HasOne<CashierShift>().WithMany().HasForeignKey(c => c.CashierShiftId);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId);
        builder.HasIndex(c => new { c.CashierShiftId, c.Purpose }).IsUnique();
        builder.HasMany(c => c.Lines).WithOne().HasForeignKey(l => l.CashCountId);
        builder.Navigation(c => c.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class CashCountLineConfiguration : IEntityTypeConfiguration<CashCountLine>
{
    public void Configure(EntityTypeBuilder<CashCountLine> builder)
    {
        builder.ToTable("CashCountLines");
        builder.HasKey(l => l.Id);
        builder.HasIndex(l => new { l.CashCountId, l.Denomination }).IsUnique();
        builder.Check("CK_CashCountLines_Quantity", "\"Quantity\" > 0");
        builder.Check("CK_CashCountLines_Denomination", "\"Denomination\" > 0");
    }
}

internal sealed class ReceiptSnapshotConfiguration : IEntityTypeConfiguration<ReceiptSnapshot>
{
    public void Configure(EntityTypeBuilder<ReceiptSnapshot> builder)
    {
        builder.ToTable("ReceiptSnapshots");
        builder.HasKey(s => s.Id);
        builder.HasOne<Domain.Organizations.Branch>().WithMany().HasForeignKey(s => s.BranchId);
        builder.Property(s => s.ShopName).HasMaxLength(BusinessProfile.NameMaxLength).IsRequired();
        builder.Property(s => s.BranchName).HasMaxLength(BusinessProfile.BranchNameMaxLength).IsRequired();
        builder.Property(s => s.Address).HasMaxLength(BusinessProfile.AddressMaxLength).IsRequired();
        builder.Property(s => s.Phone).HasMaxLength(BusinessProfile.PhoneMaxLength);
        builder.Property(s => s.WhatsApp).HasMaxLength(BusinessProfile.PhoneMaxLength);
        builder.Property(s => s.Email).HasMaxLength(BusinessProfile.EmailMaxLength);
        builder.Property(s => s.TaxNumber).HasMaxLength(BusinessProfile.TaxNumberMaxLength);
        builder.Property(s => s.SalesTaxNumber).HasMaxLength(BusinessProfile.TaxNumberMaxLength);
        builder.Property(s => s.ExchangePolicy).HasMaxLength(BusinessProfile.ExchangePolicyMaxLength);
        builder.Property(s => s.ReceiptFooter).HasMaxLength(BusinessProfile.ReceiptFooterMaxLength);
        // One snapshot per document.
        builder.HasIndex(s => new { s.Kind, s.DocumentId }).IsUnique();
    }
}

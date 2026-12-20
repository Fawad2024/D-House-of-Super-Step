using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class PromotionConfiguration : IEntityTypeConfiguration<Promotion>
{
    public void Configure(EntityTypeBuilder<Promotion> builder)
    {
        builder.ToTable("Promotions");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Name).IsRequired();
        builder.Property(p => p.DiscountValue).HasFourDecimals();
        builder.Ignore(p => p.Terms);
        builder.HasOne<Organization>().WithMany().HasForeignKey(p => p.OrganizationId);
        builder.HasMany(p => p.Targets).WithOne().HasForeignKey(t => t.PromotionId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Targets).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasIndex(p => new { p.OrganizationId, p.StartsOn, p.EndsOn });
        builder.Check("CK_Promotions_Dates", "\"EndsOn\" >= \"StartsOn\"");
        builder.Check("CK_Promotions_Quantities", "\"BuyQuantity\" >= 1 AND \"GetQuantity\" >= 1 AND \"MinimumQuantity\" >= 1 AND \"Priority\" BETWEEN 1 AND 99");
        builder.Check("CK_Promotions_Uses",
            "\"TimesUsed\" >= 0 AND (\"MaxUses\" IS NULL OR \"TimesUsed\" <= \"MaxUses\") AND (\"MaxUsesPerCustomer\" IS NULL OR \"MaxUsesPerCustomer\" >= 1)");
    }
}

internal sealed class PromotionTargetConfiguration : IEntityTypeConfiguration<PromotionTarget>
{
    public void Configure(EntityTypeBuilder<PromotionTarget> builder)
    {
        builder.ToTable("PromotionTargets");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.HasIndex(t => new { t.PromotionId, t.Kind, t.TargetId }).IsUnique();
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
        builder.HasIndex(c => new { c.OrganizationId, c.NormalizedCode }).IsUnique();
        builder.HasIndex(c => c.PromotionId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(c => c.OrganizationId);
        builder.HasOne<Promotion>().WithMany().HasForeignKey(c => c.PromotionId);
        builder.Check("CK_Coupons_Uses", "\"TimesUsed\" >= 0 AND (\"MaxUses\" IS NULL OR \"TimesUsed\" <= \"MaxUses\")");
    }
}

internal sealed class CollectionArticleConfiguration : IEntityTypeConfiguration<CollectionArticle>
{
    public void Configure(EntityTypeBuilder<CollectionArticle> builder)
    {
        builder.ToTable("CollectionArticles");
        builder.HasKey(a => a.Id);
        builder.HasOne<Collection>().WithMany().HasForeignKey(a => a.CollectionId);
        builder.HasOne<Product>().WithMany().HasForeignKey(a => a.ProductId);
        builder.HasIndex(a => new { a.CollectionId, a.ProductId }).IsUnique();
        builder.HasIndex(a => a.ProductId);
    }
}

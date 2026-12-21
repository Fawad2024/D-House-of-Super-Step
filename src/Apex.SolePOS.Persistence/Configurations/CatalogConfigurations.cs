using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Purchasing;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder) => builder.ConfigureNamedMaster("Categories");
}

internal sealed class BrandConfiguration : IEntityTypeConfiguration<Brand>
{
    public void Configure(EntityTypeBuilder<Brand> builder) => builder.ConfigureNamedMaster("Brands");
}

internal sealed class MaterialConfiguration : IEntityTypeConfiguration<Material>
{
    public void Configure(EntityTypeBuilder<Material> builder) => builder.ConfigureNamedMaster("Materials");
}

internal sealed class CollectionConfiguration : IEntityTypeConfiguration<Collection>
{
    public void Configure(EntityTypeBuilder<Collection> builder) => builder.ConfigureNamedMaster("Collections");
}

internal sealed class SeasonConfiguration : IEntityTypeConfiguration<Season>
{
    public void Configure(EntityTypeBuilder<Season> builder)
    {
        builder.ConfigureNamedMaster("Seasons");
        builder.Check("CK_Seasons_Dates", "\"EndsOn\" IS NULL OR \"StartsOn\" IS NULL OR \"EndsOn\" >= \"StartsOn\"");
    }
}

internal sealed class SizeGroupConfiguration : IEntityTypeConfiguration<SizeGroup>
{
    public void Configure(EntityTypeBuilder<SizeGroup> builder) => builder.ConfigureNamedMaster("SizeGroups");
}

internal sealed class ColourConfiguration : IEntityTypeConfiguration<Colour>
{
    public void Configure(EntityTypeBuilder<Colour> builder)
    {
        builder.ConfigureNamedMaster("Colours");
        builder.Property(c => c.Code).IsRequired();
        builder.HasIndex(c => new { c.OrganizationId, c.Code }).IsUnique();
    }
}

internal sealed class TaxCategoryConfiguration : IEntityTypeConfiguration<TaxCategory>
{
    public void Configure(EntityTypeBuilder<TaxCategory> builder)
    {
        builder.ConfigureNamedMaster("TaxCategories");
        // Only "zero or more" CHECKs on money columns: other constants would mean different things on SQLite
        // (minor units) and PostgreSQL (numeric). The 0-100 range is checked by the domain.
        builder.Property(t => t.RatePercent).HasFourDecimals();
    }
}

internal sealed class SubCategoryConfiguration : IEntityTypeConfiguration<SubCategory>
{
    public void Configure(EntityTypeBuilder<SubCategory> builder)
    {
        builder.ToTable("SubCategories");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Name).HasMaxLength(NamedMasterEntity.NameMaxLength).IsRequired();
        builder.Property(s => s.NormalizedName).HasMaxLength(NamedMasterEntity.NameMaxLength).IsRequired();
        builder.HasOne<Category>().WithMany().HasForeignKey(s => s.CategoryId);
        builder.HasIndex(s => new { s.CategoryId, s.NormalizedName }).IsUnique();
    }
}

internal sealed class SizeConfiguration : IEntityTypeConfiguration<Size>
{
    public void Configure(EntityTypeBuilder<Size> builder)
    {
        builder.ToTable("Sizes");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Label).IsRequired();
        builder.Property(s => s.NormalizedLabel).IsRequired();
        builder.Property(s => s.Code).IsRequired();
        builder.HasOne<SizeGroup>().WithMany().HasForeignKey(s => s.SizeGroupId);
        builder.HasIndex(s => new { s.SizeGroupId, s.NormalizedLabel }).IsUnique();
        builder.HasIndex(s => new { s.SizeGroupId, s.SortOrder });
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("Products");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.ArticleNumber).IsRequired();
        builder.Property(p => p.NormalizedArticleNumber).HasMaxLength(ArticleNumber.MaxLength).IsRequired();
        builder.Property(p => p.Name).IsRequired();
        // Unique article number per organization, on the normalized form. Deleted products keep their number reserved.
        // The same index serves exact and "starts with" searches (see ArticleNumberSearch).
        builder.HasIndex(p => new { p.OrganizationId, p.NormalizedArticleNumber }).IsUnique();
        builder.HasIndex(p => p.Name);
        builder.HasIndex(p => p.CategoryId);
        builder.HasIndex(p => p.BrandId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(p => p.OrganizationId);
        builder.HasOne<Category>().WithMany().HasForeignKey(p => p.CategoryId);
        builder.HasOne<SubCategory>().WithMany().HasForeignKey(p => p.SubCategoryId);
        builder.HasOne<Brand>().WithMany().HasForeignKey(p => p.BrandId);
        builder.HasOne<SizeGroup>().WithMany().HasForeignKey(p => p.SizeGroupId);
        builder.HasOne<Material>().WithMany().HasForeignKey(p => p.MaterialId);
        builder.HasOne<Collection>().WithMany().HasForeignKey(p => p.CollectionId);
        builder.HasOne<Season>().WithMany().HasForeignKey(p => p.SeasonId);
        builder.HasOne<TaxCategory>().WithMany().HasForeignKey(p => p.TaxCategoryId);
        builder.HasOne<Supplier>().WithMany().HasForeignKey(p => p.SupplierId);
        builder.HasIndex(p => p.SupplierId);
        builder.Check("CK_Products_ArticleNumber", "length(\"NormalizedArticleNumber\") >= 1");
        builder.Check("CK_Products_ReorderLevel", "\"ReorderLevel\" IS NULL OR \"ReorderLevel\" >= 0");
        builder.Check("CK_Products_MaximumStockLevel", "\"MaximumStockLevel\" IS NULL OR \"MaximumStockLevel\" >= 1");
        // Both columns use the same storage (minor units on SQLite, numeric on PostgreSQL), so comparing them is exact.
        builder.Check("CK_Products_MinimumSalePrice", "\"MinimumSalePrice\" IS NULL OR \"MinimumSalePrice\" <= \"DefaultSalePrice\"");
    }
}

internal sealed class ProductVariantConfiguration : IEntityTypeConfiguration<ProductVariant>
{
    public void Configure(EntityTypeBuilder<ProductVariant> builder)
    {
        builder.ToTable("ProductVariants");
        builder.HasKey(v => v.Id);
        builder.Property(v => v.VariantKey).IsRequired();
        builder.Property(v => v.Sku).HasMaxLength(Sku.MaxLength).IsRequired();
        builder.Property(v => v.Width).HasMaxLength(ProductVariant.WidthMaxLength);
        builder.HasIndex(v => new { v.ProductId, v.VariantKey }).IsUnique();
        builder.HasIndex(v => v.Sku).IsUnique();
        builder.HasOne<Product>().WithMany().HasForeignKey(v => v.ProductId);
        builder.HasOne<Colour>().WithMany().HasForeignKey(v => v.ColourId);
        builder.HasOne<Size>().WithMany().HasForeignKey(v => v.SizeId);
        builder.Check("CK_ProductVariants_ReorderLevel", "\"ReorderLevel\" IS NULL OR \"ReorderLevel\" >= 0");
    }
}

internal sealed class ProductBarcodeConfiguration : IEntityTypeConfiguration<ProductBarcode>
{
    public void Configure(EntityTypeBuilder<ProductBarcode> builder)
    {
        builder.ToTable("ProductBarcodes");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Value).HasMaxLength(Barcodes.MaxLength).IsRequired();
        // A barcode value identifies one variant only.
        builder.HasIndex(b => b.Value).IsUnique();
        builder.HasIndex(b => b.ProductVariantId).IsUnique().HasFilter("\"IsPrimary\" = TRUE").HasDatabaseName("IX_ProductBarcodes_SinglePrimary");
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(b => b.ProductVariantId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class LabelPrintJobConfiguration : IEntityTypeConfiguration<LabelPrintJob>
{
    public void Configure(EntityTypeBuilder<LabelPrintJob> builder)
    {
        builder.ToTable("LabelPrintJobs", t => t.HasCheckConstraint("CK_LabelPrintJobs_Labels", "\"Labels\" >= 1"));
        builder.HasKey(j => j.Id);
        builder.Property(j => j.UserName).HasMaxLength(LabelPrintJob.UserNameMaxLength).IsRequired();
        builder.Property(j => j.Reference).HasMaxLength(LabelPrintJob.ReferenceMaxLength);
        builder.Property(j => j.Layout).HasMaxLength(LabelPrintJob.LayoutMaxLength).IsRequired();
        builder.Property(j => j.Printer).HasMaxLength(LabelPrintJob.PrinterMaxLength);
        builder.HasOne<Branch>().WithMany().HasForeignKey(j => j.BranchId);
        builder.HasOne<User>().WithMany().HasForeignKey(j => j.UserId);
        builder.HasIndex(j => j.PrintedAtUtc);
        builder.HasMany(j => j.Lines).WithOne().HasForeignKey(l => l.LabelPrintJobId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(j => j.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class LabelPrintLineConfiguration : IEntityTypeConfiguration<LabelPrintLine>
{
    public void Configure(EntityTypeBuilder<LabelPrintLine> builder)
    {
        builder.ToTable("LabelPrintLines", t =>
        {
            t.HasCheckConstraint("CK_LabelPrintLines_LineNumber", "\"LineNumber\" >= 1");
            t.HasCheckConstraint("CK_LabelPrintLines_Copies", $"\"Copies\" BETWEEN 1 AND {LabelPrintLine.MaxCopies}");
        });
        builder.HasKey(l => l.Id);
        builder.HasIndex(l => new { l.LabelPrintJobId, l.LineNumber }).IsUnique();
        builder.Property(l => l.ArticleNumber).HasMaxLength(ArticleNumber.MaxLength).IsRequired();
        builder.Property(l => l.ProductName).HasMaxLength(Product.NameMaxLength).IsRequired();
        builder.Property(l => l.Size).HasMaxLength(LabelPrintLine.SizeMaxLength);
        builder.Property(l => l.Colour).HasMaxLength(NamedMasterEntity.NameMaxLength);
        builder.Property(l => l.Barcode).HasMaxLength(Barcodes.MaxLength);
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProductImageConfiguration : IEntityTypeConfiguration<ProductImage>
{
    public void Configure(EntityTypeBuilder<ProductImage> builder)
    {
        builder.ToTable("ProductImages");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.ContentType).HasMaxLength(20).IsRequired();
        builder.Property(i => i.Data).IsRequired();
        builder.HasOne<Product>().WithMany().HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Colour>().WithMany().HasForeignKey(i => i.ColourId);
        builder.HasIndex(i => new { i.ProductId, i.SortOrder });
        builder.Check("CK_ProductImages_Size", $"length(\"Data\") BETWEEN 1 AND {ProductImage.MaxBytes}");
        builder.Check("CK_ProductImages_ThumbnailSize", $"\"ThumbnailData\" IS NULL OR length(\"ThumbnailData\") BETWEEN 1 AND {ProductImage.ThumbnailMaxBytes}");
    }
}

internal sealed class PriceHistoryConfiguration : IEntityTypeConfiguration<PriceHistory>
{
    public void Configure(EntityTypeBuilder<PriceHistory> builder)
    {
        builder.ToTable("PriceHistories");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.OldPrice).HasFourDecimals();
        builder.Property(p => p.NewPrice).HasFourDecimals();
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(p => p.ProductVariantId);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.ChangedByUserId);
        builder.HasIndex(p => new { p.ProductVariantId, p.ChangedAtUtc });
    }
}

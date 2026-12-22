using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> builder)
    {
        builder.ToTable("Organizations");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Name).HasMaxLength(BusinessProfile.NameMaxLength).IsRequired();
        builder.Property(o => o.Address).HasMaxLength(BusinessProfile.AddressMaxLength).IsRequired();
        builder.Property(o => o.TaxNumber).HasMaxLength(BusinessProfile.TaxNumberMaxLength);
        builder.Property(o => o.SalesTaxNumber).HasMaxLength(BusinessProfile.TaxNumberMaxLength);
        builder.Property(o => o.CurrencyCode).HasMaxLength(3).IsRequired();
        builder.Check("CK_Organizations_FinancialYearStartMonth", "\"FinancialYearStartMonth\" BETWEEN 1 AND 12");
    }
}

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> builder)
    {
        builder.ToTable("Branches");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Code).IsRequired();
        builder.Property(b => b.NormalizedCode).HasMaxLength(Branch.CodeMaxLength).IsRequired();
        builder.Property(b => b.Name).HasMaxLength(BusinessProfile.BranchNameMaxLength).IsRequired();
        builder.Property(b => b.Address).HasMaxLength(BusinessProfile.AddressMaxLength).IsRequired();
        builder.Property(b => b.Phone).HasMaxLength(BusinessProfile.PhoneMaxLength);
        builder.Property(b => b.WhatsApp).HasMaxLength(BusinessProfile.PhoneMaxLength);
        builder.Property(b => b.Email).HasMaxLength(BusinessProfile.EmailMaxLength);
        builder.Property(b => b.InvoicePrefix).HasMaxLength(BusinessProfile.InvoicePrefixMaxLength).IsRequired();
        builder.Property(b => b.ExchangePolicy).HasMaxLength(BusinessProfile.ExchangePolicyMaxLength);
        builder.Property(b => b.ReceiptFooter).HasMaxLength(BusinessProfile.ReceiptFooterMaxLength);
        builder.HasOne<Organization>().WithMany().HasForeignKey(b => b.OrganizationId);
        builder.HasIndex(b => new { b.OrganizationId, b.NormalizedCode }).IsUnique();
        // Invoice numbers are unique across the business, so each branch prints its own prefix.
        builder.HasIndex(b => new { b.OrganizationId, b.InvoicePrefix }).IsUnique();
        builder.HasIndex(b => b.OrganizationId).IsUnique().HasFilter("\"IsDefault\" = TRUE").HasDatabaseName("IX_Branches_SingleDefault");
    }
}

internal sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> builder)
    {
        builder.ToTable("Warehouses");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Name).IsRequired();
        builder.Property(w => w.NormalizedName).IsRequired();
        builder.HasOne<Branch>().WithMany().HasForeignKey(w => w.BranchId);
        builder.HasIndex(w => new { w.BranchId, w.NormalizedName }).IsUnique();
        builder.HasIndex(w => w.BranchId).IsUnique().HasFilter("\"IsDefault\" = TRUE").HasDatabaseName("IX_Warehouses_SingleDefault");
    }
}

internal sealed class CounterConfiguration : IEntityTypeConfiguration<Counter>
{
    public void Configure(EntityTypeBuilder<Counter> builder)
    {
        builder.ToTable("Counters");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Code).IsRequired();
        builder.Property(c => c.NormalizedCode).HasMaxLength(Counter.CodeMaxLength).IsRequired();
        builder.Property(c => c.Name).IsRequired();
        builder.HasOne<Branch>().WithMany().HasForeignKey(c => c.BranchId);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(c => c.DefaultWarehouseId);
        builder.HasIndex(c => new { c.BranchId, c.NormalizedCode }).IsUnique();
    }
}

internal sealed class TerminalConfiguration : IEntityTypeConfiguration<Terminal>
{
    public void Configure(EntityTypeBuilder<Terminal> builder)
    {
        builder.ToTable("Terminals");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Name).IsRequired();
        builder.Property(t => t.MachineName).IsRequired();
        builder.Property(t => t.NormalizedMachineName).IsRequired();
        builder.Property(t => t.KeyHash).HasMaxLength(Terminal.KeyHashLength).IsFixedLength();
        builder.HasOne<Branch>().WithMany().HasForeignKey(t => t.BranchId);
        builder.HasOne<Counter>().WithMany().HasForeignKey(t => t.CounterId);
        builder.HasIndex(t => t.NormalizedMachineName).IsUnique();
    }
}

internal sealed class BusinessSettingConfiguration : IEntityTypeConfiguration<BusinessSetting>
{
    public void Configure(EntityTypeBuilder<BusinessSetting> builder)
    {
        builder.ToTable("BusinessSettings");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Key).IsRequired();
        builder.Property(s => s.Value).IsRequired();
        builder.HasOne<Organization>().WithMany().HasForeignKey(s => s.OrganizationId);
        builder.HasOne<Branch>().WithMany().HasForeignKey(s => s.BranchId);
        // One organization-wide value and one value per branch for each key (NULLs are not equal in a unique index).
        builder.HasIndex(s => new { s.OrganizationId, s.Key }).IsUnique().HasFilter("\"BranchId\" IS NULL");
        builder.HasIndex(s => new { s.BranchId, s.Key }).IsUnique().HasFilter("\"BranchId\" IS NOT NULL");
    }
}

internal sealed class DocumentSequenceConfiguration : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> builder)
    {
        builder.ToTable("DocumentSequences");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Prefix).IsRequired();
        builder.HasOne<Branch>().WithMany().HasForeignKey(s => s.BranchId);
        builder.HasIndex(s => new { s.BranchId, s.DocumentType, s.Period }).IsUnique();
        builder.Check("CK_DocumentSequences_NextNumber", "\"NextNumber\" >= 1");
        builder.Check("CK_DocumentSequences_Padding", "\"Padding\" BETWEEN 1 AND 10");
    }
}

internal sealed class AppSettingConfiguration : IEntityTypeConfiguration<AppSetting>
{
    public void Configure(EntityTypeBuilder<AppSetting> builder)
    {
        builder.ToTable("AppSettings");
        builder.HasKey(s => s.Key);
        builder.Property(s => s.Key).HasMaxLength(100);
        builder.Property(s => s.Value).HasMaxLength(2000).IsRequired();
    }
}

internal sealed class BusinessLogoConfiguration : IEntityTypeConfiguration<BusinessLogo>
{
    public void Configure(EntityTypeBuilder<BusinessLogo> builder)
    {
        // The logo's id is the organization's id: at most one logo per organization.
        builder.ToTable("BusinessLogos", t =>
        {
            t.HasCheckConstraint("CK_BusinessLogos_ContentType", "\"ContentType\" IN ('image/png', 'image/jpeg')");
            t.HasCheckConstraint("CK_BusinessLogos_Size", $"length(\"Data\") BETWEEN 1 AND {BusinessLogo.MaxBytes}");
        });
        builder.HasKey(l => l.Id);
        builder.Property(l => l.ContentType).HasMaxLength(20).IsRequired();
        builder.Property(l => l.Data).IsRequired();
        builder.HasOne<Organization>().WithOne().HasForeignKey<BusinessLogo>(l => l.Id).OnDelete(DeleteBehavior.Cascade);
    }
}

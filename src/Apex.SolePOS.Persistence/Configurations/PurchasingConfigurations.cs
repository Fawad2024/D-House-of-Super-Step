using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Purchasing;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> builder)
    {
        builder.ToTable("Suppliers");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Code).IsRequired();
        builder.Property(s => s.NormalizedCode).HasMaxLength(Supplier.CodeMaxLength).IsRequired();
        builder.Property(s => s.Name).IsRequired();
        builder.Property(s => s.ContactPerson).HasMaxLength(Supplier.ContactMaxLength);
        builder.Property(s => s.CompanyName).HasMaxLength(Supplier.NameMaxLength);
        builder.Property(s => s.WhatsApp).HasMaxLength(Supplier.PhoneMaxLength);
        builder.Property(s => s.SalesTaxNumber).HasMaxLength(Supplier.TaxNumberMaxLength);
        builder.Property(s => s.Notes).HasMaxLength(Supplier.NotesMaxLength);
        builder.HasIndex(s => new { s.OrganizationId, s.NormalizedCode }).IsUnique();
        builder.HasIndex(s => s.Name);
        builder.HasOne<Organization>().WithMany().HasForeignKey(s => s.OrganizationId);
        builder.HasOne<Account>().WithMany().HasForeignKey(s => s.PayableAccountId);
        builder.Check("CK_Suppliers_PaymentTermsDays", "\"PaymentTermsDays\" BETWEEN 0 AND 365");
    }
}

internal sealed class SupplierProductReferenceConfiguration : IEntityTypeConfiguration<SupplierProductReference>
{
    public void Configure(EntityTypeBuilder<SupplierProductReference> builder)
    {
        builder.ToTable("SupplierProductReferences");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.SupplierArticleNumber).HasMaxLength(ArticleNumber.MaxLength).IsRequired();
        builder.Property(r => r.NormalizedSupplierArticleNumber).HasMaxLength(ArticleNumber.MaxLength).IsRequired();
        builder.Property(r => r.LastUnitCost).HasFourDecimals();
        // A supplier's reference points to one shop article; different suppliers may reuse the same reference.
        builder.HasIndex(r => new { r.SupplierId, r.NormalizedSupplierArticleNumber }).IsUnique();
        builder.HasIndex(r => r.ProductId);
        builder.HasIndex(r => r.NormalizedSupplierArticleNumber);
        builder.HasOne<Supplier>().WithMany().HasForeignKey(r => r.SupplierId);
        builder.HasOne<Product>().WithMany().HasForeignKey(r => r.ProductId);
    }
}

internal sealed class PurchaseOrderConfiguration : IEntityTypeConfiguration<PurchaseOrder>
{
    public void Configure(EntityTypeBuilder<PurchaseOrder> builder)
    {
        builder.ConfigureDocument("PurchaseOrders");
        builder.HasOne<Supplier>().WithMany().HasForeignKey(o => o.SupplierId);
        builder.HasIndex(o => o.SupplierId);
        builder.HasLines(o => o.Lines, l => l.PurchaseOrderId);
    }
}

internal sealed class PurchaseOrderLineConfiguration : IEntityTypeConfiguration<PurchaseOrderLine>
{
    public void Configure(EntityTypeBuilder<PurchaseOrderLine> builder)
    {
        builder.ConfigureLine("PurchaseOrderLines", l => new { l.PurchaseOrderId, l.LineNumber });
        builder.Property(l => l.UnitCost).HasFourDecimals();
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.Check("CK_PurchaseOrderLines_Quantity", "\"QuantityOrdered\" > 0");
    }
}

internal sealed class GoodsReceiptConfiguration : IEntityTypeConfiguration<GoodsReceipt>
{
    public void Configure(EntityTypeBuilder<GoodsReceipt> builder)
    {
        builder.ConfigureDocument("GoodsReceipts");
        builder.Property(g => g.SupplierDeliveryNote).HasMaxLength(Domain.Common.PostableDocument.NumberMaxLength * 2);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(g => g.WarehouseId);
        builder.HasOne<Supplier>().WithMany().HasForeignKey(g => g.SupplierId);
        builder.HasOne<PurchaseOrder>().WithMany().HasForeignKey(g => g.PurchaseOrderId);
        builder.HasIndex(g => g.SupplierId);
        builder.HasIndex(g => g.PurchaseOrderId);
        builder.HasLines(g => g.Lines, l => l.GoodsReceiptId);
    }
}

internal sealed class GoodsReceiptLineConfiguration : IEntityTypeConfiguration<GoodsReceiptLine>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptLine> builder)
    {
        builder.ConfigureLine("GoodsReceiptLines", l => new { l.GoodsReceiptId, l.LineNumber });
        builder.Property(l => l.UnitCost).HasFourDecimals();
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(l => l.PurchaseOrderLineId);
        builder.Ignore(l => l.LandedUnitCost);
        builder.Check("CK_GoodsReceiptLines_Quantity", "\"QuantityReceived\" > 0");
    }
}

internal sealed class PurchaseInvoiceConfiguration : IEntityTypeConfiguration<PurchaseInvoice>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoice> builder)
    {
        builder.ConfigureDocument("PurchaseInvoices");
        builder.Property(i => i.SupplierInvoiceNumber).HasMaxLength(Domain.Common.PostableDocument.NumberMaxLength * 2).IsRequired();
        builder.Property(i => i.NormalizedSupplierInvoiceNumber).HasMaxLength(Domain.Common.PostableDocument.NumberMaxLength * 2).IsRequired();
        // The same supplier bill cannot be entered twice.
        builder.HasIndex(i => new { i.SupplierId, i.NormalizedSupplierInvoiceNumber }).IsUnique();
        builder.HasOne<Supplier>().WithMany().HasForeignKey(i => i.SupplierId);
        builder.HasIndex(i => i.InvoiceDate);
        builder.HasLines(i => i.Lines, l => l.PurchaseInvoiceId);
        builder.Check("CK_PurchaseInvoices_DueDate", "\"DueDate\" IS NULL OR \"DueDate\" >= \"InvoiceDate\"");
    }
}

internal sealed class PurchaseInvoiceLineConfiguration : IEntityTypeConfiguration<PurchaseInvoiceLine>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoiceLine> builder)
    {
        builder.ConfigureLine("PurchaseInvoiceLines", l => new { l.PurchaseInvoiceId, l.LineNumber });
        builder.Property(l => l.UnitCost).HasFourDecimals();
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.Check("CK_PurchaseInvoiceLines_Quantity", "\"Quantity\" > 0");
    }
}

internal sealed class PurchaseReturnConfiguration : IEntityTypeConfiguration<PurchaseReturn>
{
    public void Configure(EntityTypeBuilder<PurchaseReturn> builder)
    {
        builder.ConfigureDocument("PurchaseReturns");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(r => r.WarehouseId);
        builder.HasOne<Supplier>().WithMany().HasForeignKey(r => r.SupplierId);
        builder.HasOne<PurchaseInvoice>().WithMany().HasForeignKey(r => r.PurchaseInvoiceId);
        builder.HasIndex(r => r.SupplierId);
        builder.HasLines(r => r.Lines, l => l.PurchaseReturnId);
    }
}

internal sealed class PurchaseReturnLineConfiguration : IEntityTypeConfiguration<PurchaseReturnLine>
{
    public void Configure(EntityTypeBuilder<PurchaseReturnLine> builder)
    {
        builder.ConfigureLine("PurchaseReturnLines", l => new { l.PurchaseReturnId, l.LineNumber });
        builder.Property(l => l.UnitCost).HasFourDecimals();
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.Check("CK_PurchaseReturnLines_Quantity", "\"Quantity\" > 0");
    }
}

internal sealed class SupplierPaymentConfiguration : IEntityTypeConfiguration<SupplierPayment>
{
    public void Configure(EntityTypeBuilder<SupplierPayment> builder)
    {
        builder.ConfigureDocument("SupplierPayments");
        builder.HasIndex(p => p.IdempotencyKey).IsUnique();
        builder.HasIndex(p => p.SupplierId);
        builder.HasOne<Supplier>().WithMany().HasForeignKey(p => p.SupplierId);
        builder.HasOne<PurchaseInvoice>().WithMany().HasForeignKey(p => p.PurchaseInvoiceId);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(p => p.PaymentMethodId);
        builder.HasOne<BankAccount>().WithMany().HasForeignKey(p => p.BankAccountId);
        builder.Check("CK_SupplierPayments_Amount", "\"Amount\" > 0");
    }
}

internal sealed class PurchaseInvoiceReceiptConfiguration : IEntityTypeConfiguration<PurchaseInvoiceReceipt>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoiceReceipt> builder)
    {
        builder.ToTable("PurchaseInvoiceReceipts");
        builder.HasKey(r => r.Id);
        // A receipt is billed once: its goods can never be paid for twice.
        builder.HasIndex(r => r.GoodsReceiptId).IsUnique();
        builder.HasIndex(r => r.PurchaseInvoiceId);
        builder.HasOne<PurchaseInvoice>().WithMany().HasForeignKey(r => r.PurchaseInvoiceId);
        builder.HasOne<GoodsReceipt>().WithMany().HasForeignKey(r => r.GoodsReceiptId);
    }
}

internal sealed class PurchaseOrderClosureConfiguration : IEntityTypeConfiguration<PurchaseOrderClosure>
{
    public void Configure(EntityTypeBuilder<PurchaseOrderClosure> builder)
    {
        builder.ToTable("PurchaseOrderClosures");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Reason).HasMaxLength(PurchaseOrderClosure.ReasonMaxLength);
        builder.HasIndex(c => c.PurchaseOrderId).IsUnique();
        builder.HasOne<PurchaseOrder>().WithMany().HasForeignKey(c => c.PurchaseOrderId);
        builder.HasOne<Domain.Identity.User>().WithMany().HasForeignKey(c => c.ClosedByUserId);
    }
}

internal sealed class SupplierLedgerEntryConfiguration : IEntityTypeConfiguration<SupplierLedgerEntry>
{
    public void Configure(EntityTypeBuilder<SupplierLedgerEntry> builder)
    {
        builder.ToTable("SupplierLedgerEntries");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.DocumentNumber).HasMaxLength(Domain.Common.PostableDocument.NumberMaxLength);
        builder.Property(e => e.Description).HasMaxLength(SupplierLedgerEntry.DescriptionMaxLength).IsRequired();
        builder.Ignore(e => e.Change);
        // One row per document: a document cannot change a supplier's account twice.
        builder.HasIndex(e => new { e.DocumentType, e.DocumentId }).IsUnique();
        builder.HasIndex(e => new { e.SupplierId, e.EntryDate });

        // A payment is taken back at most once.
        builder.HasIndex(e => e.ReversesEntryId).IsUnique().HasFilter("\"ReversesEntryId\" IS NOT NULL");
        builder.HasOne<SupplierLedgerEntry>().WithMany().HasForeignKey(e => e.ReversesEntryId);
        builder.HasOne<Branch>().WithMany().HasForeignKey(e => e.BranchId);
        builder.HasOne<Supplier>().WithMany().HasForeignKey(e => e.SupplierId);
        builder.HasOne<Domain.Identity.User>().WithMany().HasForeignKey(e => e.UserId);
        builder.Check("CK_SupplierLedgerEntries_Amounts",
            "\"Debit\" >= 0 AND \"Credit\" >= 0 AND ((\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0))");
        builder.Check("CK_SupplierLedgerEntries_DueDate", "\"DueDate\" IS NULL OR \"DueDate\" >= \"EntryDate\"");
    }
}

using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class InventoryBalanceConfiguration : IEntityTypeConfiguration<InventoryBalance>
{
    public void Configure(EntityTypeBuilder<InventoryBalance> builder)
    {
        builder.ToTable("InventoryBalances");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.AverageUnitCost).HasFourDecimals();
        // Negative only when a sale was allowed to take more than the stock (never by default).
        builder.Property(b => b.StockValue).AllowsNegative();
        builder.HasIndex(b => new { b.WarehouseId, b.ProductVariantId }).IsUnique();
        builder.HasIndex(b => b.ProductVariantId);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(b => b.WarehouseId);
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(b => b.ProductVariantId);
        builder.Ignore(b => b.QuantityAvailable);
        builder.Ignore(b => b.QuantityOwned);
        builder.Check("CK_InventoryBalances_QuantityReserved", "\"QuantityReserved\" >= 0");
        builder.Check("CK_InventoryBalances_QuantityDamaged", "\"QuantityDamaged\" >= 0");
        builder.Check("CK_InventoryBalances_QuantityInTransit", "\"QuantityInTransit\" >= 0");
    }
}

internal sealed class InventoryTransactionConfiguration : IEntityTypeConfiguration<InventoryTransaction>
{
    public void Configure(EntityTypeBuilder<InventoryTransaction> builder)
    {
        builder.ToTable("InventoryTransactions");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.UnitCost).HasFourDecimals();
        builder.Property(t => t.ValueChange).AllowsNegative();
        builder.Property(t => t.SourceDocumentNumber).HasMaxLength(Domain.Common.PostableDocument.NumberMaxLength);
        builder.HasOne<Branch>().WithMany().HasForeignKey(t => t.BranchId);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(t => t.WarehouseId);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(t => t.FromWarehouseId);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(t => t.ToWarehouseId);
        builder.HasOne<Product>().WithMany().HasForeignKey(t => t.ProductId);
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(t => t.ProductVariantId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.ApprovedByUserId);
        // With the amounts in it, stock and last sales are added up from the index alone, without reading every movement.
        builder.HasIndex(t => new { t.ProductVariantId, t.WarehouseId, t.State, t.Type, t.OccurredAtUtc, t.QuantityChange, t.ValueChange })
            .HasDatabaseName("IX_InventoryTransactions_StockTotals");
        builder.HasIndex(t => new { t.ProductId, t.OccurredAtUtc });
        builder.HasIndex(t => new { t.Type, t.OccurredAtUtc });
        builder.HasIndex(t => new { t.BusinessDate, t.SourceDocumentType, t.ProductId, t.ValueChange }).HasDatabaseName("IX_InventoryTransactions_CostByDay");
        builder.HasIndex(t => new { t.SourceDocumentType, t.SourceDocumentId });
        // A document line moves one kind of stock in a warehouse only once: a second posting of the same line is refused.
        builder.HasIndex(t => new { t.SourceDocumentType, t.SourceLineId, t.WarehouseId, t.Type, t.State }).IsUnique()
            .HasFilter("\"SourceLineId\" IS NOT NULL").HasDatabaseName("IX_InventoryTransactions_SourceLine");
        builder.Check("CK_InventoryTransactions_QuantityChange", "\"QuantityChange\" <> 0");
    }
}

internal sealed class InventoryReservationConfiguration : IEntityTypeConfiguration<InventoryReservation>
{
    public void Configure(EntityTypeBuilder<InventoryReservation> builder)
    {
        builder.ToTable("InventoryReservations");
        builder.HasKey(r => r.Id);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(r => r.WarehouseId);
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(r => r.ProductVariantId);
        builder.HasIndex(r => new { r.WarehouseId, r.ProductVariantId, r.ReleasedAtUtc });
        builder.HasIndex(r => r.SourceId);
        builder.Check("CK_InventoryReservations_Quantity", "\"Quantity\" > 0");
    }
}

internal sealed class StockAdjustmentConfiguration : IEntityTypeConfiguration<StockAdjustment>
{
    public void Configure(EntityTypeBuilder<StockAdjustment> builder)
    {
        builder.ConfigureDocument("StockAdjustments");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(a => a.WarehouseId);
        builder.HasLines(a => a.Lines, l => l.StockAdjustmentId);
        builder.HasIndex(a => a.AdjustmentDate);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ApprovedByUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.RequestedByUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.RejectedByUserId);
        builder.HasOne<ManagerApproval>().WithMany().HasForeignKey(a => a.ManagerApprovalId);
        builder.HasIndex(a => a.ApprovalRequestedAtUtc);
        builder.Ignore(a => a.IsAwaitingApproval);
    }
}

internal sealed class StockAdjustmentLineConfiguration : IEntityTypeConfiguration<StockAdjustmentLine>
{
    public void Configure(EntityTypeBuilder<StockAdjustmentLine> builder)
    {
        builder.ConfigureLine("StockAdjustmentLines", l => new { l.StockAdjustmentId, l.LineNumber });
        builder.Property(l => l.UnitCost).HasFourDecimals();
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.Check("CK_StockAdjustmentLines_QuantityChange", "\"QuantityChange\" <> 0");
    }
}

internal sealed class StockTransferConfiguration : IEntityTypeConfiguration<StockTransfer>
{
    public void Configure(EntityTypeBuilder<StockTransfer> builder)
    {
        builder.ConfigureDocument("StockTransfers");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(t => t.FromWarehouseId);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(t => t.ToWarehouseId);
        builder.HasOne<Branch>().WithMany().HasForeignKey(t => t.ToBranchId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.ApprovedByUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.DispatchedByUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.ReceivedByUserId);
        builder.HasLines(t => t.Lines, l => l.StockTransferId);
        builder.HasIndex(t => new { t.ToBranchId, t.Stage });
        builder.HasIndex(t => t.Stage);
        builder.Ignore(t => t.IsBranchTransfer);
        builder.Check("CK_StockTransfers_DifferentWarehouses", "\"FromWarehouseId\" <> \"ToWarehouseId\"");
    }
}

internal sealed class StockTransferLineConfiguration : IEntityTypeConfiguration<StockTransferLine>
{
    public void Configure(EntityTypeBuilder<StockTransferLine> builder)
    {
        builder.ConfigureLine("StockTransferLines", l => new { l.StockTransferId, l.LineNumber });
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.Property(l => l.DispatchedAtCost).HasFourDecimals();
        builder.HasIndex(l => new { l.StockTransferId, l.ProductVariantId }).IsUnique();
        builder.Ignore(l => l.ShortQuantity);
        builder.Ignore(l => l.ShortValue);
        builder.Check("CK_StockTransferLines_Quantity", "\"Quantity\" > 0");
        builder.Check("CK_StockTransferLines_ReceivedQuantity", "\"ReceivedQuantity\" IS NULL OR (\"ReceivedQuantity\" >= 0 AND \"ReceivedQuantity\" <= \"Quantity\")");
    }
}

internal sealed class StockCountConfiguration : IEntityTypeConfiguration<StockCount>
{
    public void Configure(EntityTypeBuilder<StockCount> builder)
    {
        builder.ConfigureDocument("StockCounts");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(c => c.WarehouseId);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.SubmittedByUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.ApprovedByUserId);
        builder.HasLines(c => c.Lines, l => l.StockCountId);
        builder.HasIndex(c => new { c.WarehouseId, c.Status });
        builder.Ignore(c => c.IsSubmitted);
    }
}

internal sealed class StockCountLineConfiguration : IEntityTypeConfiguration<StockCountLine>
{
    public void Configure(EntityTypeBuilder<StockCountLine> builder)
    {
        builder.ConfigureLine("StockCountLines", l => new { l.StockCountId, l.LineNumber });
        builder.HasOne<ProductVariant>().WithMany().HasForeignKey(l => l.ProductVariantId);
        builder.HasIndex(l => new { l.StockCountId, l.ProductVariantId }).IsUnique();
        builder.Property(l => l.UnitCost).HasFourDecimals();
        builder.Property(l => l.ValueChange).AllowsNegative();
        builder.Ignore(l => l.Difference);
        builder.Check("CK_StockCountLines_CountedQuantity", "\"CountedQuantity\" IS NULL OR \"CountedQuantity\" >= 0");
    }
}

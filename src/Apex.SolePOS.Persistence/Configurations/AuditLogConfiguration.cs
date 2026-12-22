using Apex.SolePOS.Domain.Auditing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLogEntry>
{
    public void Configure(EntityTypeBuilder<AuditLogEntry> builder)
    {
        // Append-only (IAppendOnly): the triggers were created in the InitialFoundation migration.
        builder.ToTable("AuditLogs");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Action).HasMaxLength(64).IsRequired();
        builder.Property(a => a.Username).HasMaxLength(64);
        builder.Property(a => a.EntityType).HasMaxLength(64);
        builder.Property(a => a.EntityId).HasMaxLength(64);
        builder.Property(a => a.Details).HasMaxLength(AuditLogEntry.DetailsMaxLength);
        builder.Property(a => a.MachineName).HasMaxLength(64).IsRequired();
        builder.Property(a => a.Counter).HasMaxLength(AuditLogEntry.CounterMaxLength);
        builder.Property(a => a.OldValues).HasMaxLength(AuditLogEntry.ValuesMaxLength);
        builder.Property(a => a.NewValues).HasMaxLength(AuditLogEntry.ValuesMaxLength);
        builder.Property(a => a.Reason).HasMaxLength(AuditLogEntry.ReasonMaxLength);
        builder.Property(a => a.ApprovedBy).HasMaxLength(AuditLogEntry.ApprovedByMaxLength);
        builder.HasIndex(a => a.OccurredAtUtc);
        builder.HasIndex(a => a.BranchId);
        builder.HasIndex(a => a.UserId);
    }
}

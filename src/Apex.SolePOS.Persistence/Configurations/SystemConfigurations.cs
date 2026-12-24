using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.SystemData;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class BackupHistoryConfiguration : IEntityTypeConfiguration<BackupHistory>
{
    public void Configure(EntityTypeBuilder<BackupHistory> builder)
    {
        builder.ToTable("BackupHistories");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.FilePath).HasMaxLength(BackupHistory.PathMaxLength).IsRequired();
        builder.Property(b => b.Sha256).HasMaxLength(64);
        builder.Property(b => b.Destination).HasMaxLength(BackupHistory.DestinationMaxLength);
        builder.Property(b => b.ErrorMessage).HasMaxLength(BackupHistory.ErrorMaxLength);
        builder.HasOne<User>().WithMany().HasForeignKey(b => b.UserId);
        builder.HasIndex(b => b.StartedAtUtc);
        builder.Check("CK_BackupHistories_SizeBytes", "\"SizeBytes\" >= 0");
    }
}

internal sealed class LicenseConfiguration : IEntityTypeConfiguration<License>
{
    public void Configure(EntityTypeBuilder<License> builder)
    {
        builder.ToTable("Licenses");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.LicenseKey).HasMaxLength(License.KeyMaxLength).IsRequired();
        builder.Property(l => l.LicensedTo).HasMaxLength(License.LicenseeMaxLength).IsRequired();
        builder.HasIndex(l => l.LicenseKey).IsUnique();
        builder.HasOne<Organization>().WithMany().HasForeignKey(l => l.OrganizationId);
        builder.Property(l => l.Document).HasMaxLength(License.DocumentMaxLength).IsRequired();
        builder.HasIndex(l => l.IsActive);
        builder.Check("CK_Licenses_Limits", "\"MaxBranches\" >= 1 AND \"MaxTerminals\" >= 1");
        builder.Check("CK_Licenses_GraceDays", "\"GraceDays\" BETWEEN 0 AND 90");
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notifications");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Type).IsRequired();
        builder.Property(n => n.Title).IsRequired();
        builder.Property(n => n.Message).IsRequired();
        builder.Property(n => n.Permission).HasMaxLength(Permission.CodeMaxLength);
        builder.HasOne<User>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Permission>().WithMany().HasForeignKey(n => n.Permission);
        builder.HasOne<Branch>().WithMany().HasForeignKey(n => n.BranchId);
        builder.HasIndex(n => new { n.UserId, n.ReadAtUtc });
        builder.HasIndex(n => n.CreatedAtUtc);
    }
}

internal sealed class PrintTemplateConfiguration : IEntityTypeConfiguration<PrintTemplate>
{
    public void Configure(EntityTypeBuilder<PrintTemplate> builder)
    {
        builder.ToTable("PrintTemplates");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Name).IsRequired();
        builder.Property(t => t.Content).IsRequired();
        builder.HasOne<Organization>().WithMany().HasForeignKey(t => t.OrganizationId);
        builder.HasOne<Branch>().WithMany().HasForeignKey(t => t.BranchId);
        builder.HasIndex(t => new { t.OrganizationId, t.Type });
        builder.Check("CK_PrintTemplates_PaperWidthMm", "\"PaperWidthMm\" BETWEEN 20 AND 300");
    }
}

internal sealed class PrintHistoryConfiguration : IEntityTypeConfiguration<PrintHistory>
{
    public void Configure(EntityTypeBuilder<PrintHistory> builder)
    {
        builder.ToTable("PrintHistories");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.PrinterName).IsRequired();
        builder.Property(p => p.DocumentNumber).HasMaxLength(Domain.Common.PostableDocument.NumberMaxLength);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId);
        builder.HasOne<PrintTemplate>().WithMany().HasForeignKey(p => p.PrintTemplateId);
        builder.HasIndex(p => new { p.DocumentType, p.DocumentId });
        builder.HasIndex(p => p.PrintedAtUtc);
        builder.Check("CK_PrintHistories_Copies", "\"Copies\" >= 1");
    }
}

internal sealed class IntegrationQueueConfiguration : IEntityTypeConfiguration<IntegrationQueueItem>
{
    public void Configure(EntityTypeBuilder<IntegrationQueueItem> builder)
    {
        builder.ToTable("IntegrationQueue");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Target).IsRequired();
        builder.Property(i => i.MessageType).IsRequired();
        builder.Property(i => i.DeduplicationKey).HasMaxLength(IntegrationQueueItem.KeyMaxLength).IsRequired();
        builder.Property(i => i.Payload).IsRequired();
        builder.Property(i => i.LastError).HasMaxLength(IntegrationQueueItem.ErrorMaxLength);
        // The same event is queued only once.
        builder.HasIndex(i => new { i.Target, i.DeduplicationKey }).IsUnique();
        builder.HasIndex(i => new { i.Status, i.NextAttemptAtUtc });
        builder.Check("CK_IntegrationQueue_Attempts", "\"Attempts\" >= 0");
    }
}

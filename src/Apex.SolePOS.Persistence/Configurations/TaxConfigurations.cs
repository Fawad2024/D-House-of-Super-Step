using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Tax;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class TaxCategoryRateConfiguration : IEntityTypeConfiguration<TaxCategoryRate>
{
    public void Configure(EntityTypeBuilder<TaxCategoryRate> builder)
    {
        builder.ToTable("TaxCategoryRates");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.RatePercent).HasFourDecimals();
        builder.HasOne<TaxCategory>().WithMany().HasForeignKey(r => r.TaxCategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.CreatedByUserId);

        // One rate per group and day: a second change on the same day is refused.
        builder.HasIndex(r => new { r.TaxCategoryId, r.EffectiveFrom }).IsUnique();
    }
}

internal sealed class FbrSubmissionConfiguration : IEntityTypeConfiguration<FbrSubmission>
{
    public void Configure(EntityTypeBuilder<FbrSubmission> builder)
    {
        builder.ToTable("FbrSubmissions", t => t.HasCheckConstraint("CK_FbrSubmissions_Attempts", "\"Attempts\" >= 0"));
        builder.HasKey(s => s.Id);
        builder.Property(s => s.DocumentNumber).HasMaxLength(FbrSubmission.NumberMaxLength).IsRequired();
        builder.Property(s => s.FbrInvoiceNumber).HasMaxLength(FbrSubmission.FbrNumberMaxLength);
        builder.Property(s => s.LastMessage).HasMaxLength(FbrSubmission.MessageMaxLength);
        builder.HasOne<Branch>().WithMany().HasForeignKey(s => s.BranchId);

        // A document is reported once; FBR's number is never given to two documents.
        builder.HasIndex(s => new { s.Kind, s.DocumentId }).IsUnique();
        builder.HasIndex(s => s.FbrInvoiceNumber).IsUnique();
        builder.HasIndex(s => new { s.Status, s.NextAttemptAtUtc });
        builder.HasIndex(s => s.QueuedAtUtc);
        builder.Check("CK_FbrSubmissions_Accepted", "(\"Status\" = 'Accepted') = (\"FbrInvoiceNumber\" IS NOT NULL)");
    }
}

internal sealed class FbrSubmissionAttemptConfiguration : IEntityTypeConfiguration<FbrSubmissionAttempt>
{
    public void Configure(EntityTypeBuilder<FbrSubmissionAttempt> builder)
    {
        builder.ToTable("FbrSubmissionAttempts", t => t.HasCheckConstraint("CK_FbrSubmissionAttempts_Number", "\"Number\" >= 1"));
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Message).HasMaxLength(FbrSubmission.MessageMaxLength).IsRequired();
        builder.HasOne<FbrSubmission>().WithMany().HasForeignKey(a => a.FbrSubmissionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => new { a.FbrSubmissionId, a.Number }).IsUnique();
        builder.HasIndex(a => a.AttemptedAtUtc);
    }
}

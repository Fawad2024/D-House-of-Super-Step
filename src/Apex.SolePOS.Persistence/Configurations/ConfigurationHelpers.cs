using System.Linq.Expressions;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

/// <summary>Configuration shared by many tables. Storage conventions (money, enums, versions) live in <c>StoreConventions</c>.</summary>
internal static class ConfigurationHelpers
{
    /// <summary>Master data with a name unique (case-insensitively) within the organization.</summary>
    public static void ConfigureNamedMaster<T>(this EntityTypeBuilder<T> builder, string table)
        where T : NamedMasterEntity
    {
        builder.ToTable(table);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Name).HasMaxLength(NamedMasterEntity.NameMaxLength).IsRequired();
        builder.Property(e => e.NormalizedName).HasMaxLength(NamedMasterEntity.NameMaxLength).IsRequired();
        builder.HasIndex(e => new { e.OrganizationId, e.NormalizedName }).IsUnique();
        builder.HasOne<Organization>().WithMany().HasForeignKey(e => e.OrganizationId);
    }

    /// <summary>A numbered document: unique number, branch, poster, and its lines (deleted with a draft).</summary>
    public static void ConfigureDocument<T>(this EntityTypeBuilder<T> builder, string table)
        where T : PostableDocument
    {
        builder.ToTable(table);
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Number).HasMaxLength(PostableDocument.NumberMaxLength);
        // Numbers come from each branch's own sequence, so they are unique within the branch.
        builder.HasIndex(d => new { d.BranchId, d.Number }).IsUnique();
        builder.HasIndex(d => new { d.BranchId, d.Status });
        builder.HasIndex(d => d.Number);
        builder.Property(d => d.Notes).HasMaxLength(PostableDocument.NotesMaxLength);
        builder.HasOne<Branch>().WithMany().HasForeignKey(d => d.BranchId);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.PostedByUserId);
        builder.Ignore(d => d.IsDraft);
    }

    public static void HasLines<TDocument, TLine>(this EntityTypeBuilder<TDocument> builder, Expression<Func<TDocument, IEnumerable<TLine>?>> lines,
        Expression<Func<TLine, object?>> foreignKey)
        where TDocument : PostableDocument
        where TLine : DocumentLine
    {
        builder.HasMany(lines).WithOne().HasForeignKey(foreignKey).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    /// <summary>A document line: unique line number within the document.</summary>
    public static void ConfigureLine<T>(this EntityTypeBuilder<T> builder, string table, Expression<Func<T, object?>> documentAndLineNumber)
        where T : DocumentLine
    {
        builder.ToTable(table, t => t.HasCheckConstraint($"CK_{table}_LineNumber", "\"LineNumber\" >= 1"));
        builder.HasKey(l => l.Id);
        builder.HasIndex(documentAndLineNumber).IsUnique();
    }

    public static void Check<T>(this EntityTypeBuilder<T> builder, string name, string sql)
        where T : class =>
        builder.ToTable(t => t.HasCheckConstraint(name, sql));
}

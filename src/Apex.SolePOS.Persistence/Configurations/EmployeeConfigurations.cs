using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class EmployeeConfiguration : IEntityTypeConfiguration<Employee>
{
    public void Configure(EntityTypeBuilder<Employee> builder)
    {
        builder.ToTable("Employees");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Code).IsRequired();
        builder.Property(e => e.NormalizedCode).HasMaxLength(Employee.CodeMaxLength).IsRequired();
        builder.Property(e => e.FullName).HasMaxLength(Employee.NameMaxLength).IsRequired();
        builder.HasIndex(e => new { e.OrganizationId, e.NormalizedCode }).IsUnique();
        // A user account belongs to at most one employee.
        builder.HasIndex(e => e.UserId).IsUnique().HasFilter("\"UserId\" IS NOT NULL");
        builder.HasIndex(e => e.Cnic);
        builder.HasOne<Organization>().WithMany().HasForeignKey(e => e.OrganizationId);
        builder.HasOne<Branch>().WithMany().HasForeignKey(e => e.BranchId);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId);
        builder.Check("CK_Employees_LeftOn", "\"LeftOn\" IS NULL OR \"LeftOn\" >= \"JoinedOn\"");
    }
}

internal sealed class AttendanceConfiguration : IEntityTypeConfiguration<Attendance>
{
    public void Configure(EntityTypeBuilder<Attendance> builder)
    {
        builder.ToTable("Attendances");
        builder.HasKey(a => a.Id);
        builder.HasIndex(a => new { a.EmployeeId, a.WorkDate }).IsUnique();
        builder.HasIndex(a => a.WorkDate);
        builder.HasOne<Employee>().WithMany().HasForeignKey(a => a.EmployeeId);
        builder.Check("CK_Attendances_CheckOut", "\"CheckOutUtc\" IS NULL OR \"CheckInUtc\" IS NULL OR \"CheckOutUtc\" >= \"CheckInUtc\"");
    }
}

internal sealed class CommissionRuleConfiguration : IEntityTypeConfiguration<CommissionRule>
{
    public void Configure(EntityTypeBuilder<CommissionRule> builder)
    {
        builder.ToTable("CommissionRules");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Name).IsRequired();
        builder.Property(r => r.Rate).HasFourDecimals();
        builder.HasOne<Domain.Organizations.Organization>().WithMany().HasForeignKey(r => r.OrganizationId);
        builder.HasOne<Employee>().WithMany().HasForeignKey(r => r.EmployeeId);
        builder.HasOne<Category>().WithMany().HasForeignKey(r => r.CategoryId);
        builder.HasOne<Brand>().WithMany().HasForeignKey(r => r.BrandId);
        builder.Check("CK_CommissionRules_Dates", "\"EndsOn\" IS NULL OR \"EndsOn\" >= \"StartsOn\"");
    }
}

internal sealed class CommissionTransactionConfiguration : IEntityTypeConfiguration<CommissionTransaction>
{
    public void Configure(EntityTypeBuilder<CommissionTransaction> builder)
    {
        builder.ToTable("CommissionTransactions");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.BaseAmount).AllowsNegative();
        builder.Property(t => t.CommissionAmount).AllowsNegative();
        builder.HasOne<Employee>().WithMany().HasForeignKey(t => t.EmployeeId);
        builder.HasOne<CommissionRule>().WithMany().HasForeignKey(t => t.CommissionRuleId);
        builder.HasOne<Sale>().WithMany().HasForeignKey(t => t.SaleId);
        builder.HasOne<SaleLine>().WithMany().HasForeignKey(t => t.SaleLineId);
        builder.HasOne<SaleReturn>().WithMany().HasForeignKey(t => t.SaleReturnId);
        builder.HasIndex(t => new { t.EmployeeId, t.BusinessDate });
    }
}

internal sealed class SalesTargetConfiguration : IEntityTypeConfiguration<SalesTarget>
{
    public void Configure(EntityTypeBuilder<SalesTarget> builder)
    {
        builder.ToTable("SalesTargets");
        builder.HasKey(t => t.Id);
        builder.HasOne<Branch>().WithMany().HasForeignKey(t => t.BranchId);
        builder.HasOne<Employee>().WithMany().HasForeignKey(t => t.EmployeeId);
        builder.HasIndex(t => new { t.BranchId, t.PeriodStart });
        builder.HasIndex(t => t.EmployeeId);
        builder.Check("CK_SalesTargets_Dates", "\"PeriodEnd\" >= \"PeriodStart\"");
        builder.Check("CK_SalesTargets_Quantity", "\"TargetQuantity\" IS NULL OR \"TargetQuantity\" >= 0");
    }
}

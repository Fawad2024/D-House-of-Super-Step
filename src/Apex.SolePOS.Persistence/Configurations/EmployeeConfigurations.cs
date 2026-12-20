using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Finance;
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
        builder.HasOne<CommissionRule>().WithMany().HasForeignKey(e => e.CommissionRuleId);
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

internal sealed class EmployeeLeaveConfiguration : IEntityTypeConfiguration<EmployeeLeave>
{
    public void Configure(EntityTypeBuilder<EmployeeLeave> builder)
    {
        builder.ToTable("EmployeeLeaves");
        builder.HasKey(l => l.Id);
        builder.HasIndex(l => new { l.EmployeeId, l.FirstDay });
        builder.HasOne<Employee>().WithMany().HasForeignKey(l => l.EmployeeId);
        builder.Check("CK_EmployeeLeaves_Days", "\"LastDay\" >= \"FirstDay\"");
    }
}

internal sealed class CommissionRuleConfiguration : IEntityTypeConfiguration<CommissionRule>
{
    public void Configure(EntityTypeBuilder<CommissionRule> builder)
    {
        builder.ToTable("CommissionRules");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Name).IsRequired();
        builder.Property(r => r.NormalizedName).HasMaxLength(NamedMasterEntity.NameMaxLength).IsRequired();
        builder.Property(r => r.Rate).HasFourDecimals();
        builder.HasIndex(r => new { r.OrganizationId, r.NormalizedName }).IsUnique();
        builder.HasOne<Domain.Organizations.Organization>().WithMany().HasForeignKey(r => r.OrganizationId);
        builder.HasMany(r => r.Categories).WithOne().HasForeignKey(c => c.CommissionRuleId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CommissionRuleCategoryConfiguration : IEntityTypeConfiguration<CommissionRuleCategory>
{
    public void Configure(EntityTypeBuilder<CommissionRuleCategory> builder)
    {
        builder.ToTable("CommissionRuleCategories");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Rate).HasFourDecimals();
        builder.HasIndex(c => new { c.CommissionRuleId, c.CategoryId }).IsUnique();
        builder.HasOne<Category>().WithMany().HasForeignKey(c => c.CategoryId);
    }
}

internal sealed class CommissionTransactionConfiguration : IEntityTypeConfiguration<CommissionTransaction>
{
    public void Configure(EntityTypeBuilder<CommissionTransaction> builder)
    {
        builder.ToTable("CommissionTransactions");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Pieces);
        builder.Property(t => t.BaseAmount).AllowsNegative();
        builder.Property(t => t.CommissionAmount).AllowsNegative();
        builder.HasOne<Employee>().WithMany().HasForeignKey(t => t.EmployeeId);
        builder.HasOne<CommissionRule>().WithMany().HasForeignKey(t => t.CommissionRuleId);
        builder.HasOne<Sale>().WithMany().HasForeignKey(t => t.SaleId);
        builder.HasOne<SaleLine>().WithMany().HasForeignKey(t => t.SaleLineId);
        builder.HasOne<SaleReturn>().WithMany().HasForeignKey(t => t.SaleReturnId);
        builder.HasOne<SaleReturnLine>().WithMany().HasForeignKey(t => t.SaleReturnLineId);
        builder.HasOne<EmployeePay>().WithMany().HasForeignKey(t => t.EmployeePayId);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);
        builder.HasIndex(t => new { t.EmployeeId, t.BusinessDate });
        // A sold item earns commission once, and each returned item takes it back once.
        builder.HasIndex(t => t.SaleLineId, "IX_CommissionTransactions_SaleLine_Earned").IsUnique().HasFilter("\"SaleLineId\" IS NOT NULL AND \"SaleReturnLineId\" IS NULL");
        builder.HasIndex(t => t.SaleReturnLineId).IsUnique().HasFilter("\"SaleReturnLineId\" IS NOT NULL");
    }
}

internal sealed class EmployeePayConfiguration : IEntityTypeConfiguration<EmployeePay>
{
    public void Configure(EntityTypeBuilder<EmployeePay> builder)
    {
        builder.ToTable("EmployeePays");
        builder.HasKey(p => p.Id);
        builder.HasOne<Employee>().WithMany().HasForeignKey(p => p.EmployeeId);
        builder.HasOne<Expense>().WithMany().HasForeignKey(p => p.ExpenseId);
        builder.HasOne<EmployeePay>().WithMany().HasForeignKey(p => p.ReversesPayId);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId);
        builder.HasIndex(p => p.ExpenseId).IsUnique();
        builder.HasIndex(p => p.ReversesPayId).IsUnique().HasFilter("\"ReversesPayId\" IS NOT NULL");
        builder.HasIndex(p => new { p.EmployeeId, p.Kind, p.Month, p.Attempt }).IsUnique().HasFilter("\"ReversesPayId\" IS NULL");
        builder.HasIndex(p => p.Month);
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
        builder.HasIndex(t => new { t.EmployeeId, t.PeriodStart }).IsUnique().HasFilter("\"EmployeeId\" IS NOT NULL");
        builder.Check("CK_SalesTargets_Dates", "\"PeriodEnd\" >= \"PeriodStart\"");
        builder.Check("CK_SalesTargets_Quantity", "\"TargetQuantity\" IS NULL OR \"TargetQuantity\" >= 0");
    }
}

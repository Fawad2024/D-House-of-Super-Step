using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.Username).HasMaxLength(User.UsernameMaxLength).IsRequired();
        builder.Property(u => u.NormalizedUsername).HasMaxLength(User.UsernameMaxLength).IsRequired();
        builder.HasIndex(u => u.NormalizedUsername).IsUnique();
        builder.Property(u => u.DisplayName).HasMaxLength(User.DisplayNameMaxLength).IsRequired();
        builder.Property(u => u.PasswordHash).HasMaxLength(256).IsRequired();
        builder.Property(u => u.Theme).HasMaxLength(16).IsRequired();
        builder.Property(u => u.NavigationMode).HasMaxLength(16).IsRequired();
        builder.Property(u => u.PinHash).HasMaxLength(256);
        builder.Property(u => u.RecoveryKeyHash).HasMaxLength(256);
        builder.HasMany(u => u.Roles).WithOne().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(u => u.Roles).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasMany(u => u.Branches).WithOne().HasForeignKey(b => b.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(u => u.Branches).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(u => u.PrimaryRole);
        builder.Check("CK_Users_FailedLoginCount", "\"FailedLoginCount\" >= 0");
    }
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        builder.ToTable("Roles");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Name).HasMaxLength(Role.NameMaxLength).IsRequired();
        builder.Property(r => r.NormalizedName).HasMaxLength(Role.NameMaxLength).IsRequired();
        builder.HasIndex(r => r.NormalizedName).IsUnique();
        builder.Property(r => r.Description).HasMaxLength(Role.DescriptionMaxLength).IsRequired();
        builder.Ignore(r => r.IsOwner);
        builder.Ignore(r => r.PermissionCodes);
        builder.HasMany(r => r.Permissions).WithOne().HasForeignKey(p => p.RoleId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(r => r.Permissions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> builder)
    {
        builder.ToTable("Permissions");
        builder.HasKey(p => p.Code);
        builder.Property(p => p.Code).HasMaxLength(Permission.CodeMaxLength);
        builder.Property(p => p.Group).IsRequired();
        builder.Property(p => p.Description).IsRequired();
        builder.HasIndex(p => p.Group);
    }
}

internal sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> builder)
    {
        builder.ToTable("RolePermissions");
        builder.HasKey(p => new { p.RoleId, p.Permission });
        builder.Property(p => p.Permission).HasMaxLength(Permission.CodeMaxLength).IsRequired();
        builder.HasOne<Permission>().WithMany().HasForeignKey(p => p.Permission).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> builder)
    {
        builder.ToTable("UserRoles");
        builder.HasKey(r => new { r.UserId, r.RoleId });
        builder.HasOne(r => r.Role).WithMany().HasForeignKey(r => r.RoleId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => r.RoleId);
    }
}

internal sealed class UserBranchConfiguration : IEntityTypeConfiguration<UserBranch>
{
    public void Configure(EntityTypeBuilder<UserBranch> builder)
    {
        builder.ToTable("UserBranches");
        builder.HasKey(b => new { b.UserId, b.BranchId });
        builder.HasOne<Branch>().WithMany().HasForeignKey(b => b.BranchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Counter>().WithMany().HasForeignKey(b => b.CounterId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(b => b.BranchId);
        builder.HasIndex(b => b.CounterId);
        builder.HasIndex(b => b.UserId).IsUnique().HasFilter("\"IsDefault\" = TRUE").HasDatabaseName("IX_UserBranches_SingleDefault");
    }
}

internal sealed class LoginHistoryConfiguration : IEntityTypeConfiguration<LoginHistory>
{
    public void Configure(EntityTypeBuilder<LoginHistory> builder)
    {
        builder.ToTable("LoginHistories");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.UsernameAttempted).IsRequired();
        builder.Property(l => l.Result).IsRequired();
        builder.Property(l => l.MachineName).IsRequired();
        // No foreign key to Users: the history keeps attempts for unknown user names too.
        builder.HasIndex(l => new { l.UserId, l.OccurredAtUtc });
        builder.HasIndex(l => l.OccurredAtUtc);
    }
}

internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.ToTable("UserSessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.MachineName).IsRequired();
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId);
        builder.HasOne<Branch>().WithMany().HasForeignKey(s => s.BranchId);
        builder.HasOne<Terminal>().WithMany().HasForeignKey(s => s.TerminalId);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.EndedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(s => new { s.UserId, s.EndedAtUtc });
        builder.HasIndex(s => s.EndedAtUtc);
        builder.HasIndex(s => s.TokenHash).IsUnique().HasFilter("\"TokenHash\" IS NOT NULL");
        builder.Ignore(s => s.IsOpen);
        builder.Check("CK_UserSessions_ExpiresAfterStart", "\"ExpiresAtUtc\" IS NULL OR \"ExpiresAtUtc\" > \"StartedAtUtc\"");
        builder.Check("CK_UserSessions_ApiToken", "\"Client\" <> 'Api' OR \"TokenHash\" IS NOT NULL");
        builder.Check("CK_UserSessions_EndAfterStart", "\"EndedAtUtc\" IS NULL OR \"EndedAtUtc\" >= \"StartedAtUtc\"");
    }
}

internal sealed class ManagerApprovalConfiguration : IEntityTypeConfiguration<ManagerApproval>
{
    public void Configure(EntityTypeBuilder<ManagerApproval> builder)
    {
        builder.ToTable("ManagerApprovals");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Permission).IsRequired();
        builder.Property(a => a.Action).IsRequired();
        builder.Property(a => a.RequestedByName).IsRequired();
        builder.Property(a => a.ApprovedByName).IsRequired();
        builder.Property(a => a.MachineName).IsRequired();
        // No foreign key to Permissions: a permission removed by a later version must not erase the record.
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ApprovedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Domain.Employees.Employee>().WithMany().HasForeignKey(a => a.RequestedByEmployeeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Domain.Employees.Employee>().WithMany().HasForeignKey(a => a.ApprovedByEmployeeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => a.ApprovedAtUtc);
        builder.HasIndex(a => a.RequestedByUserId);
        builder.HasIndex(a => a.ApprovedByUserId);
        builder.Check("CK_ManagerApprovals_NotSelf", "\"RequestedByUserId\" IS NULL OR \"RequestedByUserId\" <> \"ApprovedByUserId\"");
    }
}

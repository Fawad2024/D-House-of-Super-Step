using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Common;

/// <summary>The business and the branch this computer works for.</summary>
internal sealed record BranchContext(Organization Organization, Branch Branch)
{
    /// <summary>The Windows computer name, as stored for terminals, sessions and audit entries.</summary>
    public static string MachineName => Environment.MachineName;

    /// <summary>
    /// The branch of the terminal registered for this computer, or the organization's default branch when the computer
    /// is not registered. Null before first-run setup.
    /// </summary>
    public static async Task<BranchContext?> FindAsync(IAppDbContext db, bool tracking, CancellationToken cancellationToken)
    {
        var machine = Check.NormalizeKey(MachineName);
        var terminalBranchId = await db.Terminals.AsNoTracking()
            .Where(t => t.NormalizedMachineName == machine && t.IsActive)
            .Select(t => (Guid?)t.BranchId)
            .FirstOrDefaultAsync(cancellationToken);

        var branches = tracking ? db.Branches : db.Branches.AsNoTracking();
        var branch = terminalBranchId is { } id ? await branches.SingleOrDefaultAsync(b => b.Id == id && b.IsActive, cancellationToken) : null;
        branch ??= await branches.Where(b => b.IsActive)
            .OrderByDescending(b => b.IsDefault)
            .ThenBy(b => b.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (branch is null)
        {
            return null;
        }

        var organizations = tracking ? db.Organizations : db.Organizations.AsNoTracking();
        var organization = await organizations.SingleAsync(o => o.Id == branch.OrganizationId, cancellationToken);
        return new BranchContext(organization, branch);
    }

    public static async Task<BranchContext> GetAsync(IAppDbContext db, bool tracking, CancellationToken cancellationToken) =>
        await FindAsync(db, tracking, cancellationToken)
        ?? throw new NotFoundException("The business has not been set up yet. Complete first-run setup.");
}

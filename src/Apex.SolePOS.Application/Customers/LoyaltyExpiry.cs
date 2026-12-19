using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Customers;

/// <summary>Takes points that were not used in time off all customers when the application starts.</summary>
public static class LoyaltyExpiry
{
    /// <summary>Runs inside the caller's transaction. Returns how many points expired.</summary>
    public static async Task<int> RunAsync(IAppDbContext db, Guid organizationId, DateOnly today, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // The branch only names where the journal belongs; the default branch exists in every shop.
        if (await BranchContext.FindAsync(db, tracking: false, cancellationToken) is not { } context)
        {
            return 0;
        }

        return (await LoyaltyPosting.ExpireAllAsync(db, organizationId, context.Branch.Id, today, nowUtc, null, cancellationToken)).Points;
    }
}

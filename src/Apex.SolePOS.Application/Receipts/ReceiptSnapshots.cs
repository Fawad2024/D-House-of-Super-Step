using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Receipts;

/// <summary>Keeps the shop's details of the day a document was posted, for its receipt and every reprint.</summary>
internal static class ReceiptSnapshots
{
    /// <summary>Adds the snapshot to the same unit of work as the document (saved in the same transaction).</summary>
    public static async Task AddAsync(IAppDbContext db, ReceiptDocumentKind kind, Guid documentId, Guid branchId, DateTime now, CancellationToken cancellationToken)
    {
        var branch = await db.Branches.AsNoTracking().IgnoreQueryFilters().SingleAsync(b => b.Id == branchId, cancellationToken);
        var organization = await db.Organizations.AsNoTracking().SingleAsync(o => o.Id == branch.OrganizationId, cancellationToken);
        db.ReceiptSnapshots.Add(ReceiptSnapshot.Take(kind, documentId, branchId, now, organization.Name, Branch.ToDetails(organization, branch)));
    }

    /// <summary>
    /// The details printed on the document's receipt. Documents from before snapshots were kept use the details of their
    /// branch as they are now.
    /// </summary>
    public static async Task<BusinessDetails?> FindAsync(IAppDbContext db, ReceiptDocumentKind kind, Guid documentId, Guid branchId, CancellationToken cancellationToken)
    {
        var snapshot = await db.ReceiptSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.Kind == kind && s.DocumentId == documentId, cancellationToken);
        if (snapshot is not null)
        {
            return snapshot.ToDetails();
        }

        var branch = await db.Branches.AsNoTracking().IgnoreQueryFilters().SingleOrDefaultAsync(b => b.Id == branchId, cancellationToken);
        var organization = branch is null ? null : await db.Organizations.AsNoTracking().SingleOrDefaultAsync(o => o.Id == branch.OrganizationId, cancellationToken);
        return organization is null ? null : Branch.ToDetails(organization, branch!);
    }
}

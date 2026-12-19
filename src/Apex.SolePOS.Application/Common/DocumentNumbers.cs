using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Common;

/// <summary>
/// Hands out document numbers from <see cref="DocumentSequence"/> rows. Call it inside the transaction that posts the
/// document and save both together: if the posting fails, the number is not used. Two computers posting at the same
/// moment cannot receive the same number: the sequence row's version makes the second save fail with a concurrency
/// error, and the posting is retried.
/// </summary>
internal static class DocumentNumbers
{
    public static async Task<string> NextAsync(IAppDbContext db, Branch branch, DocumentType type, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(branch);
        var sequence = await db.DocumentSequences
            .SingleOrDefaultAsync(s => s.BranchId == branch.Id && s.DocumentType == type && s.Period == 0, cancellationToken);
        if (sequence is null)
        {
            sequence = new DocumentSequence(branch.Id, type, PrefixFor(branch, type));
            db.DocumentSequences.Add(sequence);
        }

        return sequence.Allocate();
    }

    /// <summary>Sales use the branch's invoice prefix; other documents a fixed prefix such as GRN- or JV-.</summary>
    public static string PrefixFor(Branch branch, DocumentType type) =>
        type == DocumentType.Sale ? branch.InvoicePrefix : DocumentSequence.DefaultPrefix(type);
}

using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Services;

public sealed record StatusBarInfo(string? BusinessName, string? BranchName, DateTime? LastBackupUtc);

/// <summary>The operations of <see cref="StatusBarService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IStatusBarService
{
    Task<StatusBarInfo> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The small amount of information shown in the main window's status bar. Reading it also proves the database is
/// reachable: a failure here means the status bar shows the database as unavailable.
/// </summary>
public sealed class StatusBarService(IAppDbContextFactory dbFactory, BackupService backupService, IUserContext userContext) : IStatusBarService
{
    public async Task<StatusBarInfo> GetAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.FindAsync(db, tracking: false, cancellationToken);
        var backup = await backupService.GetLastBackupAsync(cancellationToken);
        return new StatusBarInfo(context?.Organization.Name, context?.Branch.Name, backup.LastBackupUtc);
    }
}

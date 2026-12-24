using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Persistence;

/// <summary>
/// Creates a short-lived <see cref="AppDbContext"/> for each application operation. While a restore runs
/// (<see cref="MaintenanceMode"/>), only the restore itself may open the database.
/// </summary>
public sealed class AppDbContextFactory(DbContextOptions<AppDbContext> options, TimeProvider timeProvider, IUserContext userContext,
    MaintenanceMode? maintenance = null, Application.Licensing.LicenseRestriction? license = null)
    : IAppDbContextFactory
{
    public IAppDbContext CreateDbContext() => CreateContext();

    public AppDbContext CreateContext()
    {
        if (maintenance is { AllowsAccess: false })
        {
            throw new AppValidationException("The data is being restored from a backup. Wait until the program restarts.");
        }

        return new(options, timeProvider, userContext) { LicenseRestriction = license };
    }
}

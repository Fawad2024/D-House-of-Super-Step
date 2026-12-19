using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Persistence;

/// <summary>Creates a short-lived <see cref="AppDbContext"/> for each application operation.</summary>
public sealed class AppDbContextFactory(DbContextOptions<AppDbContext> options, TimeProvider timeProvider, IUserContext userContext)
    : IAppDbContextFactory
{
    public IAppDbContext CreateDbContext() => CreateContext();

    public AppDbContext CreateContext() => new(options, timeProvider, userContext);
}

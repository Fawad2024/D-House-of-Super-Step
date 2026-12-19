using Microsoft.EntityFrameworkCore.Design;

namespace Apex.SolePOS.Persistence.PostgreSql;

/// <summary>
/// Used only by the <c>dotnet ef</c> tools to create PostgreSQL migrations. Creating a migration or a script does not
/// connect, so the connection string names no real server or credentials.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(DependencyInjection.CreateOptions("Host=localhost;Database=apex_solepos_design"), TimeProvider.System, userContext: null);
}

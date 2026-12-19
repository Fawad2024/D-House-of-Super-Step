using Apex.SolePOS.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Apex.SolePOS.Persistence.PostgreSql;

public static class DependencyInjection
{
    /// <summary>
    /// Network mode: a PostgreSQL server. The connection string comes from configuration or the environment, never from
    /// source code. Backups are the server's job (pg_dump or the host's snapshots), so no <see cref="IDatabaseBackup"/>
    /// is registered here.
    /// </summary>
    public static IServiceCollection AddPostgreSqlPersistence(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(CreateOptions(connectionString));
        services.AddSingleton<AppDbContextFactory>();
        services.AddSingleton<IAppDbContextFactory>(sp => sp.GetRequiredService<AppDbContextFactory>());
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        return services;
    }

    /// <summary>Options for the PostgreSQL provider with this assembly's migrations.</summary>
    public static DbContextOptions<AppDbContext> CreateOptions(string connectionString) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsAssembly(typeof(DependencyInjection).Assembly.GetName().Name)
                .EnableRetryOnFailure(maxRetryCount: 3)
                .CommandTimeout(30))
            .Options;
}

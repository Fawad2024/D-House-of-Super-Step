using Apex.SolePOS.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Apex.SolePOS.Persistence.PostgreSql;

public static class DependencyInjection
{
    /// <summary>
    /// Network mode: a PostgreSQL server. The connection string comes from configuration or the environment, never from
    /// source code. Backups use pg_dump (<see cref="PostgreSqlDatabaseBackup"/>); a PostgreSQL database is restored by
    /// the server's administrator with pg_restore (see the recovery guide), not from the program.
    /// </summary>
    public static IServiceCollection AddPostgreSqlPersistence(this IServiceCollection services, string connectionString, string? pgDumpPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(CreateOptions(connectionString));
        services.AddSingleton<AppDbContextFactory>();
        services.AddSingleton<IAppDbContextFactory>(sp => sp.GetRequiredService<AppDbContextFactory>());
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<IDatabaseBackup>(new PostgreSqlDatabaseBackup(connectionString, pgDumpPath));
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

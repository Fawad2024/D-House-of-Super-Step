using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Persistence.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Apex.SolePOS.Persistence;

public static class DependencyInjection
{
    /// <summary>Standalone mode: a local SQLite database file.</summary>
    public static IServiceCollection AddSqlitePersistence(this IServiceCollection services, string databaseFile)
    {
        var connection = new SqliteConnectionInfo(databaseFile);
        var directory = Path.GetDirectoryName(connection.DatabaseFile);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection.ConnectionString)
            .AddInterceptors(SqlitePragmaInterceptor.Instance)
            .Options;

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(connection);
        services.AddSingleton(options);
        services.AddSingleton<AppDbContextFactory>();
        services.AddSingleton<IAppDbContextFactory>(sp => sp.GetRequiredService<AppDbContextFactory>());
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<IDatabaseBackup, SqliteDatabaseBackup>();
        services.AddSingleton<IDatabaseRestore, SqliteDatabaseRestore>();
        services.AddTransient<Application.Backups.RestoreService>(); // restoring from the program is for the SQLite database
        return services;
    }
}

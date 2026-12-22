using Apex.SolePOS.Infrastructure.Environment;
using Apex.SolePOS.Persistence;
using Apex.SolePOS.Persistence.Transfer;

namespace Apex.SolePOS.Api;

/// <summary>
/// <c>Apex.SolePOS.Api.exe migrate-sqlite --source "D:\apexsolepos.db"</c>, run once on the server computer (in the
/// server's folder, as an administrator, with the service stopped): moves a standalone shop's data into the server's
/// empty PostgreSQL database, checks it and writes a report. The original file is only read.
/// </summary>
public static class MigrationCommand
{
    public const string Name = "migrate-sqlite";

    public static async Task<int> RunAsync(string[] args, IConfiguration configuration, AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(paths);
        var at = Array.IndexOf(args, "--source");
        if (at < 0 || at + 1 >= args.Length)
        {
            Console.Error.WriteLine($"Usage: Apex.SolePOS.Api.exe {Name} --source <path of the shop's apexsolepos.db>");
            return 2;
        }

        if (!string.Equals(configuration["Database:Provider"], "PostgreSql", StringComparison.OrdinalIgnoreCase)
            || configuration.GetConnectionString("Apex") is not { Length: > 0 } connectionString)
        {
            Console.Error.WriteLine("The server must be set up for PostgreSQL first (Database:Provider and ConnectionStrings:Apex; see the deployment guide).");
            return 2;
        }

        var options = Persistence.PostgreSql.DependencyInjection.CreateOptions(connectionString);
        var progress = new Progress<string>(Console.WriteLine);
        try
        {
            var result = await SqliteDataMigration.RunAsync(args[at + 1], () => new AppDbContext(options, TimeProvider.System, null),
                Path.Combine(paths.DataRoot, "Migration"), TimeProvider.System, progress);
            Console.WriteLine();
            Console.WriteLine(result.Report.ToText());
            Console.WriteLine();
            Console.WriteLine($"Report saved: {result.ReportFile}");
            return result.Succeeded ? 0 : 1;
        }
        catch (Exception ex) when (ex is Application.Common.AppValidationException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}

using Apex.SolePOS.Application.Licensing;
using System.Diagnostics;
using Apex.SolePOS.Application;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Infrastructure.Security;
using Apex.SolePOS.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.Benchmark;

/// <summary>The program's real services on the benchmark's own database file.</summary>
internal sealed class BenchmarkHost : IAsyncDisposable
{
    public const string Owner = "benchmark";
    private readonly ServiceProvider _provider;

    private BenchmarkHost(string folder)
    {
        DatabaseFile = Path.Combine(folder, "Data", "apexsolepos.db");
        var session = new CurrentSession();
        var services = new ServiceCollection();
        services.AddLogging();
        // APEX_BENCHMARK_SQL=300 also prints every query that took 300 ms or longer.
        if (int.TryParse(Environment.GetEnvironmentVariable("APEX_BENCHMARK_SQL"), out var milliseconds))
        {
            DiagnosticListener.AllListeners.Subscribe(new SlowQueries(milliseconds));
        }

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(session);
        services.AddSingleton<IUserContext>(session);
        services.AddSingleton(new LicensingPolicy(false, "Benchmark")); // years of invented sales
        services.AddApplication();
        services.AddSingleton<IPasswordHasher>(new Pbkdf2PasswordHasher());
        services.AddSqlitePersistence(DatabaseFile);
        services.AddSingleton<IProductSpreadsheet, Infrastructure.Spreadsheets.ProductSpreadsheet>();
        services.AddSingleton<IReportExporter, Infrastructure.Spreadsheets.ReportExporter>();
        services.AddSingleton<ISecretProtector, WindowsSecretProtector>();
        services.AddSingleton<IEmailSender, NoEmail>();
        _provider = services.BuildServiceProvider();
    }

    public string DatabaseFile { get; }

    /// <summary>The owner's password of the invented shop: from the environment, never stored here.</summary>
    public static string Password => Environment.GetEnvironmentVariable("APEX_BENCHMARK_PASSWORD") is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException("Set APEX_BENCHMARK_PASSWORD to any test password first.");

    public T Get<T>() where T : notnull => _provider.GetRequiredService<T>();

    public static async Task<BenchmarkHost> OpenAsync(string folder, bool signIn = true)
    {
        var host = new BenchmarkHost(folder);
        await host.Get<IDatabaseInitializer>().InitializeAsync();
        if (signIn)
        {
            var result = await host.Get<AuthenticationService>().LoginAsync(Owner, Password);
            host.Get<CurrentSession>().SignIn(result.User ?? throw new InvalidOperationException(result.Message));
        }

        return host;
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    /// <summary>The benchmark never sends anything.</summary>
    private sealed class NoEmail : IEmailSender
    {
        public Task SendAsync(EmailAccount account, EmailMessage message, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class SlowQueries(int milliseconds) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == DbLoggerCategory.Name)
            {
                value.Subscribe(this);
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            // For a query this is the time to its first row; what the program does with the rows comes on top.
            if (value.Value is CommandExecutedEventData command && command.Duration.TotalMilliseconds >= milliseconds)
            {
                Console.WriteLine($"    {command.Duration.TotalMilliseconds:0} ms: {command.Command.CommandText}");
            }
            else if (value.Value is DataReaderDisposingEventData reader && reader.Duration.TotalMilliseconds >= milliseconds)
            {
                Console.WriteLine($"    {reader.Duration.TotalMilliseconds:0} ms reading {reader.ReadCount} rows: {reader.Command.CommandText}");
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}

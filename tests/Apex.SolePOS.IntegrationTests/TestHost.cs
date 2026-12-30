using Apex.SolePOS.Application.Licensing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Apex.SolePOS.Application;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Infrastructure.Security;
using Apex.SolePOS.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>A clock the tests can move forward.</summary>
public sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; private set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>A mail server that keeps what it is given, or refuses it.</summary>
public sealed class FakeMail : IEmailSender
{
    public List<(EmailAccount Account, EmailMessage Message)> Sent { get; } = [];
    public string? Refuse { get; set; }

    public Task SendAsync(EmailAccount account, EmailMessage message, CancellationToken cancellationToken = default)
    {
        if (Refuse is { } reason)
        {
            throw new EmailException(reason);
        }

        Sent.Add((account, message));
        return Task.CompletedTask;
    }
}

/// <summary>
/// Wires the real application, infrastructure and persistence services against a fresh SQLite database file,
/// with real migrations, triggers and constraints.
/// </summary>
public sealed class TestHost : IAsyncDisposable
{
    public const string AdminUsername = "admin";
    public const string AdminPassword = "Admin12345";

    private readonly ServiceProvider _provider;
    private readonly string? _postgreSql;

    private TestHost(string directory, Action<IServiceCollection>? configure = null)
    {
        Directory = directory;
        DatabaseFile = Path.Combine(directory, "test.db");
        Clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 13, 5, 0, 0, TimeSpan.Zero));
        Session = new CurrentSession();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton(Session);
        services.AddSingleton<IUserContext>(Session);
        configure?.Invoke(services);
        // Tests of other features run over months of shop time; LicensingTests switch licensing on.
        services.TryAddSingleton(new LicensingPolicy(false, "Test"));
        services.AddApplication();
        // A low work factor keeps the tests fast; production uses Pbkdf2PasswordHasher.DefaultIterations.
        services.AddSingleton<IPasswordHasher>(new Pbkdf2PasswordHasher(iterations: 10_000));
        _postgreSql = PostgreSqlTestDatabase.ForEverything ? PostgreSqlTestDatabase.NewConnection() : null;
        if (_postgreSql is null)
        {
            services.AddSqlitePersistence(DatabaseFile);
        }
        else
        {
            Persistence.PostgreSql.DependencyInjection.AddPostgreSqlPersistence(services, _postgreSql);
        }

        services.AddSingleton<IProductSpreadsheet, Apex.SolePOS.Infrastructure.Spreadsheets.ProductSpreadsheet>();
        services.AddSingleton<IReportExporter, Apex.SolePOS.Infrastructure.Spreadsheets.ReportExporter>();
        services.AddSingleton<ISecretProtector, WindowsSecretProtector>();
        services.AddSingleton(Mail);
        services.AddSingleton<IEmailSender>(Mail);
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    public string Directory { get; }
    public string DatabaseFile { get; }
    public ManualTimeProvider Clock { get; }
    public CurrentSession Session { get; }

    /// <summary>Keeps the messages instead of sending them.</summary>
    public FakeMail Mail { get; } = new();

    /// <param name="initialize">False leaves the database file empty (for migration upgrade tests).</param>
    /// <param name="configure">Services registered before the application's own (e.g. a licensing policy).</param>
    public static async Task<TestHost> CreateAsync(bool initialize = true, Action<IServiceCollection>? configure = null)
    {
        var host = new TestHost(NewDirectory(), configure);
        if (initialize)
        {
            // Migrating the full schema takes about a second, so each test starts from a copy of a database migrated
            // once per test run. The initializer still runs on the copy (no pending migrations: permissions and roles
            // are synchronised, WAL is set), exactly as at an application start.
            if (host._postgreSql is { } connection)
            {
                await PostgreSqlTestDatabase.CopyTemplateAsync(connection);
            }
            else
            {
                File.Copy(await Template.Value, host.DatabaseFile);
            }

            await host.Get<IDatabaseInitializer>().InitializeAsync();
        }

        return host;
    }

    private static readonly Lazy<Task<string>> Template = new(CreateTemplateAsync);

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<string> CreateTemplateAsync()
    {
        var template = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", $"template-{Guid.NewGuid():N}.db");
        var builder = new TestHost(NewDirectory());
        await using (builder)
        {
            await builder.Get<IDatabaseInitializer>().InitializeAsync();
            await using (var db = builder.CreateDbContext())
            {
                // A single self-contained file: fold the write-ahead log into it before copying.
                await db.Database.OpenConnectionAsync();
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode = DELETE;";
                await command.ExecuteNonQueryAsync();
            }

            SqliteConnection.ClearAllPools();
            File.Copy(builder.DatabaseFile, template);
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => File.Delete(template);
        return template;
    }

    public IServiceProvider Services => _provider;

    public T Get<T>() where T : notnull => _provider.GetRequiredService<T>();

    public AppDbContext CreateDbContext() => Get<AppDbContextFactory>().CreateContext();

    public string BackupFolder => Path.Combine(Directory, "Backups");

    /// <summary>The recovery key returned by the last <see cref="CompleteSetupAsync"/>.</summary>
    public string? RecoveryKey { get; private set; }

    /// <summary>A complete, valid first-run request (as the wizard sends it); tests change parts with <c>with</c>.</summary>
    public SetupRequest SetupRequest() => new(
        InstallationMode.Standalone,
        new BusinessDetails("D House of Super Steps", "Main Branch", "BA Mall, Airport Road, Quetta", ReceiptFooter: "Thank you!"),
        Logo: null,
        new AdministratorAccount("Shop Owner", AdminUsername, AdminPassword, AdminPassword),
        new OpeningSetup("Main Store", 0m, BankAccount: null),
        HardwareSettings.None,
        new BackupSettings(BackupFolder, BackupSchedule.Daily, new TimeOnly(21, 0), 30));

    public async Task<SetupResult> CompleteSetupAsync(SetupRequest? request = null)
    {
        var result = await Get<SetupService>().CompleteSetupAsync(request ?? SetupRequest());
        RecoveryKey = result.RecoveryKey;
        return result;
    }

    /// <summary>Signs in and puts the user in the session, as the desktop app does.</summary>
    public async Task<AuthenticatedUser> SignInAsync(string username, string password)
    {
        var result = await Get<AuthenticationService>().LoginAsync(username, password);
        Assert.True(result.Succeeded, result.Message);
        Session.SignIn(result.User!);
        return result.User!;
    }

    public async Task<AuthenticatedUser> SetUpAndSignInAsAdminAsync()
    {
        await CompleteSetupAsync();
        return await SignInAsync(AdminUsername, AdminPassword);
    }

    /// <summary>Creates a user (as the signed-in administrator), then signs in as that user and replaces the temporary password.</summary>
    public async Task<AuthenticatedUser> CreateAndSignInAsync(string username, Guid roleId, string password = "Staff12345")
    {
        const string temporary = "Temp12345";
        await Get<UserManagementService>().CreateUserAsync(new CreateUserRequest(username, username, roleId, temporary, temporary));
        Session.SignOut();
        await SignInAsync(username, temporary);
        var updated = await Get<AuthenticationService>().ChangePasswordAsync(temporary, password, password);
        Session.SignIn(updated);
        return updated;
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (_postgreSql is not null)
        {
            await PostgreSqlTestDatabase.DropAsync(_postgreSql);
        }

        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a file may still be held briefly by the OS.
        }
    }
}

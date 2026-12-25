using System.Windows;
using System.Windows.Threading;
using Apex.SolePOS.Application;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Hardware.Printing;
using Apex.SolePOS.Infrastructure;
using Apex.SolePOS.Infrastructure.Environment;
using Apex.SolePOS.Infrastructure.Network;
using Apex.SolePOS.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Events;

namespace Apex.SolePOS.Desktop;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Disposed in OnExit; Application is not IDisposable.")]
public partial class App
{
    private const string SingleInstanceMutexName = "Local\\ApexSolePOS.Desktop.SingleInstance";
    private Mutex? _singleInstanceMutex;
    private IHost? _host;
    private SplashScreen? _splash;

    /// <summary>Starts the program again (after a restore): the new copy waits until this one has closed.</summary>
    public static void Restart()
    {
        if (Environment.ProcessPath is { } program)
        {
            Services.WindowsShell.StartProcess(new System.Diagnostics.ProcessStartInfo(program)
            {
                ArgumentList = { RestartAfterArgument, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                UseShellExecute = false,
            });
        }

        Services.WindowsShell.CloseProgram();
    }

    /// <summary>
    /// Closes the program so that a started setup can replace it. The backup was made just before, so the backup when
    /// closing is not made again.
    /// </summary>
    public static void CloseForUpdate()
    {
        Log.Information("Closing for the program update");
        Services.WindowsShell.CloseProgram();
    }

    private const string RestartAfterArgument = "--restart-after";

    /// <summary>Used by the installer after copying the files (see <see cref="InstallationCheck"/>); shows no window.</summary>
    private const string InstallationCheckArgument = "--check-installation";

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        UiLanguage.ApplyCulture(); // English (Pakistan) with dd-MMM-yyyy dates
        WaitForPreviousCopy(e.Args);
        if (e.Args.Contains(InstallationCheckArgument, StringComparer.OrdinalIgnoreCase))
        {
            await RunInstallationCheckAsync(e.Args);
            return;
        }

        var headless = e.Args.Contains(WindowsBackupTask.Argument, StringComparer.OrdinalIgnoreCase);

        // One copy per Windows session: two copies could post the same transaction twice.
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // The Windows backup task does nothing while the program is open: the open program makes the backups.
            if (!headless)
            {
                MessageBox.Show("The application is already running. Look for it on the taskbar.", ProductInfo.EngineName,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        if (headless)
        {
            await RunScheduledBackupAsync(e.Args);
            return;
        }

        Resources["BrandLogoDescription"] = BrandingOptions.From(BrandInfo.Current).LogoDescription;
        LogoResources.Apply(null); // the official logo until the shop's own logo (if any) is read from the database

        // The splash (the official logo) appears at once while the database is opened and checked.
        _splash = new SplashScreen(typeof(App).Assembly, "Assets/splash.png");
        _splash.Show(autoClose: false, topMost: false);

        try
        {
            _host = BuildHost(e.Args);
            RegisterGlobalExceptionHandlers();

            // Network mode: the server keeps its own database up to date; this computer has none.
            if (!_host.Services.GetRequiredService<DesktopDeployment>().IsNetwork)
            {
                await _host.Services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
                await RefreshLicenseAsync(_host.Services);
                if (await _host.Services.GetRequiredService<Application.Backups.IRestoreService>().ReviewInterruptedRestoreAsync() is { } restoreNote)
                {
                    CloseSplash();
                    MessageBox.Show(restoreNote, ProductInfo.EngineName, MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                if (await _host.Services.GetRequiredService<UpdateManager>().ReviewLastUpdateAsync() is { } update)
                {
                    CloseSplash();
                    MessageBox.Show(update.Message, ProductInfo.EngineName, MessageBoxButton.OK, update.Succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
                }
            }

            await _host.Services.GetRequiredService<ShellCoordinator>().StartAsync();
            CloseSplash();
        }
        catch (Exception ex)
        {
            CloseSplash();
            Log.Fatal(ex, "Application failed to start");
            var advice = _host?.Services.GetService<UpdateEnvironment>() is { } updates ? UpdateManager.RecoveryAdvice(updates.MarkerFile) : null;
            MessageBox.Show(UserMessages.ForStartup(ex) + (advice is null ? string.Empty : "\n\n" + advice), ProductInfo.EngineName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static IHost BuildHost(string[] args)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppContext.BaseDirectory,
            Args = args,
        });
        builder.Configuration.AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
        builder.Configuration.AddJsonFile("installation.json", optional: true, reloadOnChange: false); // written by the installer

        var paths = new AppPaths(builder.Configuration["Storage:DataRoot"]);
        paths.EnsureCreated();
        ConfigureLogging(builder.Configuration, paths);
        Log.Information("Starting {Engine} {Version}. Data folder: {DataRoot}", ProductInfo.EngineName, ProductInfo.Version, paths.DataRoot);
        ConfigureServices(builder.Services, builder.Configuration, paths);
        return builder.Build();
    }

    /// <summary>
    /// Started by the Windows scheduled task while the program is closed: makes the automatic backup if one is due
    /// (daily, weekly or monthly), without any window, and exits. A failure is logged and recorded in the backup
    /// history, so the dashboard reports it at the next start.
    /// </summary>
    private async Task RunScheduledBackupAsync(string[] args)
    {
        try
        {
            _host = BuildHost(args);
            if (_host.Services.GetRequiredService<DesktopDeployment>().IsNetwork)
            {
                Log.Information("Windows backup task: this computer works with the shop server, which makes the backups");
                Shutdown(0);
                return;
            }

            await _host.Services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
            var result = await _host.Services.GetRequiredService<Application.Services.IBackupService>().RunScheduledBackupIfDueAsync(fromWindowsTask: true);
            Log.Information(result is null ? "Windows backup task: no backup due" : "Windows backup task: backup saved to {Path}", result?.Path);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Windows backup task failed");
            Shutdown(1);
        }
    }

    /// <summary>
    /// Checks the installation for the installer and ends with a code it understands: the database engine, the data folder,
    /// the shop's data, and that all parts of the program fit together. It changes no data; the result is also written to <c>Logs\installation-check.txt</c> for support.
    /// </summary>
    private async Task RunInstallationCheckAsync(string[] args)
    {
        var result = InstallationCheckResult.ProgramDamaged;
        try
        {
            var settings = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", optional: true).Build();
            var paths = new AppPaths(settings["Storage:DataRoot"]);
            (result, var detail) = await InstallationCheck.RunAsync(paths.DataDirectory, paths.DatabaseFile);
            if (result != InstallationCheckResult.DataFolderNotWritable)
            {
                paths.EnsureCreated();
                try
                {
                    // The same start as every day, up to opening the database.
                    _host = BuildHost(args);
                    _ = _host.Services.GetRequiredService<IDatabaseInitializer>();
                    _ = _host.Services.GetRequiredService<ShellCoordinator>();
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Installation check: the program cannot start");
                    (result, detail) = (InstallationCheckResult.ProgramDamaged, ex.GetBaseException().Message);
                }

                await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(paths.LogsDirectory, "installation-check.txt"),
                    $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC  {ProductInfo.EngineName} {ProductInfo.Version}: {result}. {detail}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or InvalidOperationException)
        {
            result = result == InstallationCheckResult.Ready ? InstallationCheckResult.DataFolderNotWritable : result;
        }

        Shutdown((int)result);
    }

    /// <summary>After a restart (<see cref="Restart"/>), waits up to 30 seconds for the previous copy to close.</summary>
    private static void WaitForPreviousCopy(string[] args)
    {
        var at = Array.IndexOf(args, RestartAfterArgument);
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            return;
        }

        try
        {
            using var previous = System.Diagnostics.Process.GetProcessById(id);
            previous.WaitForExit(TimeSpan.FromSeconds(30));
        }
        catch (ArgumentException)
        {
            // already closed
        }
    }

    private void CloseSplash()
    {
        _splash?.Close(TimeSpan.Zero);
        _splash = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("Application exiting with code {ExitCode}", e.ApplicationExitCode);
        _host?.Dispose();
        Log.CloseAndFlush();
        if (_singleInstanceMutex is not null)
        {
            _singleInstanceMutex.ReleaseMutex();
            _singleInstanceMutex.Dispose();
        }

        base.OnExit(e);
    }

    private static void ConfigureLogging(IConfiguration configuration, AppPaths paths)
    {
        var level = Enum.TryParse<LogEventLevel>(configuration["Logging:MinimumLevel"], ignoreCase: true, out var parsed)
            ? parsed
            : LogEventLevel.Information;

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(level)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.With<Apex.SolePOS.Infrastructure.Security.SensitiveLogRedactor>()
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "desktop-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
            // Warnings and errors without any values (names, numbers, paths): the only log a support package contains.
            .WriteTo.File(
                new SupportLogFormatter(),
                Path.Combine(paths.LogsDirectory, Application.Support.SupportLog.FilePrefix + ".log"),
                restrictedToMinimumLevel: LogEventLevel.Warning,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                fileSizeLimitBytes: 2 * 1024 * 1024,
                rollOnFileSizeLimit: true)
            .CreateLogger();
    }

    /// <summary>Reads the licence state once at start-up, so an ended licence keeps records read-only from the first click.</summary>
    private static async Task RefreshLicenseAsync(IServiceProvider services)
    {
        await using var db = services.GetRequiredService<IAppDbContextFactory>().CreateDbContext();
        var status = await services.GetRequiredService<Application.Licensing.LicenseGate>().RefreshAsync(db, CancellationToken.None);
        Log.Information("Licence: {State}", status.State);
    }

    internal static void ConfigureServices(IServiceCollection services, IConfiguration configuration, AppPaths paths)
    {
        services.AddSerilog(dispose: false);

        var branding = BrandingOptions.From(BrandInfo.Current);
        services.AddSingleton(branding);

        services.AddSingleton<CurrentSession>();
        services.AddSingleton<IUserContext>(sp => sp.GetRequiredService<CurrentSession>());

        // The program's own settings file goes into every backup (the data itself is all in the database).
        services.AddSingleton(new Application.Services.BackupSupportFiles([Path.Combine(AppContext.BaseDirectory, "appsettings.json")]));
        services.AddApplication(configuration["Regional:TimeZone"]);
        services.AddInfrastructure(paths);

        // Standalone: this computer's own database. Network mode: every service runs on the shop's server through its
        // API; there is no database here, so a till can never post to a second, separate database.
        var networkStore = new NetworkSettingsStore(paths.DataRoot, new Infrastructure.Security.WindowsSecretProtector());
        var network = networkStore.Load();
        var installedAsCounter = NetworkSettings.IsCounterRole(configuration["Installation:Role"]);
        if (network.IsNetwork)
        {
            var connection = new ApiConnection(network.ServerAddress!, Environment.MachineName, networkStore.LoadTerminalKey(),
                ApiConnection.CreateHandler(network.CertificateThumbprint));
            services.AddNetworkClient(connection, networkStore.SaveTerminalKey);
            services.AddSingleton(new DesktopDeployment(networkStore, network, connection, installedAsCounter));
            Log.Information("Network mode: working with the shop server at {Server}", network.ServerAddress);
        }
        else
        {
            services.AddSqlitePersistence(paths.DatabaseFile);
            services.AddTransient<UpdateManager>(); // a counter of a shop server is updated by the server's administrator
            services.AddSingleton(new DesktopDeployment(networkStore, network, null, installedAsCounter));
        }

        services.AddSingleton<TillDraftStore>();

        services.AddSingleton<WindowsPrinterCatalog>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<UiLanguage>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<ShellNavigator>();
        services.AddSingleton<ShellCoordinator>();
        services.AddSingleton<DeviceTester>();
        services.AddSingleton<CustomerDisplay>();
        services.AddSingleton<PurchaseDocuments>();
        services.AddSingleton<SaleReceipts>();
        services.AddSingleton<ReceiptOutput>();
        services.AddSingleton<AutomaticBackupScheduler>();
        services.AddSingleton<UpdateCheckScheduler>();
        services.AddSingleton<ComputerInspector>();
        services.AddSingleton<WindowsBackupTask>();

        // View models are created per window / per signed-in session (pages are kept for the session by MainViewModel).
        services.AddTransient<SetupViewModel>();
        services.AddTransient<LoginViewModel>();
        services.AddTransient<ConnectionViewModel>();
        services.AddTransient<CountersViewModel>();
        services.AddTransient<MainViewModel>();
        services.AddTransient<StatusBarViewModel>();
        services.AddTransient<DashboardViewModel>();
        services.AddTransient<PointOfSaleViewModel>();
        services.AddTransient<SalesHistoryViewModel>();
        services.AddTransient<ReturnsViewModel>();
        services.AddTransient<ShareReceiptViewModel>();
        services.AddTransient<CustomersViewModel>();
        services.AddTransient<LoyaltyViewModel>();
        services.AddTransient<CustomerReportsViewModel>();
        services.AddTransient<PromotionsViewModel>();
        services.AddTransient<OffersViewModel>();
        services.AddTransient<CollectionsViewModel>();
        services.AddTransient<PromotionReportsViewModel>();
        services.AddTransient<EmployeesViewModel>();
        services.AddTransient<StaffViewModel>();
        services.AddTransient<AttendanceViewModel>();
        services.AddTransient<SalesTargetsViewModel>();
        services.AddTransient<CommissionRulesViewModel>();
        services.AddTransient<PayViewModel>();
        services.AddTransient<EmployeeReportsViewModel>();
        services.AddTransient<EmailSettingsViewModel>();
        services.AddTransient<CashViewModel>();
        services.AddTransient<ExpensesViewModel>();
        services.AddTransient<ExpenseReportsViewModel>();
        services.AddTransient<ExpenseBudgetViewModel>();
        services.AddTransient<OwnerMoneyViewModel>();
        services.AddTransient<ExpenseSetupViewModel>();
        services.AddTransient<AccountsViewModel>();
        services.AddTransient<FinancialReportsViewModel>();
        services.AddTransient<VouchersViewModel>();
        services.AddTransient<CustomerAccountsViewModel>();
        services.AddTransient<GiftCardsViewModel>();
        services.AddTransient<BanksViewModel>();
        services.AddTransient<ChartOfAccountsViewModel>();
        services.AddTransient<ClosingViewModel>();
        services.AddTransient<UsersViewModel>();
        services.AddTransient<ProductsViewModel>();
        services.AddTransient<CategoriesViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<BackupViewModel>();
        services.AddTransient<AuditLogViewModel>();
        services.AddTransient<StockViewModel>();
        services.AddTransient<StockAdjustmentsViewModel>();
        services.AddTransient<StockTransfersViewModel>();
        services.AddTransient<StockCountsViewModel>();
        services.AddTransient<LabelsViewModel>();
        services.AddTransient<TaxViewModel>();
        services.AddTransient<PurchasesViewModel>();
        services.AddTransient<SuppliersViewModel>();
        services.AddTransient<ReportsViewModel>();
        services.AddTransient<ChangePasswordViewModel>();
        services.AddTransient<HelpViewModel>();
        services.AddTransient<SupportViewModel>();
        services.AddTransient<UpdatesViewModel>();
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled exception (terminating: {IsTerminating})", args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        if (!UserMessages.TryGet(args.Exception, out var message))
        {
            Log.Error(args.Exception, "Unhandled UI exception");
        }
        else
        {
            Log.Warning(args.Exception, "Unhandled UI exception with a known cause");
        }

        args.Handled = true;
        try
        {
            if (_host?.Services.GetService<DialogService>() is { } dialogs)
            {
                dialogs.ShowError(message);
                return;
            }
        }
        catch (Exception dialogError)
        {
            Log.Error(dialogError, "Could not show the error dialog");
        }

        MessageBox.Show(message, ProductInfo.EngineName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

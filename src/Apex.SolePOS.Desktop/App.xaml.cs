using System.Windows;
using System.Windows.Threading;
using Apex.SolePOS.Application;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Hardware.Printing;
using Apex.SolePOS.Infrastructure;
using Apex.SolePOS.Infrastructure.Environment;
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

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        UiLanguage.ApplyCulture(); // English (Pakistan) with dd-MMM-yyyy dates

        // One copy per Windows session: two copies could post the same transaction twice.
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("The application is already running. Look for it on the taskbar.", ProductInfo.EngineName,
                MessageBoxButton.OK, MessageBoxImage.Information);
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        LogoResources.Apply(null); // the official logo until the shop's own logo (if any) is read from the database

        // The splash (the official logo) appears at once while the database is opened and checked.
        _splash = new SplashScreen(typeof(App).Assembly, "Assets/splash.png");
        _splash.Show(autoClose: false, topMost: false);

        try
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
            {
                ContentRootPath = AppContext.BaseDirectory,
                Args = e.Args,
            });
            builder.Configuration.AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);

            var paths = new AppPaths(builder.Configuration["Storage:DataRoot"]);
            paths.EnsureCreated();
            ConfigureLogging(builder.Configuration, paths);
            Log.Information("Starting {Engine} {Version}. Data folder: {DataRoot}", ProductInfo.EngineName, ProductInfo.Version, paths.DataRoot);
            RegisterGlobalExceptionHandlers();

            ConfigureServices(builder.Services, builder.Configuration, paths);
            _host = builder.Build();

            await _host.Services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
            await _host.Services.GetRequiredService<ShellCoordinator>().StartAsync();
            CloseSplash();
        }
        catch (Exception ex)
        {
            CloseSplash();
            Log.Fatal(ex, "Application failed to start");
            MessageBox.Show(UserMessages.ForStartup(ex), ProductInfo.EngineName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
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
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "desktop-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private static void ConfigureServices(IServiceCollection services, IConfiguration configuration, AppPaths paths)
    {
        services.AddSerilog(dispose: false);

        var branding = BrandingOptions.From(configuration);
        services.AddSingleton(branding);

        services.AddSingleton<CurrentSession>();
        services.AddSingleton<IUserContext>(sp => sp.GetRequiredService<CurrentSession>());

        services.AddApplication(configuration["Regional:TimeZone"]);
        services.AddInfrastructure(paths);
        services.AddSqlitePersistence(paths.DatabaseFile);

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

        // View models are created per window / per signed-in session (pages are kept for the session by MainViewModel).
        services.AddTransient<SetupViewModel>();
        services.AddTransient<LoginViewModel>();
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

using Apex.SolePOS.Application.Licensing;
using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Employees;
using Apex.SolePOS.Application.Purchasing;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Desktop;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Employees;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Infrastructure.Environment;
using Apex.SolePOS.Infrastructure.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Apex.SolePOS.DesktopTests;

/// <summary>
/// The whole program (its real services, database and view models) for a mock shop in a temporary folder. The mock data
/// exists only here: articles 1001, 1002 and 1003 (without stock), two
/// customers, a supplier, a salesperson, a manager, a cashier, an open shift and three sales.
/// </summary>
internal sealed class Shop : IAsyncDisposable
{
    public const string Owner = "admin";
    public const string Manager = "manager1";
    public const string Cashier = "cashier1";
    public const string Password = "Mock-Shop-2468";
    private const string Temporary = "Temp-Shop-1357";

    private static Task<string>? _mockShop;
    private readonly IHost _host;

    private Shop(string folder, Action<IServiceCollection>? configure)
    {
        Folder = folder;
        var paths = new AppPaths(folder);
        paths.EnsureCreated();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Configuration = new ConfigurationManager() });
        App.ConfigureServices(builder.Services, builder.Configuration, paths);
        builder.Services.AddSingleton<TimeProvider>(Clock);
        builder.Services.AddSingleton<IPasswordHasher>(new Pbkdf2PasswordHasher(iterations: 10_000)); // quick; the real strength is tested elsewhere
        builder.Services.AddSingleton<IEmailSender>(Mail);
        builder.Services.AddSingleton<IUpdateSource>(Updates);
        builder.Services.AddSingleton<IUpdateLauncher>(Updates);
        builder.Services.AddSingleton(new LoginPreferencesStore(Path.Combine(folder, "sign-in.json"), NullLogger<LoginPreferencesStore>.Instance));
        builder.Services.AddSingleton(new LicensingPolicy(false, "Test")); // the licence has its own test
        configure?.Invoke(builder.Services);
        _host = builder.Build();
    }

    public string Folder { get; }
    public ShopClock Clock { get; } = new();
    public ShopMail Mail { get; } = new();
    public ShopUpdates Updates { get; } = new();
    public DateTime Today => Clock.Now.AddHours(5).Date;

    public T Get<T>() where T : notnull => _host.Services.GetRequiredService<T>();

    /// <summary>Runs a test on the screen thread in its own copy of the mock shop, signed in as <paramref name="user"/>.</summary>
    public static Task Run(Func<Shop, Task> test, string user = Owner, Action<IServiceCollection>? configure = null) => Ui.Run(async () =>
    {
        Outside.Reset();
        Ui.Problems.Clear();
        var template = await (_mockShop ??= CreateMockShopAsync());
        await using var shop = new Shop(NewFolder(), configure);
        foreach (var file in Directory.EnumerateFiles(template))
        {
            File.Copy(file, Path.Combine(shop.Folder, "Data", Path.GetFileName(file)));
        }

        await shop.Get<IDatabaseInitializer>().InitializeAsync();
        await shop.SignInAsync(user);
        await test(shop);
        await Ui.Settle();
        Assert.True(Ui.Problems.Count == 0, "The program met an unexpected error: " + string.Join("\n", Ui.Problems));
    });

    /// <summary>Runs a test with an empty database: no shop has been set up yet.</summary>
    public static Task RunEmpty(Func<Shop, Task> test) => Ui.Run(async () =>
    {
        Outside.Reset();
        Ui.Problems.Clear();
        await using var shop = new Shop(NewFolder(), null);
        await shop.Get<IDatabaseInitializer>().InitializeAsync();
        await test(shop);
        await Ui.Settle();
        Assert.True(Ui.Problems.Count == 0, "The program met an unexpected error: " + string.Join("\n", Ui.Problems));
    });

    public async Task SignInAsync(string user, string password = Password)
    {
        var session = Get<CurrentSession>();
        session.SignOut();
        var result = await Get<IAuthenticationService>().LoginAsync(user, password);
        Assert.True(result.Succeeded, result.Message);
        session.SignIn(result.User!);
    }

    /// <summary>Opens a page the way the main window does.</summary>
    public async Task<T> OpenAsync<T>() where T : PageViewModel
    {
        var page = Get<T>();
        await page.LoadAsync();
        await Ui.Settle();
        Assert.Null(page.ErrorMessage);
        return page;
    }

    /// <summary>Opens a tab of Accounts, Customers, Employees or Promotions.</summary>
    public async Task<T> OpenTabAsync<T>() where T : AccountsTabViewModel
    {
        var tab = Get<T>();
        await tab.LoadAsync();
        await Ui.Settle();
        Assert.Null(tab.ErrorMessage);
        return tab;
    }

    // ------------------------------------------------------------------ pressing buttons

    /// <summary>Presses a button that must work: it is available and shows no error.</summary>
    public static async Task Press(ObservableObject screen, IRelayCommand button, object? parameter = null)
    {
        await PressAny(screen, button, parameter);
        Assert.True(ErrorOf(screen) is null, $"Unexpected message: {ErrorOf(screen)} {string.Join('\n', Ui.Problems)}");
    }

    /// <summary>Presses a button that must refuse, and returns the message the person reads.</summary>
    public static async Task<string> Refused(ObservableObject screen, IRelayCommand button, object? parameter = null)
    {
        await PressAny(screen, button, parameter);
        return ErrorOf(screen) ?? throw new Xunit.Sdk.XunitException("The button should have refused, but it did not.");
    }

    private static async Task PressAny(ObservableObject screen, IRelayCommand button, object? parameter)
    {
        await Ui.Settle();
        if (screen is ViewModelBase page)
        {
            page.ErrorMessage = null; // the message of an earlier button
        }

        Assert.True(button.CanExecute(parameter), "The button is not available.");
        if (button is IAsyncRelayCommand async)
        {
            await async.ExecuteAsync(parameter);
        }
        else
        {
            button.Execute(parameter);
        }

        await Ui.Settle();
    }

    private static string? ErrorOf(ObservableObject screen) => screen switch
    {
        ViewModelBase page => page.ErrorMessage,
        StockEntryViewModel entry => entry.EntryError,
        _ => null,
    };

    // ------------------------------------------------------------------ mock data

    public async Task<ProductDetails> ArticleAsync(string number)
    {
        var products = Get<IProductService>();
        return await products.GetDetailsAsync(await products.FindExactAsync(number) ?? throw new InvalidOperationException(number));
    }

    /// <summary>Good pieces of one size and colour in all locations.</summary>
    public async Task<int> StockAsync(string number)
    {
        var till = await Get<ISaleService>().LookupAsync(number);
        return till.Article!.Variants.Sum(v => v.Available);
    }

    /// <summary>Sells pieces of an article (the first sizes in stock) for cash, or on a customer's account.</summary>
    public async Task<SaleResult> SellAsync(string number, int pieces = 1, Guid? onAccountOf = null, Guid? salesperson = null)
    {
        var sales = Get<ISaleService>();
        var till = await sales.GetTillAsync();
        var variant = (await sales.LookupAsync(number)).Article!.Variants.First(v => v.Available >= pieces);
        var method = till.PaymentMethods.First(m => m.Kind == (onAccountOf is null ? PaymentKind.Cash : PaymentKind.CustomerAccount));
        return await sales.CompleteAsync(new CompleteSaleRequest(Guid.CreateVersion7(), [new SaleLineInput(variant.VariantId, pieces, variant.RetailPrice)],
            [new SalePaymentInput(method.Id, variant.RetailPrice * pieces)], CustomerId: onAccountOf) { SalespersonId = salesperson });
    }

    /// <summary>Buys pieces of an article's first size from the mock supplier, on credit.</summary>
    public async Task BuyAsync(string number, int pieces)
    {
        var supplier = (await Get<ISupplierService>().GetListAsync())[0].Id;
        var store = (await Get<IStockService>().GetWarehousesAsync())[0].Id;
        await Get<IPurchaseService>().PostDirectPurchaseAsync(new DirectPurchaseRequest(supplier, store, DateOnly.FromDateTime(Today), "MOCK-" + number,
            [new PurchaseLineInput((await ArticleAsync(number)).Variants[0].Id, pieces, 900m)], 0m, 0m, 0m, 0m, null, null, Guid.CreateVersion7()));
    }

    public async Task<Guid> CustomerAsync(string name) => (await Get<ICustomerService>().GetListAsync(name))[0].Id;

    /// <summary>Sets up the shop's e-mail; <see cref="Mail"/> keeps what is sent.</summary>
    public Task UseMockMailAsync() => Get<IEmailSettingsService>().SaveAsync(new EmailSettings("mail.example.com", 587, "shop", "shop@example.com", HasPassword: false), Password);

    /// <summary>Gives the cashier more rights than the ready-made role has.</summary>
    public async Task LetCashierAsync(params string[] permissions)
    {
        var roles = Get<IRoleManagementService>();
        var role = (await Get<IUserManagementService>().GetRolesAsync()).First(r => r.Name == "Cashier");
        await roles.SetPermissionsAsync(role.Id, [.. role.Permissions, .. permissions]);
    }

    /// <summary>Finds an article and puts pieces of its first size in stock on the list, as a person does.</summary>
    public static async Task PickAsync(StockEntryViewModel entry, string article, int pieces, string? cost = null)
    {
        entry.SearchText = article;
        await Press(entry, entry.FindCommand);
        entry.Rows.SelectMany(r => r.Cells).First(c => c.Exists && (cost is not null || c.Shown >= pieces)).Quantity = pieces.ToString();
        if (cost is not null)
        {
            entry.CostText = cost;
        }

        await Press(entry, entry.AddToListCommand);
        Assert.True(entry.HasLines);
    }

    /// <summary>Closes the open shift with exactly the cash expected.</summary>
    public async Task CloseShiftAsync()
    {
        var shifts = Get<IShiftService>();
        var shift = (await shifts.GetDeskAsync()).Shift!.Shift;
        await shifts.CloseShiftAsync(new CloseShiftRequest(shift.Id, CashCountInput.Total(shift.Expected)));
    }

    /// <summary>A small picture file, as a phone or camera would give.</summary>
    public string Picture(string name = "photo.png")
    {
        var path = Path.Combine(Folder, name);
        var pixels = new byte[64 * 48 * 4];
        RandomNumberGenerator.Fill(pixels);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(
            System.Windows.Media.Imaging.BitmapSource.Create(64, 48, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pixels, 64 * 4)));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    private static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "apexsolepos-tests", "screen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static async Task<string> CreateMockShopAsync()
    {
        var template = NewFolder();
        var shop = new Shop(NewFolder(), null);
        await using (shop)
        {
            await shop.Get<IDatabaseInitializer>().InitializeAsync();
            await shop.Get<ISetupService>().CompleteSetupAsync(new SetupRequest(InstallationMode.Standalone,
                new BusinessDetails("Mock Shoe Shop", "Main Branch", "Mock Street 1, Quetta", ReceiptFooter: "Thank you!"), Logo: null,
                new AdministratorAccount("Mock Owner", Owner, Password, Password),
                new OpeningSetup("Main Store", 50_000m, new BankAccountSetup("Mock Bank", "Mock Shoe Shop", "MOCK-0001", 100_000m)),
                HardwareSettings.None, new BackupSettings(Path.Combine(shop.Folder, "Backups"), BackupSchedule.Off, new TimeOnly(21, 0), 30)));
            await shop.SignInAsync(Owner);
            await shop.AddMockDataAsync();
            await shop.Get<IAuthenticationService>().LogoutAsync();
            SqliteConnection.ClearAllPools();
            foreach (var file in Directory.EnumerateFiles(Path.Combine(shop.Folder, "Data"), "*.db*"))
            {
                File.Copy(file, Path.Combine(template, Path.GetFileName(file)));
            }
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryDelete(template);
        return template;
    }

    private async Task AddMockDataAsync()
    {
        var category = (await Get<ICatalogService>().GetCategoriesAsync())[0].Id;
        var products = Get<IProductService>();
        var stock = Get<IStockService>();
        var store = (await stock.GetWarehousesAsync())[0].Id;
        foreach (var (number, name, cost, price, colours, sizes, pieces) in new[]
        {
            ("1001", "Mock Ladies Heel", 2_000m, 3_500m, new[] { "Black", "Maroon" }, new[] { "36", "37", "38" }, 10),
            ("1002", "Mock Gents Oxford", 3_000m, 5_000m, ["Brown"], ["41", "42"], 5),
            ("1003", "Mock Kids Shoe", 1_000m, 1_800m, ["Red"], ["28"], 0),
        })
        {
            var id = await products.CreateAsync(new ProductInput(number, name, category, cost, price, Brand: "Mock Brand", WholesalePrice: price - 500, MinimumSalePrice: cost + 200),
                new VariantPlan(SizeSystem.EU, colours, sizes));
            if (pieces > 0)
            {
                var details = await products.GetDetailsAsync(id);
                await stock.PostOpeningStockAsync(new OpeningStockRequest(id, store, [.. details.Variants.Select(v => new OpeningStockLine(v.Id, pieces))]));
            }
        }

        var customers = Get<ICustomerService>();
        var ayesha = await customers.SaveAsync(new SaveCustomerRequest(null, "Ayesha Mock", "03000000001", IsMember: true, CreditLimit: 50_000m, AllowsMessages: true));
        await customers.SaveAsync(new SaveCustomerRequest(null, "Bilal Mock", "03000000002"));
        await Get<ISupplierService>().CreateAsync(new SupplierInput("Mock Shoes Lahore", Phone: "03000000003", PaymentTermsDays: 30));

        var employees = Get<IEmployeeService>();
        var branch = (await employees.GetDeskAsync()).Branches[0].Id;
        var sana = await employees.SaveAsync(new EmployeeInput(null, "E-01", "Sana Mock", "03000000004", "Salesperson", DateOnly.FromDateTime(Today.AddMonths(-3)), branch,
            EmploymentStatus.Permanent, 100_000m, null) { MonthlySalary = 30_000m });

        var users = Get<IUserManagementService>();
        var roles = await users.GetRolesAsync();
        foreach (var (name, role) in new[] { (Manager, "Manager"), (Cashier, "Cashier") })
        {
            await users.CreateUserAsync(new CreateUserRequest(name, $"Mock {role}", roles.First(r => r.Name == role).Id, Temporary, Temporary));
            await SignInAsync(name, Temporary);
            await Get<IAuthenticationService>().ChangePasswordAsync(Temporary, Password, Password);
            await SignInAsync(Owner);
        }

        var shifts = Get<IShiftService>();
        await shifts.UseThisComputerAsCounterAsync();
        await shifts.OpenShiftAsync(new OpenShiftRequest(CashCountInput.Total(10_000m)));
        await SellAsync("1001", salesperson: sana);
        await SellAsync("1001", 2, onAccountOf: ayesha, salesperson: sana);
        await SellAsync("1002");
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: Windows may still hold a file for a moment.
        }
    }

    public async ValueTask DisposeAsync()
    {
        WeakReferenceMessenger.Default.Reset();
        if (_host is IAsyncDisposable host)
        {
            await host.DisposeAsync();
        }

        SqliteConnection.ClearAllPools();
        TryDelete(Folder);
    }
}

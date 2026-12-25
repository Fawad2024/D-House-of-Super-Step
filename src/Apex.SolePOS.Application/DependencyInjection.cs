using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Apex.SolePOS.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers application services. The host must also register <see cref="Security.IUserContext"/>,
    /// <see cref="Abstractions.IAppDbContextFactory"/>, <see cref="Abstractions.IPasswordHasher"/> and the
    /// database maintenance services (see the Infrastructure and Persistence projects).
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, string? displayTimeZoneId = null)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<Abstractions.MaintenanceMode>();
        services.TryAddSingleton(new Services.BackupSupportFiles([]));
        services.AddSingleton(new DisplayTimeZone(displayTimeZoneId));
        AddContracts(services);

        services.AddTransient<SetupService>();
        services.AddTransient<Network.TerminalService>();
        services.TryAddSingleton(Licensing.LicensingPolicy.FromBrand(Common.BrandInfo.Current));
        services.TryAddSingleton(Licensing.LicenseVerifier.Production);
        services.TryAddSingleton<Licensing.LicenseRestriction>();
        services.TryAddSingleton<Licensing.LicenseGate>();
        services.AddTransient<Licensing.LicenseService>();
        services.AddTransient<Support.DiagnosticsService>();
        services.TryAddSingleton(Updates.UpdateVerifier.Production);
        services.AddTransient<AuthenticationService>();
        services.AddTransient<UserManagementService>();
        services.AddTransient<RoleManagementService>();
        services.AddTransient<ManagerApprovalService>();
        services.AddTransient<BusinessProfileService>();
        services.AddTransient<AuditLogService>();
        services.AddTransient<BackupService>();
        services.AddTransient<DashboardService>();
        services.AddTransient<Dashboard.DashboardAnalysisService>();
        services.AddTransient<UserPreferencesService>();
        services.AddTransient<StatusBarService>();
        services.AddTransient<SystemSettingsService>();
        services.AddTransient<CatalogService>();
        services.AddTransient<ProductService>();
        services.AddTransient<StockService>();
        services.AddTransient<ProductImportService>();
        services.AddTransient<Inventory.WarehouseService>();
        services.AddTransient<Labels.LabelService>();
        services.AddTransient<Tax.TaxService>();
        services.AddTransient<Tax.FbrService>();
        services.TryAddSingleton<Tax.IFbrInvoiceClient, Tax.UnavailableFbrClient>();
        services.AddTransient<Inventory.StockAdjustmentService>();
        services.AddTransient<Inventory.StockTransferService>();
        services.AddTransient<Inventory.StockCountService>();
        services.AddTransient<Inventory.StockAlertService>();
        services.AddTransient<Inventory.StockReportService>();
        services.AddTransient<Purchasing.SupplierService>();
        services.AddTransient<Purchasing.PurchaseService>();
        services.AddTransient<Sales.SaleService>();
        services.AddTransient<Sales.ReturnService>();
        services.AddTransient<Sales.ShiftService>();
        services.AddTransient<Sales.CashReportService>();
        services.AddTransient<Expenses.ExpenseService>();
        services.AddTransient<Expenses.ExpenseSetupService>();
        services.AddTransient<Expenses.ExpenseReportService>();
        services.AddTransient<Expenses.OwnerMoneyService>();
        services.AddTransient<Accounts.ChartOfAccountsService>();
        services.AddTransient<Accounts.VoucherService>();
        services.AddTransient<Accounts.CustomerAccountService>();
        services.AddTransient<Accounts.GiftCardService>();
        services.AddTransient<Accounts.BankService>();
        services.AddTransient<Accounts.PeriodService>();
        services.AddTransient<Accounts.FinancialReportService>();
        services.AddTransient<Reports.ReportCenterService>();
        services.AddTransient<Customers.CustomerService>();
        services.AddTransient<Customers.LoyaltyService>();
        services.AddTransient<Customers.CustomerReportService>();
        services.AddTransient<Customers.EmailSettingsService>();
        services.AddTransient<Promotions.PromotionService>();
        services.AddTransient<Promotions.PromotionReportService>();
        services.AddTransient<Customers.ReceiptSharingService>();
        services.AddTransient<Employees.EmployeeService>();
        services.AddTransient<Employees.PayrollService>();
        services.AddTransient<Employees.EmployeeReportService>();
        return services;
    }

    /// <summary>Each service is also reachable through its interface (<see cref="Remote.ServiceContracts"/>), which the desktop uses.</summary>
    private static void AddContracts(IServiceCollection services)
    {
        foreach (var (contract, implementation) in Remote.ServiceContracts.All)
        {
            services.AddTransient(contract, sp => sp.GetRequiredService(implementation));
        }
    }
}

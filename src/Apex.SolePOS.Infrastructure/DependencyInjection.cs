using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Infrastructure.Email;
using Apex.SolePOS.Infrastructure.Environment;
using Apex.SolePOS.Infrastructure.Security;
using Apex.SolePOS.Infrastructure.Spreadsheets;
using Apex.SolePOS.Infrastructure.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<IProductSpreadsheet, ProductSpreadsheet>();
        services.AddSingleton<IReportExporter, ReportExporter>();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<ISecretProtector, WindowsSecretProtector>();
        services.AddSingleton(new UpdateEnvironment(BrandInfo.Current.Id, ProductInfo.Version, BrandInfo.Current.Updates?.ManifestUrl,
            Path.Combine(paths.DataRoot, UpdateEnvironment.FolderName), BrandInfo.Current.Updates?.Automatic ?? false));
        services.AddSingleton<IUpdateSource>(_ => new HttpsUpdateSource());
        services.AddSingleton<IUpdateLauncher, SetupLauncher>();
        services.AddSingleton(sp => new LoginPreferencesStore(LoginPreferencesStore.DefaultFilePath, sp.GetRequiredService<ILogger<LoginPreferencesStore>>()));
        return services;
    }
}

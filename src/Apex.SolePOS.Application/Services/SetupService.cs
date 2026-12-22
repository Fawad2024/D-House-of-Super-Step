using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Services;

/// <summary>The owner's administrator account created during setup.</summary>
public sealed record AdministratorAccount(string OwnerName, string Username, string Password, string ConfirmPassword);

/// <summary>An optional bank account with the money it held when the business started using the system.</summary>
public sealed record BankAccountSetup(string BankName, string AccountTitle, string AccountNumber, decimal OpeningBalance);

/// <summary>The first warehouse and the opening balances (PKR).</summary>
public sealed record OpeningSetup(string WarehouseName, decimal OpeningCash, BankAccountSetup? BankAccount);

/// <summary>Everything the first-run wizard collects. Branch, financial year and invoice prefix are part of <see cref="Business"/>.</summary>
public sealed record SetupRequest(
    InstallationMode Mode,
    BusinessDetails Business,
    byte[]? Logo,
    AdministratorAccount Administrator,
    OpeningSetup Opening,
    HardwareSettings Hardware,
    BackupSettings Backup);

/// <summary>The owner recovery key, shown once at the end of setup and never stored in readable form.</summary>
public sealed record SetupResult(string RecoveryKey);

/// <summary>The operations of <see cref="SetupService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ISetupService
{
    Task<bool> IsSetupRequiredAsync(CancellationToken cancellationToken = default);
    Task<SetupResult> CompleteSetupAsync(SetupRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// First-run setup: in one database transaction it records the business (organization and main branch), creates the
/// owner's administrator account (with a recovery key), the first warehouse and counter, registers this computer as a
/// terminal, starts the invoice numbering and records the opening balances and the device and backup settings.
/// Nothing is saved unless everything is valid.
/// </summary>
public sealed class SetupService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    ILogger<SetupService> logger) : ISetupService
{
    /// <summary>Setup is required while no user account exists.</summary>
    public async Task<bool> IsSetupRequiredAsync(CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return !await db.Users.AnyAsync(cancellationToken);
    }

    /// <summary>Checks the request without saving anything (the wizard's last step shows the result).</summary>
    public static void Validate(SetupRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Mode is not (InstallationMode.Standalone or InstallationMode.NetworkServer))
        {
            throw new AppValidationException("Choose 'Standalone PC' or 'Shop server'.");
        }

        Guard.Domain(() => BusinessProfile.Validate(request.Business));
        var placeholderId = Guid.CreateVersion7(); // validation only: nothing is saved
        if (request.Logo is not null)
        {
            Guard.Domain(() => new BusinessLogo(placeholderId, request.Logo));
        }

        var admin = request.Administrator;
        if (string.IsNullOrWhiteSpace(admin.OwnerName))
        {
            throw new AppValidationException("Enter the owner's name.");
        }

        if (User.CheckUsername(admin.Username) is { } usernameError)
        {
            throw new AppValidationException(usernameError);
        }

        if (admin.Password != admin.ConfirmPassword)
        {
            throw new AppValidationException("The passwords do not match.");
        }

        PasswordPolicy.Validate(admin.Password, admin.Username);

        Guard.Domain(() => new Warehouse(placeholderId, request.Opening.WarehouseName, isDefault: true));
        Guard.Domain(() => OpeningBalance.ForCash(placeholderId, request.Opening.OpeningCash, default, default, null));
        if (request.Opening.BankAccount is { } bank)
        {
            var account = Guard.Domain(() => new BankAccount(placeholderId, bank.BankName, bank.AccountTitle, bank.AccountNumber));
            Guard.Domain(() => OpeningBalance.ForBank(placeholderId, account.Id, bank.OpeningBalance, default, default, null));
        }

        if (request.Hardware.Check() is { } hardwareError)
        {
            throw new AppValidationException(hardwareError);
        }

        if (request.Backup.Check() is { } backupError)
        {
            throw new AppValidationException(backupError);
        }
    }

    public async Task<SetupResult> CompleteSetupAsync(SetupRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        // A shop server is set up from a desktop connected to it; a standalone PC only on itself.
        if (Workstation.IsRemote != (request.Mode == InstallationMode.NetworkServer))
        {
            throw new AppValidationException(Workstation.IsRemote
                ? "This computer is connected to a shop server: the shop is set up as 'Shop server'."
                : "'Shop server' is set up from a computer connected to the server.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var businessDate = DateOnly.FromDateTime(displayTimeZone.ToLocal(now));
        try
        {
            Directory.CreateDirectory(request.Backup.Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new AppValidationException($"The backup folder '{request.Backup.Folder}' cannot be created. Choose another folder.");
        }

        await using var db = dbFactory.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (await db.Users.AnyAsync(cancellationToken))
        {
            throw new AppValidationException("Setup has already been completed.");
        }

        // The person who sets up the shop is its owner: the Owner role holds every permission and cannot be removed
        // from the last active owner.
        var ownerRoleName = Role.Normalize(SystemRoles.Owner);
        var adminRole = await db.Roles.SingleOrDefaultAsync(r => r.NormalizedName == ownerRoleName, cancellationToken)
            ?? throw new InvalidOperationException("The database has not been initialized: the Owner role is missing.");

        // A database restored from an earlier attempt or another installation may already hold the business: update it.
        var existing = await BranchContext.FindAsync(db, tracking: true, cancellationToken);
        Organization organization;
        Branch branch;
        if (existing is null)
        {
            organization = new Organization(request.Business);
            branch = new Branch(organization.Id, Branch.DefaultCode, request.Business, isDefault: true);
            db.Organizations.Add(organization);
            db.Branches.Add(branch);
        }
        else
        {
            (organization, branch) = existing;
            organization.Update(request.Business);
            branch.Update(request.Business);
        }

        await CatalogDefaults.ApplyDefaultCategoriesAsync(db, organization.Id, now, cancellationToken);
        await Inventory.SystemAccountSeeder.EnsureAsync(db, organization.Id, cancellationToken);
        await CatalogDefaults.ApplyDefaultExpenseCategoriesAsync(db, organization.Id, now, cancellationToken);
        await CatalogDefaults.ApplyDefaultCollectionsAsync(db, organization.Id, now, cancellationToken);
        var existingLogo = await db.BusinessLogos.SingleOrDefaultAsync(l => l.Id == organization.Id, cancellationToken);
        if (existingLogo is not null)
        {
            db.BusinessLogos.Remove(existingLogo);
        }

        if (request.Logo is not null)
        {
            db.BusinessLogos.Add(new BusinessLogo(organization.Id, request.Logo));
        }

        var account = request.Administrator;
        var admin = new User(account.Username, account.OwnerName, passwordHasher.Hash(account.Password), adminRole.Id, now, mustChangePassword: false);
        admin.SetPreferences(UiTheme.Light, NavigationMode.Advanced);
        admin.AllowBranch(branch.Id, isDefault: true);
        var recoveryKey = RecoveryKey.Generate();
        admin.SetRecoveryKey(passwordHasher.Hash(RecoveryKey.Normalize(recoveryKey)!), now);
        db.Users.Add(admin);

        // The branch's first warehouse and counter, and this computer as the branch's first terminal.
        var warehouse = await db.Warehouses.FirstOrDefaultAsync(w => w.BranchId == branch.Id && w.IsDefault, cancellationToken);
        if (warehouse is null)
        {
            warehouse = new Warehouse(branch.Id, request.Opening.WarehouseName, isDefault: true);
            db.Warehouses.Add(warehouse);
        }

        var counter = await db.Counters.FirstOrDefaultAsync(c => c.BranchId == branch.Id, cancellationToken);
        if (counter is null)
        {
            counter = new Counter(branch.Id, "C1", "Counter 1", warehouse.Id);
            db.Counters.Add(counter);
        }

        // A computer connected to a server becomes a counter when it is registered (with its key) after setup.
        var machine = Check.NormalizeKey(BranchContext.MachineName);
        if (!Workstation.IsRemote && !await db.Terminals.AnyAsync(t => t.NormalizedMachineName == machine, cancellationToken))
        {
            db.Terminals.Add(new Terminal(branch.Id, BranchContext.MachineName, BranchContext.MachineName, counter.Id));
        }

        // Invoice numbering starts at 1 with the branch's prefix (DH-000001).
        if (!await db.DocumentSequences.AnyAsync(s => s.BranchId == branch.Id && s.DocumentType == DocumentType.Sale, cancellationToken))
        {
            db.DocumentSequences.Add(new DocumentSequence(branch.Id, DocumentType.Sale, branch.InvoicePrefix));
        }

        db.OpeningBalances.Add(OpeningBalance.ForCash(branch.Id, request.Opening.OpeningCash, businessDate, now, admin.Id));
        var balances = $"Opening cash PKR {Format(request.Opening.OpeningCash)}";
        if (request.Opening.BankAccount is { } bank)
        {
            var bankAccount = new BankAccount(organization.Id, bank.BankName, bank.AccountTitle, bank.AccountNumber);
            db.BankAccounts.Add(bankAccount);
            db.OpeningBalances.Add(OpeningBalance.ForBank(branch.Id, bankAccount.Id, bank.OpeningBalance, businessDate, now, admin.Id));
            balances += $"; {bankAccount.BankName} {bankAccount.MaskedNumber} PKR {Format(bank.OpeningBalance)}";
        }

        await Accounts.OpeningMoneyAccounts.LinkBankAccountsAsync(db, organization.Id, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.InstallationMode, request.Mode.ToString(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.PinSignInEnabled, AppSettingsStore.Format(false), now, cancellationToken);
        await SystemSettingsService.WriteHardwareAsync(db, request.Hardware, now, cancellationToken);
        await SystemSettingsService.WriteBackupAsync(db, request.Backup, now, cancellationToken);

        AuditTrail.Record(db, now, admin.Id, admin.Username, AuditActions.SetupCompleted, nameof(Organization), organization.Id.ToString(),
            $"Business '{organization.Name}' ({branch.Name}) configured; administrator '{admin.Username}' created; " +
            $"warehouse '{warehouse.Name}'; counter '{counter.Name}'; this computer registered as a terminal. " +
            $"{SystemSettingsService.Describe(request.Hardware)} {SystemSettingsService.Describe(request.Backup)}");
        AuditTrail.Record(db, now, admin.Id, admin.Username, AuditActions.OpeningBalanceRecorded, details: $"{balances} as of {businessDate:yyyy-MM-dd}.");

        await db.SaveChangesAsync(cancellationToken);
        await Accounts.FiscalCalendar.EnsureCoveringAsync(db, organization.Id, businessDate, cancellationToken);
        await Accounts.OpeningMoneyAccounts.PostMissingAsync(db, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Initial setup completed. Administrator {Username} created", admin.Username);
        return new SetupResult(recoveryKey);
    }

    private static string Format(decimal amount) => amount.ToString("N2", CultureInfo.InvariantCulture);
}

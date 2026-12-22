using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Accounts;

/// <param name="Balance">On the account's normal side: what it has (assets, expenses) or owes (the others). Null when private.</param>
/// <param name="CanRename">Accounts of an expense category are renamed with the category.</param>
/// <param name="CanSwitchOff">Only accounts the shop added itself.</param>
public sealed record ChartAccount(Guid Id, string Code, string Name, AccountGroup Group, string GroupName, decimal? Balance, bool IsActive, bool IsSystem, bool CanRename,
    bool CanSwitchOff);

/// <summary>The operations of <see cref="ChartOfAccountsService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IChartOfAccountsService
{
    Task<IReadOnlyList<ChartAccount>> GetAsync(CancellationToken cancellationToken = default);
    Task<string> CreateAsync(AccountGroup group, string name, CancellationToken cancellationToken = default);
    Task RenameAsync(Guid accountId, string name, CancellationToken cancellationToken = default);
    Task SetActiveAsync(Guid accountId, bool active, CancellationToken cancellationToken = default);
}

/// <summary>The chart of accounts: the list every entry is posted to. The shop can add accounts in most groups.</summary>
public sealed class ChartOfAccountsService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext) : IChartOfAccountsService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>The groups an account can be added to. The application alone decides the accounts of the others.</summary>
    public static IReadOnlyList<AccountGroupInfo> GroupsForNew { get; } = [.. AccountGroups.All.Where(g => g.FirstCustomCode is not null)];

    public async Task<IReadOnlyList<ChartAccount>> GetAsync(CancellationToken cancellationToken = default)
    {
        var user = AccountsAccess.DemandFigures(userContext);
        var mayChange = userContext.HasPermission(Permissions.AccountsPostJournal);
        await using var db = dbFactory.CreateDbContext();
        var accounts = await Ledger.AccountsAsync(db, (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id, cancellationToken);
        var balances = await Ledger.BalancesAsync(db, null, cancellationToken);
        var hidden = await AccountsAccess.HiddenAccountsAsync(db, user, cancellationToken);
        var ofCategories = await CategoryAccountsAsync(db, cancellationToken);
        return [.. accounts.Values.Select(a =>
        {
            var isPrivate = hidden.Contains(a.Id);
            var net = balances.GetValueOrDefault(a.Id);
            return new ChartAccount(a.Id, a.Code, isPrivate ? AccountsAccess.PrivateText : a.Name, a.Group, AccountGroups.Info(a.Group).Name,
                isPrivate ? null : a.Type is AccountType.Asset or AccountType.Expense ? net : -net, a.IsActive, a.IsSystem,
                mayChange && !isPrivate && !ofCategories.Contains(a.Id), mayChange && !a.IsSystem && !isPrivate && !ofCategories.Contains(a.Id));
        })];
    }

    /// <summary>Adds an account to a group; its code is the next free number of the group.</summary>
    public async Task<string> CreateAsync(AccountGroup group, string name, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        var info = GroupsForNew.FirstOrDefault(g => g.Group == group) ?? throw new AppValidationException("Choose the group of the account.");
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var title = ExpenseService.Text(name) ?? throw new AppValidationException("Type the name of the account.");
        var accounts = await Ledger.AccountsAsync(db, organizationId, cancellationToken);
        EnsureNameIsFree(accounts, title, null);
        var used = accounts.Values.Select(a => a.Code).ToHashSet(StringComparer.Ordinal);
        var code = Enumerable.Range(info.FirstCustomCode!.Value, info.To - info.FirstCustomCode.Value + 1).Select(c => c.ToString(CultureInfo.InvariantCulture))
            .FirstOrDefault(c => !used.Contains(c)) ?? throw new AppValidationException("There is no free number left in this group.");
        var account = Guard.Domain(() => new Account(organizationId, code, title, info.Type, null, isPostable: true));
        db.Accounts.Add(account);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.AccountCreated, nameof(Account), account.Id.ToString(), $"{code} {title} ({info.Name}).");
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new AppValidationException("Someone else added an account at the same moment. Please try again.", ex);
        }

        return code;
    }

    /// <summary>Renames an account. Its code, its group and everything posted to it stay.</summary>
    public async Task RenameAsync(Guid accountId, string name, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var (actor, account, accounts) = await LoadAsync(db, accountId, cancellationToken);
        var title = ExpenseService.Text(name) ?? throw new AppValidationException("Type the name of the account.");
        if (title == account.Name)
        {
            return;
        }

        EnsureNameIsFree(accounts, title, account.Id);
        var before = account.Name;
        Guard.Domain(() => account.Rename(title));
        AuditTrail.Record(db, Now, actor.Session, AuditActions.AccountUpdated, nameof(Account), account.Id.ToString(), $"{account.Code}: {before} is now {title}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Switches an added account off (it is no longer offered) or on again. Its history stays.</summary>
    public async Task SetActiveAsync(Guid accountId, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var (actor, account, _) = await LoadAsync(db, accountId, cancellationToken);
        if (account.IsActive == active)
        {
            return;
        }

        if (account.IsSystem)
        {
            throw new AppValidationException($"{account.Name} is needed by the application and cannot be switched off.");
        }

        if (!active && (await Ledger.BalancesAsync(db, null, cancellationToken)).GetValueOrDefault(account.Id) is var balance && balance != 0)
        {
            throw new AppValidationException($"{account.Name} still has a balance of {Ledger.Rs(Math.Abs(balance))}. Move it to another account with a journal voucher first.");
        }

        account.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.AccountUpdated, nameof(Account), account.Id.ToString(),
            $"{account.Code} {account.Name} switched {(active ? "on" : "off")}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<(Actor Actor, Account Account, Dictionary<Guid, LedgerAccount> All)> LoadAsync(IAppDbContext db, Guid accountId, CancellationToken cancellationToken)
    {
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsPostJournal, cancellationToken);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.OrganizationId == organizationId, cancellationToken)
            ?? throw new NotFoundException("The account no longer exists.");
        return (await CategoryAccountsAsync(db, cancellationToken)).Contains(accountId)
            ? throw new AppValidationException("This account belongs to an expense category. Change the category on the Expenses page.")
            : (actor, account, await Ledger.AccountsAsync(db, organizationId, cancellationToken));
    }

    private static async Task<HashSet<Guid>> CategoryAccountsAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        [.. await db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().Where(c => c.AccountId != null).Select(c => c.AccountId!.Value).ToListAsync(cancellationToken)];

    private static void EnsureNameIsFree(Dictionary<Guid, LedgerAccount> accounts, string name, Guid? self)
    {
        if (accounts.Values.FirstOrDefault(a => a.Id != self && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            throw new AppValidationException($"There is already an account named {same.Name} ({same.Code}).");
        }
    }
}

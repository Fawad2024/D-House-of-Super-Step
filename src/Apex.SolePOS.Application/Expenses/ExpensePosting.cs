using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Expenses;

/// <summary>Which expenses a person may see, from their permissions.</summary>
internal sealed record ExpenseAccess(bool All, bool Salaries, bool Confidential, Guid UserId)
{
    public static ExpenseAccess Of(AuthenticatedUser user) =>
        new(user.HasPermission(Permissions.AccountsViewExpenses) || user.HasPermission(Permissions.AccountsApproveExpense), user.HasPermission(Permissions.AccountsViewSalaries),
            user.HasPermission(Permissions.AccountsViewConfidentialExpenses), user.UserId);

    public static ExpenseAccess Of(Actor actor) =>
        new(actor.Permissions.Contains(Permissions.AccountsViewExpenses) || actor.Permissions.Contains(Permissions.AccountsApproveExpense), actor.Permissions.Contains(Permissions.AccountsViewSalaries),
            actor.Permissions.Contains(Permissions.AccountsViewConfidentialExpenses), actor.User.Id);

    public bool CanSee(ExpensePrivacy privacy) => privacy switch
    {
        ExpensePrivacy.Salary => Salaries,
        ExpensePrivacy.Confidential => Confidential,
        _ => true,
    };

    public bool CanSee(ExpensePrivacy privacy, Guid enteredBy) => CanSee(privacy) && (All || enteredBy == UserId);

    /// <summary>The expenses this person may see: not the private categories they may not see, and only their own without "View expenses" or "Approve expense".</summary>
    public IQueryable<Expense> Apply(IQueryable<Expense> expenses, IAppDbContext db)
    {
        if (!All)
        {
            expenses = expenses.Where(e => e.EnteredByUserId == UserId);
        }

        if (!Salaries)
        {
            expenses = expenses.Where(e => !db.ExpenseCategories.IgnoreQueryFilters().Any(c => c.Id == e.ExpenseCategoryId && c.Privacy == ExpensePrivacy.Salary));
        }

        return Confidential
            ? expenses
            : expenses.Where(e => !db.ExpenseCategories.IgnoreQueryFilters().Any(c => c.Id == e.ExpenseCategoryId && c.Privacy == ExpensePrivacy.Confidential));
    }

    public string? HiddenNote => (Salaries, Confidential) switch
    {
        (true, true) => null,
        (false, true) => "Salaries and commission are not included: you may not see them.",
        (true, false) => "Confidential expenses are not included: you may not see them.",
        _ => "Salaries, commission and confidential expenses are not included: you may not see them.",
    };
}

/// <summary>Where money for an expense (or the owner) comes from: the account it leaves and, for the till, the open shift.</summary>
internal sealed record MoneySource(PaymentMethod Method, CashSource? Cash, Guid AccountId, CashierShift? Shift)
{
    public string Name => ExpenseText.PaidBy(Method.Name, Cash);
}

/// <summary>Wording shared by the screens, vouchers and reports.</summary>
public static class ExpenseText
{
    public const string TillCategory = "Paid out on Cash and Shifts";

    public static string PaidBy(string methodName, CashSource? cash) => cash switch
    {
        CashSource.Drawer => "Cash from the drawer",
        CashSource.PettyCash => "Petty cash",
        CashSource.OwnersPocket => "Owner's own cash",
        _ => methodName,
    };

    public static string Of(ExpenseState state) => state switch
    {
        ExpenseState.Paid => "Paid",
        ExpenseState.Unpaid => "Not paid yet",
        ExpenseState.Waiting => "Waiting for approval",
        ExpenseState.NotApproved => "Not approved",
        ExpenseState.Reversed => "Reversed",
        _ => "Reversal",
    };

    public static string Of(RecurringFrequency frequency) => frequency switch
    {
        RecurringFrequency.Weekly => "Every week",
        RecurringFrequency.Monthly => "Every month",
        RecurringFrequency.Quarterly => "Every 3 months",
        _ => "Every year",
    };

    public static string Of(ExpensePrivacy privacy) => privacy switch
    {
        ExpensePrivacy.Salary => "Only people who may see salaries",
        ExpensePrivacy.Confidential => "Only people who may see confidential expenses",
        _ => "Everyone who may see expenses",
    };

    public static string Of(OwnerMoneyKind kind) => kind == OwnerMoneyKind.Drawing ? "Owner took money out" : "Owner put money in";

    internal static string Rs(decimal amount) => ShiftService.Rs(amount);

    internal static string Day(DateOnly date) => date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
}

/// <summary>Finds and checks the money an expense or the owner's entry uses, and posts journal entries for it.</summary>
internal static class ExpensePosting
{
    /// <summary>The ways of paying an expense here and now: the drawer only while its shift is open.</summary>
    public static async Task<List<ExpensePaymentOption>> OptionsAsync(IAppDbContext db, BranchContext context, bool forOwner, CancellationToken cancellationToken)
    {
        var methods = await db.PaymentMethods.AsNoTracking().Where(m => m.OrganizationId == context.Organization.Id && m.IsActive
                && (m.UsedFor == PaymentUse.Purchases || m.UsedFor == PaymentUse.Both)
                && (m.Kind == PaymentKind.Cash || m.Kind == PaymentKind.BankTransfer || m.Kind == PaymentKind.MobileWallet || m.Kind == PaymentKind.Card))
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name).ToListAsync(cancellationToken);
        var options = new List<ExpensePaymentOption>();
        foreach (var method in methods)
        {
            if (method.Kind != PaymentKind.Cash)
            {
                options.Add(new ExpensePaymentOption(method.Id, null, method.Name, method.RequiresReference, null));
                continue;
            }

            if (!forOwner && await ShiftService.OpenHereAsync(db, context.Branch, cancellationToken) is var (shift, counter))
            {
                options.Add(new ExpensePaymentOption(method.Id, CashSource.Drawer, ExpenseText.PaidBy(method.Name, CashSource.Drawer), false,
                    $"Taken from the drawer of {counter.Name} (shift {shift.Number})."));
            }

            options.Add(new ExpensePaymentOption(method.Id, CashSource.PettyCash, ExpenseText.PaidBy(method.Name, CashSource.PettyCash), false,
                "From the petty cash box. Petty cash is filled on the Cash and Shifts page."));
            if (!forOwner)
            {
                options.Add(new ExpensePaymentOption(method.Id, CashSource.OwnersPocket, ExpenseText.PaidBy(method.Name, CashSource.OwnersPocket), false,
                    "The owner paid with their own money. It counts as money the owner put into the shop."));
            }
        }

        return options;
    }

    /// <summary>
    /// Checks the way of paying and that the cash is there. Call it inside the transaction that records the payment, so
    /// the cash cannot be spent twice.
    /// </summary>
    public static async Task<MoneySource> ResolveAsync(IAppDbContext db, BranchContext context, Guid branchId, Guid? methodId, CashSource? cash, string? reference,
        decimal takingOut, DateOnly date, DateOnly today, CancellationToken cancellationToken)
    {
        var method = methodId is null ? null : await db.PaymentMethods.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Id == methodId && m.OrganizationId == context.Organization.Id, cancellationToken);
        if (method is not { IsActive: true } || method.UsedFor is not (PaymentUse.Purchases or PaymentUse.Both)
            || method.Kind is not (PaymentKind.Cash or PaymentKind.BankTransfer or PaymentKind.MobileWallet or PaymentKind.Card))
        {
            throw new AppValidationException("Choose how it was paid.");
        }

        if ((method.Kind == PaymentKind.Cash) != (cash is not null))
        {
            throw new AppValidationException(cash is null ? "Choose which cash it was paid with." : "Choose how it was paid.");
        }

        if (method.RequiresReference && string.IsNullOrWhiteSpace(reference))
        {
            throw new AppValidationException($"Type the {method.Name} reference (slip, cheque or transaction number).");
        }

        var accounts = await InventoryJournal.EnsureAccountsAsync(db, context.Organization.Id, cancellationToken);
        switch (cash)
        {
            case CashSource.Drawer:
                if (branchId != context.Branch.Id)
                {
                    throw new AppValidationException($"The drawer on this computer belongs to {context.Branch.Name}. Choose another way of paying.");
                }

                if (date != today)
                {
                    throw new AppValidationException("Cash from the drawer leaves it today, so the date must be today. Choose another way of paying for an earlier date.");
                }

                var open = await ShiftService.OpenHereAsync(db, context.Branch, cancellationToken)
                    ?? throw new AppValidationException("No shift is open on this computer, so cash cannot be taken from the drawer. Open a shift or choose another way of paying.");
                await ShiftService.EnsureDrawerCashAsync(db, open.Shift.Id, takingOut, cancellationToken);
                return new MoneySource(method, cash, accounts[SystemAccounts.CashInShop], open.Shift);

            case CashSource.PettyCash:
                await EnsurePettyCashAsync(db, branchId, accounts[SystemAccounts.PettyCash], takingOut, cancellationToken);
                return new MoneySource(method, cash, accounts[SystemAccounts.PettyCash], null);

            case CashSource.OwnersPocket:
                return new MoneySource(method, cash, accounts[SystemAccounts.OwnersCapital], null);

            default:
                return new MoneySource(method, null,
                    method.AccountId ?? accounts[method.Kind == PaymentKind.MobileWallet ? SystemAccounts.MobileWallets : SystemAccounts.Bank], null);
        }
    }

    /// <summary>Refuses spending more petty cash than the branch has.</summary>
    internal static async Task EnsurePettyCashAsync(IAppDbContext db, Guid branchId, Guid accountId, decimal takingOut, CancellationToken cancellationToken)
    {
        if (takingOut <= 0)
        {
            return;
        }

        var available = await BalanceAsync(db, branchId, accountId, cancellationToken);
        if (takingOut > available)
        {
            throw new AppValidationException(
                $"Only {ExpenseText.Rs(Math.Max(available, 0))} is in petty cash. Move cash to petty cash on the Cash and Shifts page first, or choose another way of paying.");
        }
    }

    /// <summary>Debits less credits of an account in one branch, from the posted journal entries.</summary>
    public static async Task<decimal> BalanceAsync(IAppDbContext db, Guid branchId, Guid accountId, CancellationToken cancellationToken)
    {
        var lines = db.JournalEntryLines.AsNoTracking()
            .Where(l => l.AccountId == accountId && db.JournalEntries.Any(j => j.Id == l.JournalEntryId && j.Status == DocumentStatus.Posted && j.BranchId == branchId));
        return await lines.SumAsync(l => l.Debit, cancellationToken) - await lines.SumAsync(l => l.Credit, cancellationToken);
    }

    /// <summary>The account of a category; a category without one posts to Miscellaneous.</summary>
    public static Guid AccountOf(ExpenseCategory category, IReadOnlyDictionary<string, Guid> accounts) =>
        category.AccountId ?? accounts[SystemAccounts.Miscellaneous];

    /// <summary>The branches a person works in (an owner, or someone without branches set, every active branch).</summary>
    public static async Task<List<Branch>> BranchesAsync(IAppDbContext db, Guid organizationId, Guid userId, CancellationToken cancellationToken)
    {
        var branches = await db.Branches.AsNoTracking().Where(b => b.OrganizationId == organizationId && b.IsActive)
            .OrderByDescending(b => b.IsDefault).ThenBy(b => b.Name).ToListAsync(cancellationToken);
        var own = await db.UserBranches.AsNoTracking().Where(b => b.UserId == userId).Select(b => b.BranchId).ToListAsync(cancellationToken);
        var ownerRole = Role.Normalize(SystemRoles.Owner);
        var isOwner = await db.UserRoles.AnyAsync(r => r.UserId == userId && r.Role!.NormalizedName == ownerRole, cancellationToken);
        return isOwner || own.Count == 0 ? branches : [.. branches.Where(b => own.Contains(b.Id))];
    }
}

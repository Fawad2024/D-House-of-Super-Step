using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Expenses;

/// <summary>The operations of <see cref="ExpenseSetupService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IExpenseSetupService
{
    Task<IReadOnlyList<ExpenseCategoryItem>> GetCategoriesAsync(CancellationToken cancellationToken = default);
    Task<Guid> SaveCategoryAsync(Guid? id, string? name, ExpensePrivacy privacy, bool isActive, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RecurringExpenseItem>> GetDueAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RecurringExpenseItem>> GetRecurringAsync(CancellationToken cancellationToken = default);
    Task<Guid> SaveRecurringAsync(RecurringExpenseInput input, CancellationToken cancellationToken = default);
    Task SkipAsync(Guid recurringExpenseId, DateOnly dueDate, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BudgetLine>> GetBudgetAsync(DateOnly month, CancellationToken cancellationToken = default);
    Task SaveBudgetAsync(DateOnly month, IReadOnlyDictionary<Guid, decimal> amounts, CancellationToken cancellationToken = default);
}

/// <summary>
/// The set-up of expenses: categories (each with its own account), regular expenses and monthly budgets. A regular
/// expense never posts anything: it only reminds that it is due, and each due date is entered or skipped once.
/// </summary>
public sealed class ExpenseSetupService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext) : IExpenseSetupService
{
    /// <summary>A regular expense is offered this many days before it is due.</summary>
    public const int DueSoonDays = 5;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    // ------------------------------------------------------------------ categories

    public async Task<IReadOnlyList<ExpenseCategoryItem>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.AccountsManageExpenses);
        await using var db = dbFactory.CreateDbContext();
        var access = ExpenseAccess.Of(session);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OrganizationId == organizationId).ToDictionaryAsync(a => a.Id, a => $"{a.Code} {a.Name}", cancellationToken);
        return [.. (await db.ExpenseCategories.AsNoTracking().Where(c => c.OrganizationId == organizationId).OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
                .ToListAsync(cancellationToken)).Where(c => access.CanSee(c.Privacy))
            .Select(c => new ExpenseCategoryItem(c.Id, c.Name, c.Privacy, c.IsActive, c.AccountId is { } id ? accounts.GetValueOrDefault(id) ?? string.Empty : string.Empty))];
    }

    /// <summary>Adds a category with an expense account of its own, or changes one. Categories are switched off, never deleted.</summary>
    public async Task<Guid> SaveCategoryAsync(Guid? id, string? name, ExpensePrivacy privacy, bool isActive, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsManageExpenses, cancellationToken);
        var access = ExpenseAccess.Of(actor);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var trimmed = ExpenseService.Text(name) ?? throw new AppValidationException("Type the name of the category.");
        if (!access.CanSee(privacy))
        {
            throw new AppValidationException("You cannot make a category private when you may not see it yourself.");
        }

        var key = Check.NormalizeKey(trimmed);
        if (await db.ExpenseCategories.IgnoreQueryFilters().AnyAsync(c => c.OrganizationId == organizationId && c.NormalizedName == key && c.Id != id, cancellationToken))
        {
            throw new AppValidationException($"A category named \"{trimmed}\" already exists. If it is switched off, switch it on again.");
        }

        ExpenseCategory category;
        if (id is { } existingId)
        {
            category = await db.ExpenseCategories.SingleOrDefaultAsync(c => c.Id == existingId && c.OrganizationId == organizationId, cancellationToken)
                ?? throw new NotFoundException("The category no longer exists.");
            if (!access.CanSee(category.Privacy))
            {
                throw new PermissionDeniedException("You may not see this category.") { Permission = Permissions.AccountsViewConfidentialExpenses };
            }

            var before = category.Name;
            Guard.Domain(() =>
            {
                category.Rename(trimmed);
                category.SetPrivacy(privacy);
                category.SetActive(isActive);
            });

            // The account of a category the shop added follows its name; the built-in accounts keep theirs.
            if (category.AccountId is { } accountId && before != trimmed
                && await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && !a.IsSystem, cancellationToken) is { } account)
            {
                Guard.Domain(() => account.Rename(trimmed));
            }

            AuditTrail.Record(db, Now, actor.Session, AuditActions.ExpenseCategoryUpdated, nameof(ExpenseCategory), category.Id.ToString(),
                (before == trimmed ? trimmed : $"{before} renamed to {trimmed}") + $": {(isActive ? "in use" : "switched off")}; seen by: {ExpenseText.Of(privacy).ToLowerInvariant()}.");
        }
        else
        {
            var code = await NextAccountCodeAsync(db, organizationId, cancellationToken);
            var account = Guard.Domain(() => new Account(organizationId, code, trimmed, AccountType.Expense, null, isPostable: true));
            db.Accounts.Add(account);
            var order = await db.ExpenseCategories.Where(c => c.OrganizationId == organizationId).Select(c => (int?)c.SortOrder).MaxAsync(cancellationToken) ?? 0;
            category = Guard.Domain(() => new ExpenseCategory(organizationId, trimmed, account.Id, privacy, order + 10));
            category.SetActive(isActive);
            db.ExpenseCategories.Add(category);
            AuditTrail.Record(db, Now, actor.Session, AuditActions.ExpenseCategoryCreated, nameof(ExpenseCategory), category.Id.ToString(),
                $"{trimmed} (account {code}); seen by: {ExpenseText.Of(privacy).ToLowerInvariant()}.");
        }

        await SaveAsync(db, cancellationToken);
        return category.Id;
    }

    private static async Task<string> NextAccountCodeAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var used = (await db.Accounts.IgnoreQueryFilters().Where(a => a.OrganizationId == organizationId).Select(a => a.Code).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var code = SystemAccounts.FirstCustomExpenseCode;
        while (used.Contains(code.ToString(CultureInfo.InvariantCulture)))
        {
            code += 1;
        }

        return code.ToString(CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ regular expenses

    /// <summary>Regular expenses that are due (or will be in a few days), for people who enter expenses.</summary>
    public async Task<IReadOnlyList<RecurringExpenseItem>> GetDueAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.AccountsCreateExpense);
        await using var db = dbFactory.CreateDbContext();
        return await RecurringItemsAsync(db, await ExpenseService.DueAsync(db, ExpenseAccess.Of(session), Today, cancellationToken), cancellationToken);
    }

    public async Task<IReadOnlyList<RecurringExpenseItem>> GetRecurringAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.AccountsManageExpenses);
        await using var db = dbFactory.CreateDbContext();
        var access = ExpenseAccess.Of(session);
        var rows = await db.RecurringExpenses.AsNoTracking().OrderByDescending(r => r.IsActive).ThenBy(r => r.NextDueDate).ToListAsync(cancellationToken);
        var privacy = await db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Privacy, cancellationToken);
        return await RecurringItemsAsync(db, [.. rows.Where(r => access.CanSee(privacy[r.ExpenseCategoryId]))], cancellationToken);
    }

    public async Task<Guid> SaveRecurringAsync(RecurringExpenseInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsManageExpenses, cancellationToken);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var category = await ExpenseService.CategoryAsync(db, context.Organization.Id, ExpenseAccess.Of(actor), input.CategoryId, cancellationToken);
        var amount = ExpenseService.CheckAmount(input.Amount);
        var description = ExpenseService.Text(input.Description) ?? category.Name;
        var payee = ExpenseService.Text(input.Payee);
        if (!Enum.IsDefined(input.Frequency))
        {
            throw new AppValidationException("Choose how often it is paid.");
        }

        RecurringExpense template;
        if (input.Id is { } id)
        {
            template = await db.RecurringExpenses.SingleOrDefaultAsync(r => r.Id == id, cancellationToken)
                ?? throw new NotFoundException("This regular expense no longer exists.");
            EnsureStart(input.FirstDueDate, template.StartDate);
            if ((input.FirstDueDate != template.StartDate || input.Frequency != template.Frequency)
                && await db.Expenses.Where(e => e.RecurringExpenseId == id).MaxAsync(e => e.RecurringDueDate, cancellationToken) is { } entered && input.FirstDueDate <= entered)
            {
                throw new AppValidationException(
                    $"This expense was already entered for {ExpenseText.Day(entered)}. To change how often it comes, choose a first date after that.");
            }

            Guard.Domain(() =>
            {
                template.Update(category.Id, description, amount, payee);
                template.SetSchedule(input.Frequency, input.FirstDueDate, input.EndDate);
                template.SetActive(input.IsActive);
            });
        }
        else
        {
            EnsureStart(input.FirstDueDate, null);
            var branch = (await ExpensePosting.BranchesAsync(db, context.Organization.Id, actor.User.Id, cancellationToken)).SingleOrDefault(b => b.Id == input.BranchId)
                ?? throw new AppValidationException("Choose a branch you work in.");
            template = Guard.Domain(() => new RecurringExpense(branch.Id, category.Id, description, amount, payee, input.Frequency, input.FirstDueDate, input.EndDate));
            template.SetActive(input.IsActive);
            db.RecurringExpenses.Add(template);
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.RecurringExpenseSaved, nameof(RecurringExpense), template.Id.ToString(),
            category.Privacy == ExpensePrivacy.Normal
                ? $"{description}: {ExpenseText.Rs(amount)} {ExpenseText.Of(input.Frequency).ToLowerInvariant()}, next on {ExpenseText.Day(template.NextDueDate)}{(input.IsActive ? string.Empty : ", switched off")}."
                : $"A private regular expense, {ExpenseText.Of(input.Frequency).ToLowerInvariant()}{(input.IsActive ? string.Empty : ", switched off")}.");
        await SaveAsync(db, cancellationToken);
        return template.Id;
    }

    /// <summary>Passes over one due date (the expense was not needed, or was entered by hand).</summary>
    public async Task SkipAsync(Guid recurringExpenseId, DateOnly dueDate, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsCreateExpense, cancellationToken);
        var template = await db.RecurringExpenses.SingleOrDefaultAsync(r => r.Id == recurringExpenseId, cancellationToken)
            ?? throw new NotFoundException("This regular expense no longer exists.");
        var privacy = await db.ExpenseCategories.IgnoreQueryFilters().Where(c => c.Id == template.ExpenseCategoryId).Select(c => c.Privacy).SingleAsync(cancellationToken);
        if (!ExpenseAccess.Of(actor).CanSee(privacy))
        {
            throw new PermissionDeniedException("You may not see this regular expense.") { Permission = Permissions.AccountsViewConfidentialExpenses };
        }

        if (!template.IsDue(Today.AddDays(DueSoonDays)))
        {
            throw new AppValidationException("This regular expense is not due. Refresh the page.");
        }

        Guard.Domain(() => template.Advance(dueDate));
        AuditTrail.Record(db, Now, actor.Session, AuditActions.RecurringExpenseSkipped, nameof(RecurringExpense), template.Id.ToString(),
            (privacy == ExpensePrivacy.Normal ? template.Description : "A private regular expense") + $" due on {ExpenseText.Day(dueDate)} skipped.");
        await SaveAsync(db, cancellationToken);
    }

    private void EnsureStart(DateOnly first, DateOnly? current)
    {
        // An old start date would offer every missed month at once.
        if (first != current && first < Today.AddMonths(-3))
        {
            throw new AppValidationException("Choose a first date within the last 3 months. Enter older expenses one by one.");
        }
    }

    private async Task<List<RecurringExpenseItem>> RecurringItemsAsync(IAppDbContext db, List<RecurringExpense> rows, CancellationToken cancellationToken)
    {
        var names = await db.ExpenseCategories.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var today = Today;
        return [.. rows.Select(r => new RecurringExpenseItem(r.Id, r.BranchId, r.ExpenseCategoryId, names.GetValueOrDefault(r.ExpenseCategoryId) ?? "Unknown", r.Description,
            r.Amount, r.Payee, r.Frequency, r.StartDate, r.EndDate, r.NextDueDate, r.IsActive, r.IsDue(today), r.IsFinished))];
    }

    // ------------------------------------------------------------------ budgets

    /// <summary>Budget and spending of each category in a month (this computer's branch). Categories without either are included, so a budget can be typed.</summary>
    public async Task<IReadOnlyList<BudgetLine>> GetBudgetAsync(DateOnly month, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.AccountsViewExpenses);
        await using var db = dbFactory.CreateDbContext();
        return await BudgetAsync(db, displayTimeZone, ExpenseAccess.Of(session), month, cancellationToken);
    }

    internal static async Task<List<BudgetLine>> BudgetAsync(IAppDbContext db, DisplayTimeZone timeZone, ExpenseAccess access, DateOnly month, CancellationToken cancellationToken)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var branchId = context.Branch.Id;
        var budgets = await db.ExpenseBudgets.AsNoTracking().Where(b => b.BranchId == branchId && b.Month == first)
            .ToDictionaryAsync(b => b.ExpenseCategoryId, b => b.Amount, cancellationToken);
        var spent = (await ExpenseFigures.LoadAsync(db, timeZone, access, first, first.AddMonths(1).AddDays(-1), cancellationToken)).Where(f => f.BranchId == branchId)
            .GroupBy(f => f.CategoryId ?? Guid.Empty).ToDictionary(g => g.Key, g => g.Sum(f => f.Amount));
        return [.. (await db.ExpenseCategories.AsNoTracking().Where(c => c.OrganizationId == context.Organization.Id).OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
                .ToListAsync(cancellationToken))
            .Where(c => access.CanSee(c.Privacy) && (c.IsActive || budgets.ContainsKey(c.Id) || spent.ContainsKey(c.Id)))
            .Select(c => new BudgetLine(c.Id, c.Name, budgets.GetValueOrDefault(c.Id), spent.GetValueOrDefault(c.Id)))];
    }

    /// <summary>Saves the budgets of a month for this computer's branch (0 removes a budget).</summary>
    public async Task SaveBudgetAsync(DateOnly month, IReadOnlyDictionary<Guid, decimal> amounts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(amounts);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.AccountsManageExpenses, cancellationToken);
        var access = ExpenseAccess.Of(actor);
        var first = new DateOnly(month.Year, month.Month, 1);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var categories = await db.ExpenseCategories.AsNoTracking().Where(c => c.OrganizationId == context.Organization.Id).ToDictionaryAsync(c => c.Id, cancellationToken);
        var existing = await db.ExpenseBudgets.Where(b => b.BranchId == context.Branch.Id && b.Month == first).ToDictionaryAsync(b => b.ExpenseCategoryId, cancellationToken);
        var changes = new List<string>();
        foreach (var (categoryId, amount) in amounts)
        {
            if (!categories.TryGetValue(categoryId, out var category) || !access.CanSee(category.Privacy))
            {
                throw new AppValidationException("Choose an expense category you may see.");
            }

            if (amount is < 0 or > ExpenseService.MaxAmount || decimal.Round(amount, 2) != amount)
            {
                throw new AppValidationException($"Type the budget of {category.Name} in rupees.");
            }

            var current = existing.GetValueOrDefault(categoryId);
            if ((current?.Amount ?? 0m) == amount)
            {
                continue;
            }

            if (current is null)
            {
                db.ExpenseBudgets.Add(Guard.Domain(() => new ExpenseBudget(context.Branch.Id, categoryId, first, amount)));
            }
            else
            {
                Guard.Domain(() => current.SetAmount(amount));
            }

            changes.Add(category.Privacy == ExpensePrivacy.Normal ? $"{category.Name} {ExpenseText.Rs(amount)}" : $"{category.Name} changed");
        }

        if (changes.Count == 0)
        {
            return;
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.ExpenseBudgetChanged, nameof(ExpenseBudget), null,
            $"Budget of {first.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}: {string.Join(", ", changes)}.");
        await SaveAsync(db, cancellationToken);
    }

    private static async Task SaveAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new AppValidationException("Someone else saved at the same moment. Refresh the page and try again.", ex);
        }
    }
}

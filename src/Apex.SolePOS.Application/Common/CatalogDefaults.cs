using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Common;

/// <summary>Reference data of the product catalogue that every shop starts with.</summary>
public static class CatalogDefaults
{
    /// <summary>
    /// Adds the default footwear categories once (at setup, or when an older database is upgraded). Categories the
    /// shop already has are kept; once applied, categories the owner switched off or renamed are never added again.
    /// The caller saves the changes.
    /// </summary>
    public static async Task ApplyDefaultCategoriesAsync(IAppDbContext db, Guid organizationId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (await db.AppSettings.AnyAsync(s => s.Key == AppSettingKeys.DefaultCategoriesApplied, cancellationToken)
            || db.AppSettings.Local.Any(s => s.Key == AppSettingKeys.DefaultCategoriesApplied))
        {
            return;
        }

        var existing = (await db.Categories.IgnoreQueryFilters().Where(c => c.OrganizationId == organizationId)
            .Select(c => c.NormalizedName).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var order = 0;
        foreach (var name in DefaultCategories.Names)
        {
            order += 10;
            if (existing.Add(Check.NormalizeKey(name)))
            {
                var category = new Category(organizationId, name, order);
                category.SetAccessory(name == DefaultCategories.Accessories);
                db.Categories.Add(category);
            }
        }

        db.AppSettings.Add(new AppSetting(AppSettingKeys.DefaultCategoriesApplied, "true", nowUtc));
    }

    /// <summary>
    /// Adds the default expense categories (rent, electricity, salaries…) once, each linked to its own account. Call it
    /// after the system accounts exist. The caller saves the changes.
    /// </summary>
    public static async Task ApplyDefaultExpenseCategoriesAsync(IAppDbContext db, Guid organizationId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (await db.AppSettings.AnyAsync(s => s.Key == AppSettingKeys.DefaultExpenseCategoriesApplied, cancellationToken)
            || db.AppSettings.Local.Any(s => s.Key == AppSettingKeys.DefaultExpenseCategoriesApplied))
        {
            return;
        }

        var accounts = await Inventory.InventoryJournal.EnsureAccountsAsync(db, organizationId, cancellationToken);
        var existing = (await db.ExpenseCategories.IgnoreQueryFilters().Where(c => c.OrganizationId == organizationId)
            .Select(c => c.NormalizedName).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var order = 0;
        foreach (var category in DefaultExpenseCategories.All)
        {
            order += 10;
            if (existing.Add(Check.NormalizeKey(category.Name)))
            {
                db.ExpenseCategories.Add(new ExpenseCategory(organizationId, category.Name, accounts[category.AccountCode], category.Privacy, order));
            }
        }

        db.AppSettings.Add(new AppSetting(AppSettingKeys.DefaultExpenseCategoriesApplied, "true", nowUtc));
    }

    /// <summary>Adds the seasonal collections (Eid, summer, winter, bridal…) once. The caller saves the changes.</summary>
    public static async Task ApplyDefaultCollectionsAsync(IAppDbContext db, Guid organizationId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (await db.AppSettings.AnyAsync(s => s.Key == AppSettingKeys.DefaultCollectionsApplied, cancellationToken)
            || db.AppSettings.Local.Any(s => s.Key == AppSettingKeys.DefaultCollectionsApplied))
        {
            return;
        }

        var existing = (await db.Collections.IgnoreQueryFilters().Where(c => c.OrganizationId == organizationId)
            .Select(c => c.NormalizedName).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        db.Collections.AddRange(DefaultCollections.Names.Where(n => existing.Add(Check.NormalizeKey(n))).Select(n => new Collection(organizationId, n)));
        db.AppSettings.Add(new AppSetting(AppSettingKeys.DefaultCollectionsApplied, "true", nowUtc));
    }
}

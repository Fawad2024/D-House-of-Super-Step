using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Catalog;

public sealed record NamedOption(Guid Id, string Name);

public sealed record CategoryItem(Guid Id, string Name, int SortOrder, bool IsActive, int ProductCount, bool IsAccessory);

public sealed record BrandItem(Guid Id, string Name, bool IsActive, int ProductCount);

/// <summary>Names offered in the product form (the form also accepts new names, which are created when saving).</summary>
public sealed record CatalogLookups(
    IReadOnlyList<NamedOption> Categories,
    IReadOnlyList<string> Brands,
    IReadOnlyList<string> Suppliers,
    IReadOnlyList<string> Materials,
    IReadOnlyList<string> Seasons,
    IReadOnlyList<string> Collections,
    IReadOnlyList<string> Colours)
{
    /// <summary>The active tax groups (an article in none carries no tax).</summary>
    public IReadOnlyList<NamedOption> TaxGroups { get; init; } = [];
}

/// <summary>The operations of <see cref="CatalogService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ICatalogService
{
    Task<CatalogLookups> GetLookupsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CategoryItem>> GetCategoriesAsync(CancellationToken cancellationToken = default);
    Task<Guid> CreateCategoryAsync(string name, CancellationToken cancellationToken = default);
    Task RenameCategoryAsync(Guid categoryId, string name, CancellationToken cancellationToken = default);
    Task SetCategoryActiveAsync(Guid categoryId, bool active, CancellationToken cancellationToken = default);
    Task SetCategoryAccessoryAsync(Guid categoryId, bool isAccessory, CancellationToken cancellationToken = default);
    Task MoveCategoryAsync(Guid categoryId, int direction, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BrandItem>> GetBrandsAsync(CancellationToken cancellationToken = default);
    Task<Guid> CreateBrandAsync(string name, CancellationToken cancellationToken = default);
    Task RenameBrandAsync(Guid brandId, string name, CancellationToken cancellationToken = default);
    Task SetBrandActiveAsync(Guid brandId, bool active, CancellationToken cancellationToken = default);
}

/// <summary>Product categories and brands, and the names offered when adding products.</summary>
public sealed class CatalogService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext) : ICatalogService
{
    public async Task<CatalogLookups> GetLookupsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var categories = await db.Categories.AsNoTracking().Where(c => c.OrganizationId == organizationId && c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).Select(c => new NamedOption(c.Id, c.Name)).ToListAsync(cancellationToken);
        return new CatalogLookups(
            categories,
            await Names(db.Brands.Where(b => b.OrganizationId == organizationId && b.IsActive)),
            await db.Suppliers.AsNoTracking().Where(s => s.OrganizationId == organizationId && s.IsActive).OrderBy(s => s.Name).Select(s => s.Name).ToListAsync(cancellationToken),
            await Names(db.Materials.Where(m => m.OrganizationId == organizationId && m.IsActive)),
            await Names(db.Seasons.Where(s => s.OrganizationId == organizationId && s.IsActive)),
            await Names(db.Collections.Where(c => c.OrganizationId == organizationId && c.IsActive)),
            await Names(db.Colours.Where(c => c.OrganizationId == organizationId && c.IsActive)))
        {
            TaxGroups = [.. (await db.TaxCategories.AsNoTracking().Where(t => t.OrganizationId == organizationId && t.IsActive).OrderBy(t => t.Name)
                .Select(t => new { t.Id, t.Name, t.IsExempt }).ToListAsync(cancellationToken))
                .Select(t => new NamedOption(t.Id, t.IsExempt ? $"{t.Name} (exempt)" : t.Name))],
        };

        Task<List<string>> Names<T>(IQueryable<T> query) where T : NamedMasterEntity =>
            query.AsNoTracking().OrderBy(e => e.Name).Select(e => e.Name).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CategoryItem>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        return await db.Categories.AsNoTracking().Where(c => c.OrganizationId == organizationId).OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new CategoryItem(c.Id, c.Name, c.SortOrder, c.IsActive, db.Products.Count(p => p.CategoryId == c.Id), c.IsAccessory))
            .ToListAsync(cancellationToken);
    }

    public async Task<Guid> CreateCategoryAsync(string name, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageCategories, cancellationToken);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var nextOrder = (await db.Categories.Where(c => c.OrganizationId == organizationId).MaxAsync(c => (int?)c.SortOrder, cancellationToken) ?? 0) + 10;
        var category = Guard.Domain(() => new Category(organizationId, name, nextOrder));
        await EnsureCategoryNameFreeAsync(db, category, cancellationToken);
        db.Categories.Add(category);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CategoryCreated, nameof(Category), category.Id.ToString(), $"Added category '{category.Name}'.");
        await db.SaveChangesAsync(cancellationToken);
        return category.Id;
    }

    public async Task RenameCategoryAsync(Guid categoryId, string name, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageCategories, cancellationToken);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, cancellationToken) ?? throw new NotFoundException("The category no longer exists.");
        var before = category.Name;
        Guard.Domain(() => category.Rename(name));
        if (before == category.Name)
        {
            return;
        }

        await EnsureCategoryNameFreeAsync(db, category, cancellationToken);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CategoryUpdated, nameof(Category), category.Id.ToString(), $"Renamed category '{before}' to '{category.Name}'.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Switches a category off (products keep it; new products cannot use it) or on again.</summary>
    public async Task SetCategoryActiveAsync(Guid categoryId, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageCategories, cancellationToken);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, cancellationToken) ?? throw new NotFoundException("The category no longer exists.");
        if (category.IsActive == active)
        {
            return;
        }

        if (!active && !await db.Categories.AnyAsync(c => c.OrganizationId == category.OrganizationId && c.IsActive && c.Id != category.Id, cancellationToken))
        {
            throw new AppValidationException("At least one category must stay switched on.");
        }

        category.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CategoryUpdated, nameof(Category), category.Id.ToString(),
            $"{(active ? "Switched on" : "Switched off")} category '{category.Name}'.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Says whether the category is accessories (bags, socks, polish) or footwear. From the next sale on, the cost of
    /// what is sold goes to that cost of sales account; earlier sales stay as they were posted.
    /// </summary>
    public async Task SetCategoryAccessoryAsync(Guid categoryId, bool isAccessory, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageCategories, cancellationToken);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, cancellationToken) ?? throw new NotFoundException("The category no longer exists.");
        if (category.IsAccessory == isAccessory)
        {
            return;
        }

        category.SetAccessory(isAccessory);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CategoryUpdated, nameof(Category), category.Id.ToString(),
            $"'{category.Name}' counts as {(isAccessory ? "accessories" : "footwear")}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Moves a category one place up (-1) or down (+1) in the lists.</summary>
    public async Task MoveCategoryAsync(Guid categoryId, int direction, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageCategories, cancellationToken);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, cancellationToken) ?? throw new NotFoundException("The category no longer exists.");
        var ordered = await db.Categories.Where(c => c.OrganizationId == category.OrganizationId).OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(cancellationToken);
        var index = ordered.FindIndex(c => c.Id == categoryId);
        var target = index + Math.Sign(direction);
        if (direction == 0 || target < 0 || target >= ordered.Count)
        {
            return;
        }

        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].SetSortOrder((i + 1) * 10);
        }

        AuditTrail.Record(db, Now, actor.Session, AuditActions.CategoryUpdated, nameof(Category), category.Id.ToString(), $"Moved category '{category.Name}' {(direction < 0 ? "up" : "down")}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BrandItem>> GetBrandsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        return await db.Brands.AsNoTracking().Where(b => b.OrganizationId == organizationId).OrderBy(b => b.Name)
            .Select(b => new BrandItem(b.Id, b.Name, b.IsActive, db.Products.Count(p => p.BrandId == b.Id)))
            .ToListAsync(cancellationToken);
    }

    public async Task<Guid> CreateBrandAsync(string name, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageCategories, cancellationToken);
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var brand = Guard.Domain(() => new Brand(organizationId, name));
        await EnsureBrandNameFreeAsync(db, brand, cancellationToken);
        db.Brands.Add(brand);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.BrandCreated, nameof(Brand), brand.Id.ToString(), $"Added brand '{brand.Name}'.");
        await db.SaveChangesAsync(cancellationToken);
        return brand.Id;
    }

    public async Task RenameBrandAsync(Guid brandId, string name, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageCategories, cancellationToken);
        var brand = await db.Brands.SingleOrDefaultAsync(b => b.Id == brandId, cancellationToken) ?? throw new NotFoundException("The brand no longer exists.");
        var before = brand.Name;
        Guard.Domain(() => brand.Rename(name));
        if (before == brand.Name)
        {
            return;
        }

        await EnsureBrandNameFreeAsync(db, brand, cancellationToken);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.BrandUpdated, nameof(Brand), brand.Id.ToString(), $"Renamed brand '{before}' to '{brand.Name}'.");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetBrandActiveAsync(Guid brandId, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageCategories, cancellationToken);
        var brand = await db.Brands.SingleOrDefaultAsync(b => b.Id == brandId, cancellationToken) ?? throw new NotFoundException("The brand no longer exists.");
        if (brand.IsActive == active)
        {
            return;
        }

        brand.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.BrandUpdated, nameof(Brand), brand.Id.ToString(), $"{(active ? "Switched on" : "Switched off")} brand '{brand.Name}'.");
        await db.SaveChangesAsync(cancellationToken);
    }

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private static async Task EnsureCategoryNameFreeAsync(IAppDbContext db, Category category, CancellationToken cancellationToken)
    {
        if (await db.Categories.IgnoreQueryFilters().AnyAsync(c => c.OrganizationId == category.OrganizationId && c.NormalizedName == category.NormalizedName && c.Id != category.Id,
            cancellationToken))
        {
            throw new AppValidationException($"There is already a category called '{category.Name}'.");
        }
    }

    private static async Task EnsureBrandNameFreeAsync(IAppDbContext db, Brand brand, CancellationToken cancellationToken)
    {
        if (await db.Brands.IgnoreQueryFilters().AnyAsync(b => b.OrganizationId == brand.OrganizationId && b.NormalizedName == brand.NormalizedName && b.Id != brand.Id,
            cancellationToken))
        {
            throw new AppValidationException($"There is already a brand called '{brand.Name}'.");
        }
    }
}

using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Tax;

/// <summary>A rate of a tax group from a day on.</summary>
public sealed record TaxRateItem(DateOnly? EffectiveFrom, decimal RatePercent);

/// <summary>A tax group with its rate today, its rate history and how many articles use it.</summary>
public sealed record TaxGroupItem(Guid Id, string Name, decimal RateToday, bool PricesIncludeTax, bool IsExempt, bool IsActive, int Articles,
    IReadOnlyList<TaxRateItem> Rates)
{
    /// <summary>A rate change already set for a later day, if any.</summary>
    public TaxRateItem? NextChange { get; init; }

    public string RateText => IsExempt ? "Exempt" : TaxService.Percent(RateToday);
    public string BasisText => IsExempt ? "No tax" : PricesIncludeTax ? "Price includes tax" : "Tax added to the price";
}

/// <summary>The tax page: the business's registration, the rules and the tax groups.</summary>
public sealed record TaxOverview(TaxRegistrationStatus Status, string? Ntn, string? Strn, bool ChargesTax, TaxSettings Settings, IReadOnlyList<TaxGroupItem> Groups,
    DateOnly Today, bool CanManage)
{
    public string StatusText => Status switch
    {
        TaxRegistrationStatus.SalesTax => $"Registered for sales tax (NTN {Ntn}, STRN {Strn}). Sales tax is charged on articles of a tax group.",
        TaxRegistrationStatus.IncomeTax => $"Income tax only (NTN {Ntn}). No sales tax is charged at the till.",
        _ => "Not registered for tax. No sales tax is charged at the till.",
    };
}

/// <summary>A new tax group or a change to one. <paramref name="RatePercent"/> is only used when a group is created.</summary>
public sealed record TaxGroupInput(string Name, decimal RatePercent, bool PricesIncludeTax, bool IsExempt, bool IsActive = true);

/// <summary>The operations of <see cref="TaxService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ITaxService
{
    Task<TaxOverview> GetOverviewAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Catalog.NamedOption>> GetGroupChoicesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Catalog.NamedOption>> GetCategoryChoicesAsync(CancellationToken cancellationToken = default);
    Task SaveSettingsAsync(TaxSettings settings, CancellationToken cancellationToken = default);
    Task<Guid> AddGroupAsync(TaxGroupInput input, CancellationToken cancellationToken = default);
    Task ChangeGroupAsync(Guid id, TaxGroupInput input, CancellationToken cancellationToken = default);
    Task AddRateAsync(Guid groupId, decimal ratePercent, DateOnly effectiveFrom, CancellationToken cancellationToken = default);
    Task<int> AssignCategoryAsync(Guid categoryId, Guid? groupId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Sales tax setup: tax groups (each article belongs to one or none), their rates by date, and the shop's rules
/// (rounding, discounts). There is no built-in rate; the till charges sales tax only when the business is registered for
/// sales tax. Past sales keep the tax they were made with: a change applies from its day on.
/// </summary>
public sealed class TaxService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext, DisplayTimeZone timeZone) : ITaxService
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(timeZone.ToLocal(Now));

    public static string Percent(decimal rate) => rate.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    public async Task<TaxOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.TaxView);
        await using var db = dbFactory.CreateDbContext();
        var organization = await db.Organizations.AsNoTracking().Select(o => new { o.TaxStatus, o.TaxNumber, o.SalesTaxNumber }).FirstAsync(cancellationToken);
        var table = await TaxTable.LoadAsync(db, cancellationToken);
        var groups = await db.TaxCategories.AsNoTracking().OrderBy(t => t.Name)
            .Select(t => new { t.Id, t.Name, t.RatePercent, t.PricesIncludeTax, t.IsExempt, t.IsActive, Articles = db.Products.Count(p => p.TaxCategoryId == t.Id) })
            .ToListAsync(cancellationToken);
        var rates = (await db.TaxCategoryRates.AsNoTracking().ToListAsync(cancellationToken)).GroupBy(r => r.TaxCategoryId).ToDictionary(g => g.Key, g => g.ToList());
        var today = Today;
        var items = groups.Select(g =>
        {
            var history = rates.GetValueOrDefault(g.Id) ?? [];
            var group = new TaxGroup(g.Id, g.Name, g.RatePercent, g.PricesIncludeTax, g.IsExempt, g.IsActive,
                [.. history.OrderBy(r => r.EffectiveFrom).Select(r => (r.EffectiveFrom, r.RatePercent))]);
            var next = history.Where(r => r.EffectiveFrom > today).MinBy(r => r.EffectiveFrom);
            return new TaxGroupItem(g.Id, g.Name, group.RateOn(today), g.PricesIncludeTax, g.IsExempt, g.IsActive, g.Articles,
                [new TaxRateItem(null, g.RatePercent), .. history.OrderBy(r => r.EffectiveFrom).Select(r => new TaxRateItem(r.EffectiveFrom, r.RatePercent))])
            {
                NextChange = next is null ? null : new TaxRateItem(next.EffectiveFrom, next.RatePercent),
            };
        }).ToList();
        return new TaxOverview(organization.TaxStatus, organization.TaxNumber, organization.SalesTaxNumber, table.ChargesTax, table.Settings, items, today,
            session.HasPermission(Permissions.TaxManage));
    }

    /// <summary>The active tax groups, for choosing an article's group.</summary>
    public async Task<IReadOnlyList<Catalog.NamedOption>> GetGroupChoicesAsync(CancellationToken cancellationToken = default)
    {
        userContext.DemandAuthenticated();
        await using var db = dbFactory.CreateDbContext();
        var groups = await db.TaxCategories.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name)
            .Select(t => new { t.Id, t.Name, t.IsExempt }).ToListAsync(cancellationToken);
        return [.. groups.Select(g => new Catalog.NamedOption(g.Id, g.IsExempt ? $"{g.Name} (exempt)" : g.Name))];
    }

    /// <summary>The product categories with how many articles each has, for putting a whole category in a tax group.</summary>
    public async Task<IReadOnlyList<Catalog.NamedOption>> GetCategoryChoicesAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.TaxManage);
        await using var db = dbFactory.CreateDbContext();
        var categories = await db.Categories.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, Articles = db.Products.Count(p => p.CategoryId == c.Id) }).ToListAsync(cancellationToken);
        return [.. categories.Select(c => new Catalog.NamedOption(c.Id, $"{c.Name} ({c.Articles} articles)"))];
    }

    public async Task SaveSettingsAsync(TaxSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var actor = userContext.Demand(Permissions.TaxManage);
        if (settings.Check() is { } error)
        {
            throw new AppValidationException(error);
        }

        var now = Now;
        await using var db = dbFactory.CreateDbContext();
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.TaxRounding, settings.Rounding.ToString(), now, cancellationToken);
        await AppSettingsStore.WriteAsync(db, AppSettingKeys.TaxDiscounts, settings.Discounts.ToString(), now, cancellationToken);
        AuditTrail.Record(db, now, actor, AuditActions.TaxSettingsChanged,
            details: $"Tax rounding: {(settings.Rounding == TaxRounding.PerLine ? "each item" : "once per bill")}; discounts: "
                     + (settings.Discounts == DiscountTaxTreatment.AfterDiscount ? "tax after discounts." : "tax on the full price."));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<Guid> AddGroupAsync(TaxGroupInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var actor = userContext.Demand(Permissions.TaxManage);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var group = Guard.Domain(() => new TaxCategory(context.Organization.Id, input.Name, input.RatePercent, input.PricesIncludeTax, input.IsExempt));
        await EnsureUniqueAsync(db, group.NormalizedName, null, cancellationToken);
        db.TaxCategories.Add(group);
        AuditTrail.Record(db, Now, actor, AuditActions.TaxGroupChanged, nameof(TaxCategory), group.Id.ToString(),
            $"Tax group \"{group.Name}\" added: {Describe(group)}.");
        await db.SaveChangesAsync(cancellationToken);
        return group.Id;
    }

    /// <summary>Renames a group, changes its price basis or exemption, or switches it off. Sales already made keep what they were sold with.</summary>
    public async Task ChangeGroupAsync(Guid id, TaxGroupInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var actor = userContext.Demand(Permissions.TaxManage);
        await using var db = dbFactory.CreateDbContext();
        var group = await db.TaxCategories.SingleOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw new NotFoundException("The tax group no longer exists.");
        var before = $"{group.Name}: {Describe(group)}{(group.IsActive ? string.Empty : ", off")}";
        Guard.Domain(() =>
        {
            group.Rename(input.Name);
            group.Change(input.PricesIncludeTax, input.IsExempt);
            group.SetActive(input.IsActive);
        });
        await EnsureUniqueAsync(db, group.NormalizedName, id, cancellationToken);
        AuditTrail.Record(db, Now, actor, AuditActions.TaxGroupChanged, nameof(TaxCategory), id.ToString(),
            $"Tax group changed from \"{before}\" to \"{group.Name}: {Describe(group)}{(group.IsActive ? string.Empty : ", off")}\". Sales already made are not changed.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// A new rate for a group from <paramref name="effectiveFrom"/> on (today or later: days already sold keep their rate).
    /// </summary>
    public async Task AddRateAsync(Guid groupId, decimal ratePercent, DateOnly effectiveFrom, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.TaxManage);
        if (effectiveFrom < Today)
        {
            throw new AppValidationException("A new rate starts today or later. Sales of earlier days keep the rate they were made with.");
        }

        await using var db = dbFactory.CreateDbContext();
        var group = await db.TaxCategories.AsNoTracking().SingleOrDefaultAsync(t => t.Id == groupId, cancellationToken)
                    ?? throw new NotFoundException("The tax group no longer exists.");
        if (group.IsExempt)
        {
            throw new AppValidationException($"\"{group.Name}\" is exempt from tax and has no rate.");
        }

        if (await db.TaxCategoryRates.AnyAsync(r => r.TaxCategoryId == groupId && r.EffectiveFrom == effectiveFrom, cancellationToken))
        {
            throw new AppValidationException($"\"{group.Name}\" already has a rate starting {effectiveFrom.ToString(DateFormats.Date, CultureInfo.InvariantCulture)}.");
        }

        var now = Now;
        var rate = Guard.Domain(() => new TaxCategoryRate(groupId, ratePercent, effectiveFrom, actor.UserId, now));
        db.TaxCategoryRates.Add(rate);
        AuditTrail.Record(db, now, actor, AuditActions.TaxRateChanged, nameof(TaxCategory), groupId.ToString(),
            $"Tax group \"{group.Name}\": {Percent(rate.RatePercent)} from {effectiveFrom.ToString(DateFormats.Date, CultureInfo.InvariantCulture)}.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Puts every article of a product category in a tax group (null: no group). Returns how many articles changed.</summary>
    public async Task<int> AssignCategoryAsync(Guid categoryId, Guid? groupId, CancellationToken cancellationToken = default)
    {
        var actor = userContext.Demand(Permissions.TaxManage);
        await using var db = dbFactory.CreateDbContext();
        var category = await db.Categories.AsNoTracking().Where(c => c.Id == categoryId).Select(c => c.Name).SingleOrDefaultAsync(cancellationToken)
                       ?? throw new NotFoundException("The category no longer exists.");
        var group = groupId is { } id
            ? await db.TaxCategories.AsNoTracking().Where(t => t.Id == id && t.IsActive).Select(t => t.Name).SingleOrDefaultAsync(cancellationToken)
              ?? throw new NotFoundException("The tax group no longer exists or is switched off.")
            : null;
        var products = await db.Products.Where(p => p.CategoryId == categoryId && p.TaxCategoryId != groupId).ToListAsync(cancellationToken);
        foreach (var product in products)
        {
            product.SetTaxCategory(groupId);
        }

        AuditTrail.Record(db, Now, actor, AuditActions.TaxGroupChanged, nameof(Category), categoryId.ToString(),
            $"{products.Count} articles of \"{category}\" put in {(group is null ? "no tax group" : $"tax group \"{group}\"")}.");
        await db.SaveChangesAsync(cancellationToken);
        return products.Count;
    }

    private static string Describe(TaxCategory group) =>
        group.IsExempt ? "exempt" : $"{Percent(group.RatePercent)}, {(group.PricesIncludeTax ? "price includes tax" : "tax added to the price")}";

    private static async Task EnsureUniqueAsync(IAppDbContext db, string normalizedName, Guid? id, CancellationToken cancellationToken)
    {
        if (await db.TaxCategories.AnyAsync(t => t.NormalizedName == normalizedName && t.Id != id, cancellationToken))
        {
            throw new AppValidationException("There is already a tax group with this name.");
        }
    }
}

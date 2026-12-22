using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Expenses;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Promotions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Promotions;

/// <summary>The operations of <see cref="PromotionService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IPromotionService
{
    Task<IReadOnlyList<PromotionListItem>> GetOffersAsync(CancellationToken cancellationToken = default);
    Task<PromotionDetails> GetOfferAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Guid> SaveAsync(SavePromotionRequest request, CancellationToken cancellationToken = default);
    Task SwitchAsync(Guid id, bool active, CancellationToken cancellationToken = default);
    Task<PromotionChoices> GetChoicesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PromotionTargetItem>> FindArticlesAsync(string? text, CancellationToken cancellationToken = default);
    Task AddCouponAsync(Guid promotionId, string? code, int? maxUses, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> MakeCouponsAsync(Guid promotionId, int count, int? maxUses, CancellationToken cancellationToken = default);
    Task SwitchCouponAsync(Guid couponId, bool active, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CollectionItem>> GetCollectionsAsync(CancellationToken cancellationToken = default);
    Task<Guid> SaveCollectionAsync(Guid? id, string? name, bool active, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CollectionArticleItem>> GetCollectionArticlesAsync(Guid collectionId, CancellationToken cancellationToken = default);
    Task<int> AddArticlesAsync(Guid collectionId, string? articleNumbers, CancellationToken cancellationToken = default);
    Task RemoveArticleAsync(Guid collectionId, Guid productId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The shop's offers, their coupons and the seasonal collections. An offer that was used on a sale keeps what it gives and
/// what it covers, so the history and the reports always tell the truth; to change those, copy it to a new offer.
/// </summary>
public sealed class PromotionService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<PromotionService> logger) : IPromotionService
{
    public const int MaxTargets = 1_000;
    public const int MaxNewCoupons = 500;
    private const int HistoryRows = 200;

    /// <summary>Letters and digits that cannot be mistaken for one another on paper.</summary>
    private const string CodeCharacters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    // ------------------------------------------------------------------ offers

    /// <summary>Every offer, those running now first.</summary>
    public async Task<IReadOnlyList<PromotionListItem>> GetOffersAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PromotionsView);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = await OrganizationAsync(db, cancellationToken);
        var promotions = await db.Promotions.AsNoTracking().Include(p => p.Targets).Where(p => p.OrganizationId == organizationId).ToListAsync(cancellationToken);
        var names = await TargetNamesAsync(db, [.. promotions.SelectMany(p => p.Targets).Select(t => (t.Kind, t.TargetId))], cancellationToken);
        var used = await UsedAsync(db, null, cancellationToken);
        return [.. promotions.Select(p =>
            {
                var (bills, discount) = used.GetValueOrDefault(p.Id);
                return new PromotionListItem(p.Id, p.Name, p.Terms, StateOf(p, Today), Covers(p.Targets.Select(t => (t.Kind, t.TargetId)), names), bills, discount);
            })
            .OrderBy(p => p.State).ThenBy(p => p.State == PromotionState.Ended ? -p.Terms.EndsOn.DayNumber : p.Terms.StartsOn.DayNumber).ThenBy(p => p.Terms.Priority).ThenBy(p => p.Name)];
    }

    public async Task<PromotionDetails> GetOfferAsync(Guid id, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PromotionsView);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = await OrganizationAsync(db, cancellationToken);
        var promotion = await db.Promotions.AsNoTracking().Include(p => p.Targets).SingleOrDefaultAsync(p => p.Id == id && p.OrganizationId == organizationId, cancellationToken)
            ?? throw new NotFoundException("The offer no longer exists.");
        var targets = promotion.Targets.Select(t => (t.Kind, t.TargetId)).ToList();
        var names = await TargetNamesAsync(db, targets, cancellationToken);
        var (bills, discount) = (await UsedAsync(db, id, cancellationToken)).GetValueOrDefault(id);
        var couponBills = (await db.SalePromotions.AsNoTracking().Where(p => p.PromotionId == id && p.CouponId != null)
            .Select(p => new { CouponId = p.CouponId!.Value, p.SaleId }).Distinct().ToListAsync(cancellationToken)).CountBy(c => c.CouponId).ToDictionary();
        var coupons = (await db.Coupons.AsNoTracking().Where(c => c.PromotionId == id).OrderBy(c => c.Code).ToListAsync(cancellationToken))
            .Select(c => new CouponItem(c.Id, c.Code, c.MaxUses, couponBills.GetValueOrDefault(c.Id), c.IsActive)).ToList();
        var key = id.ToString();
        var history = await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == nameof(Promotion) && a.EntityId == key)
            .OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id).Take(HistoryRows)
            .Select(a => new PromotionChange(a.OccurredAtUtc, a.Username, a.Details ?? string.Empty)).ToListAsync(cancellationToken);
        return new PromotionDetails(promotion.Id, promotion.Name, promotion.Notes, promotion.Terms,
            [.. targets.Where(names.ContainsKey).Select(t => new PromotionTargetItem(t.Kind, t.TargetId, names[t])).OrderBy(t => t.Kind).ThenBy(t => t.Name)],
            promotion.IsActive, StateOf(promotion, Today), bills > 0, bills, discount, coupons, await CoverageAsync(db, organizationId, promotion.ToRule(), cancellationToken), history);
    }

    /// <summary>Saves a new or changed offer and tells what it covers.</summary>
    public async Task<Guid> SaveAsync(SavePromotionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Terms);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PromotionsManage, cancellationToken);
        var organizationId = await OrganizationAsync(db, cancellationToken);
        var name = ExpenseService.Text(request.Name) ?? throw new AppValidationException("Type the name of the offer, as the customer will see it on the receipt.");
        List<(PromotionTargetKind Kind, Guid Id)> targets = [.. (request.Targets ?? []).Distinct()];
        if (targets.Count > MaxTargets)
        {
            throw new AppValidationException($"An offer can list at most {MaxTargets:N0} things. Put the articles in a collection and choose the collection.");
        }

        var names = await TargetNamesAsync(db, targets, cancellationToken);
        if (targets.Any(t => !names.ContainsKey(t)))
        {
            throw new AppValidationException("Something chosen for the offer no longer exists. Open the offer again.");
        }

        var terms = Guard.Domain(() => PromotionRules.Check(request.Terms, targets));
        var before = request.Id is { } id
            ? await db.Promotions.Include(p => p.Targets).SingleOrDefaultAsync(p => p.Id == id && p.OrganizationId == organizationId, cancellationToken)
                ?? throw new NotFoundException("The offer no longer exists.")
            : null;
        if (await db.Promotions.AnyAsync(p => p.OrganizationId == organizationId && p.Name == name && p.IsActive && p.Id != request.Id && p.EndsOn >= terms.StartsOn && p.StartsOn <= terms.EndsOn,
                cancellationToken))
        {
            throw new AppValidationException($"There is already an offer called \"{name}\" in these days. Choose another name, so the receipts and reports can tell them apart.");
        }

        if (terms.BelowMinimumApproved && before?.BelowMinimumApproved != true && !actor.Permissions.Contains(Permissions.SalesDiscountOverride))
        {
            throw new PermissionDeniedException(
                $"Letting an offer sell below the lowest price needs the \"{Permissions.All[Permissions.SalesDiscountOverride]}\" permission. Leave it off: a manager then approves such a sale at the till.")
            { Permission = Permissions.SalesDiscountOverride };
        }

        Promotion promotion;
        if (before is null)
        {
            promotion = Guard.Domain(() => new Promotion(organizationId, name, terms, targets));
            Guard.Domain(() => promotion.Rename(name, request.Notes));
            db.Promotions.Add(promotion);
            AuditTrail.Record(db, Now, actor.Session, AuditActions.PromotionCreated, nameof(Promotion), promotion.Id.ToString(), $"New offer \"{name}\": {Describe(promotion, names)}.");
        }
        else
        {
            promotion = before;
            var usedBills = (await UsedAsync(db, promotion.Id, cancellationToken)).GetValueOrDefault(promotion.Id).Bills;
            var oldTargets = promotion.Targets.Select(t => (t.Kind, t.TargetId)).ToList();
            if (usedBills > 0 && (Core(promotion.Terms) != Core(terms) || !oldTargets.ToHashSet().SetEquals(targets)))
            {
                throw new AppValidationException($"\"{promotion.Name}\" was already used on {Bills(usedBills)}, so what it gives, its first day, its conditions and what it covers stay as they were. "
                    + "Copy it to a new offer and switch this one off.");
            }

            var old = Describe(promotion, await TargetNamesAsync(db, oldTargets, cancellationToken));
            var oldName = promotion.Name;
            if (terms.MaxUses is not null && promotion.MaxUses is null)
            {
                promotion.CountUses(usedBills);
            }

            Guard.Domain(() =>
            {
                promotion.Rename(name, request.Notes);
                promotion.SetTerms(terms, targets);
            });
            foreach (var target in promotion.Targets.Where(t => !oldTargets.Contains((t.Kind, t.TargetId))))
            {
                db.PromotionTargets.Add(target); // its id is set here, so EF Core would take it for an existing row
            }

            var now = Describe(promotion, names);
            AuditTrail.Record(db, Now, actor.Session, AuditActions.PromotionChanged, nameof(Promotion), promotion.Id.ToString(),
                (oldName == name ? $"\"{name}\"" : $"\"{oldName}\" is now called \"{name}\"") + (old == now ? " saved." : $" changed from: {old}. To: {now}."));
        }

        await StockService.SaveAsync(db, cancellationToken);
        logger.LogInformation("{User} saved the offer {Offer}", actor.Session.Username, promotion.Name);
        return promotion.Id;
    }

    /// <summary>Switches an offer on or off at once, whatever its dates.</summary>
    public async Task SwitchAsync(Guid id, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PromotionsManage, cancellationToken);
        var promotion = await db.Promotions.SingleOrDefaultAsync(p => p.Id == id, cancellationToken) ?? throw new NotFoundException("The offer no longer exists.");
        if (promotion.IsActive == active)
        {
            return;
        }

        promotion.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.PromotionSwitched, nameof(Promotion), id.ToString(), $"\"{promotion.Name}\" switched {(active ? "on" : "off")}.");
        await StockService.SaveAsync(db, cancellationToken);
    }

    /// <summary>What can be chosen for an offer.</summary>
    public async Task<PromotionChoices> GetChoicesAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PromotionsView);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = await OrganizationAsync(db, cancellationToken);
        async Task<IReadOnlyList<PromotionTargetItem>> Named<T>(IQueryable<T> items, PromotionTargetKind kind)
            where T : NamedMasterEntity =>
            [.. (await items.AsNoTracking().Where(i => i.OrganizationId == organizationId && i.IsActive).OrderBy(i => i.Name).Select(i => new { i.Id, i.Name }).ToListAsync(cancellationToken))
                .Select(i => new PromotionTargetItem(kind, i.Id, i.Name))];
        var sizes = await (from s in db.Sizes.AsNoTracking()
                           join g in db.SizeGroups.AsNoTracking() on s.SizeGroupId equals g.Id
                           where g.OrganizationId == organizationId
                           orderby g.Name, s.SortOrder
                           select new { s.Id, s.Label, g.System }).ToListAsync(cancellationToken);
        return new PromotionChoices(await Named(db.Categories, PromotionTargetKind.Category), await Named(db.Brands, PromotionTargetKind.Brand),
            await Named(db.Collections, PromotionTargetKind.Collection), await Named(db.Colours, PromotionTargetKind.Colour),
            [.. sizes.Select(s => new PromotionTargetItem(PromotionTargetKind.Size, s.Id, SizeName(s.Label, s.System)))]);
    }

    /// <summary>Articles by number or name (at most 30), to choose for an offer or a collection.</summary>
    public async Task<IReadOnlyList<PromotionTargetItem>> FindArticlesAsync(string? text, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PromotionsView);
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        await using var db = dbFactory.CreateDbContext();
        var organizationId = await OrganizationAsync(db, cancellationToken);
        var rows = await ProductService.Matching(db, db.Products.AsNoTracking().Where(p => p.OrganizationId == organizationId && p.IsActive), text).Take(30)
            .Select(p => new { p.Id, p.ArticleNumber, p.Name }).ToListAsync(cancellationToken);
        return [.. rows.Select(r => new PromotionTargetItem(PromotionTargetKind.Article, r.Id, $"{r.ArticleNumber} {r.Name}"))];
    }

    // ------------------------------------------------------------------ coupons

    /// <summary>Adds one code the owner typed.</summary>
    public Task AddCouponAsync(Guid promotionId, string? code, int? maxUses, CancellationToken cancellationToken = default) =>
        AddCouponsAsync(promotionId, maxUses, (organizationId, _) =>
            [Guard.Domain(() => new Coupon(organizationId, promotionId, ExpenseService.Text(code) ?? throw new AppValidationException("Type the coupon code, for example EID20."), maxUses))],
            cancellationToken);

    /// <summary>Makes different codes that cannot be guessed, for example to print on cards that each work once.</summary>
    public Task<IReadOnlyList<string>> MakeCouponsAsync(Guid promotionId, int count, int? maxUses, CancellationToken cancellationToken = default)
    {
        if (count is < 1 or > MaxNewCoupons)
        {
            throw new AppValidationException($"Type how many codes to make (1 to {MaxNewCoupons}).");
        }

        return AddCouponsAsync(promotionId, maxUses, (organizationId, taken) =>
        {
            var made = new List<Coupon>(count);
            while (made.Count < count)
            {
                var coupon = new Coupon(organizationId, promotionId, RandomNumberGenerator.GetString(CodeCharacters, 8), maxUses);
                if (taken.Add(coupon.NormalizedCode))
                {
                    made.Add(coupon);
                }
            }

            return made;
        }, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> AddCouponsAsync(Guid promotionId, int? maxUses, Func<Guid, HashSet<string>, List<Coupon>> make, CancellationToken cancellationToken)
    {
        if (maxUses is <= 0)
        {
            throw new AppValidationException("Type on how many bills a code can be used (1 or more), or leave it empty for no limit.");
        }

        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PromotionsManage, cancellationToken);
        var organizationId = await OrganizationAsync(db, cancellationToken);
        var promotion = await db.Promotions.AsNoTracking().SingleOrDefaultAsync(p => p.Id == promotionId && p.OrganizationId == organizationId, cancellationToken)
            ?? throw new NotFoundException("The offer no longer exists.");
        if (promotion.Type != PromotionType.Coupon)
        {
            throw new AppValidationException($"\"{promotion.Name}\" needs no code. Make an offer of the kind \"{PromotionText.Name(PromotionType.Coupon)}\".");
        }

        var taken = (await db.Coupons.IgnoreQueryFilters().Where(c => c.OrganizationId == organizationId).Select(c => c.NormalizedCode).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var before = taken.ToHashSet(StringComparer.Ordinal);
        var coupons = make(organizationId, taken);
        if (coupons.Find(c => before.Contains(c.NormalizedCode)) is { } same)
        {
            throw new AppValidationException($"The code {same.Code} already exists. Choose another one.");
        }

        db.Coupons.AddRange(coupons);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CouponAdded, nameof(Promotion), promotionId.ToString(),
            (coupons.Count == 1 ? $"Coupon {coupons[0].Code} added to" : $"{coupons.Count} coupons made for") + $" \"{promotion.Name}\""
            + (maxUses is { } most ? $", each for {Bills(most)}." : ", without a limit."));
        await StockService.SaveAsync(db, cancellationToken);
        return [.. coupons.Select(c => c.Code)];
    }

    public async Task SwitchCouponAsync(Guid couponId, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PromotionsManage, cancellationToken);
        var coupon = await db.Coupons.SingleOrDefaultAsync(c => c.Id == couponId, cancellationToken) ?? throw new NotFoundException("The coupon no longer exists.");
        if (coupon.IsActive == active)
        {
            return;
        }

        coupon.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CouponSwitched, nameof(Promotion), coupon.PromotionId.ToString(), $"Coupon {coupon.Code} switched {(active ? "on" : "off")}.");
        await StockService.SaveAsync(db, cancellationToken);
    }

    // ------------------------------------------------------------------ collections

    public async Task<IReadOnlyList<CollectionItem>> GetCollectionsAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PromotionsView);
        await using var db = dbFactory.CreateDbContext();
        var organizationId = await OrganizationAsync(db, cancellationToken);
        var collections = await db.Collections.AsNoTracking().Where(c => c.OrganizationId == organizationId).ToListAsync(cancellationToken);
        var articles = (await MembersAsync(db, cancellationToken)).Distinct().CountBy(m => m.CollectionId).ToDictionary();
        var today = Today;
        var offers = (await (from t in db.PromotionTargets.AsNoTracking()
                             join p in db.Promotions.AsNoTracking() on t.PromotionId equals p.Id
                             where t.Kind == PromotionTargetKind.Collection && p.IsActive && p.StartsOn <= today && p.EndsOn >= today
                             orderby p.Priority, p.Name
                             select new { t.TargetId, p.Name }).ToListAsync(cancellationToken)).ToLookup(o => o.TargetId, o => o.Name);
        return [.. collections.OrderByDescending(c => c.IsActive).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new CollectionItem(c.Id, c.Name, c.IsActive, articles.GetValueOrDefault(c.Id), offers[c.Id].Any() ? string.Join(", ", offers[c.Id]) : null))];
    }

    public async Task<Guid> SaveCollectionAsync(Guid? id, string? name, bool active, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PromotionsManage, cancellationToken);
        var organizationId = await OrganizationAsync(db, cancellationToken);
        var typed = ExpenseService.Text(name) ?? throw new AppValidationException("Type the name of the collection, for example Wedding Season.");
        var key = Check.NormalizeKey(typed);
        if (await db.Collections.AnyAsync(c => c.OrganizationId == organizationId && c.NormalizedName == key && c.Id != id, cancellationToken))
        {
            throw new AppValidationException($"There is already a collection called {typed}.");
        }

        Collection collection;
        string what;
        if (id is { } existing)
        {
            collection = await db.Collections.SingleOrDefaultAsync(c => c.Id == existing && c.OrganizationId == organizationId, cancellationToken)
                ?? throw new NotFoundException("The collection no longer exists.");
            what = (collection.Name == typed ? $"Collection {typed}" : $"Collection {collection.Name} is now called {typed}")
                + (collection.IsActive == active ? string.Empty : active ? ", switched on" : ", switched off");
            Guard.Domain(() => collection.Rename(typed));
        }
        else
        {
            collection = Guard.Domain(() => new Collection(organizationId, typed));
            what = $"New collection {typed}";
            db.Collections.Add(collection);
        }

        collection.SetActive(active);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CollectionChanged, nameof(Collection), collection.Id.ToString(), what + ".");
        await StockService.SaveAsync(db, cancellationToken);
        return collection.Id;
    }

    public async Task<IReadOnlyList<CollectionArticleItem>> GetCollectionArticlesAsync(Guid collectionId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PromotionsView);
        await using var db = dbFactory.CreateDbContext();
        var added = await db.CollectionArticles.AsNoTracking().Where(a => a.CollectionId == collectionId).Select(a => a.ProductId).ToListAsync(cancellationToken);
        var rows = await db.Products.AsNoTracking().Where(p => p.CollectionId == collectionId || added.Contains(p.Id)).Select(p => new
        {
            p.Id,
            p.ArticleNumber,
            p.Name,
            p.DefaultSalePrice,
            p.CollectionId,
            Category = db.Categories.Where(c => c.Id == p.CategoryId).Select(c => c.Name).FirstOrDefault(),
        }).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.ArticleNumber.Length).ThenBy(r => r.ArticleNumber, StringComparer.Ordinal)
            .Select(r => new CollectionArticleItem(r.Id, r.ArticleNumber, r.Name, r.Category, r.DefaultSalePrice, r.CollectionId == collectionId))];
    }

    /// <summary>Puts articles into a collection by their numbers ("1056, 1057 2001"). Returns how many were new.</summary>
    public async Task<int> AddArticlesAsync(Guid collectionId, string? articleNumbers, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PromotionsManage, cancellationToken);
        var organizationId = await OrganizationAsync(db, cancellationToken);
        var collection = await db.Collections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == collectionId && c.OrganizationId == organizationId, cancellationToken)
            ?? throw new NotFoundException("The collection no longer exists.");
        var typed = (articleNumbers ?? string.Empty).Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => (Text: t, Key: ArticleNumber.Normalize(t))).Where(t => t.Key.Length > 0).DistinctBy(t => t.Key).ToList();
        if (typed.Count == 0)
        {
            throw new AppValidationException("Type the article numbers, for example 1056, 1057.");
        }

        if (typed.Count > MaxTargets)
        {
            throw new AppValidationException($"Add at most {MaxTargets:N0} articles at once.");
        }

        var keys = typed.Select(t => t.Key).ToList();
        var found = await db.Products.AsNoTracking().Where(p => p.OrganizationId == organizationId && keys.Contains(p.NormalizedArticleNumber))
            .Select(p => new { p.Id, p.NormalizedArticleNumber, p.ArticleNumber, p.CollectionId }).ToListAsync(cancellationToken);
        var unknown = typed.Where(t => found.TrueForAll(f => f.NormalizedArticleNumber != t.Key)).Select(t => t.Text).ToList();
        if (unknown.Count > 0)
        {
            throw new AppValidationException($"There is no article {string.Join(", ", unknown.Take(10))}{(unknown.Count > 10 ? "…" : string.Empty)}. Nothing was added.");
        }

        var inside = (await db.CollectionArticles.Where(a => a.CollectionId == collectionId).Select(a => a.ProductId).ToListAsync(cancellationToken)).ToHashSet();
        var add = found.Where(f => f.CollectionId != collectionId && inside.Add(f.Id)).ToList();
        if (add.Count == 0)
        {
            return 0;
        }

        db.CollectionArticles.AddRange(add.Select(f => new CollectionArticle(collectionId, f.Id)));
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CollectionChanged, nameof(Collection), collectionId.ToString(),
            $"Put into {collection.Name}: {string.Join(", ", add.Select(f => f.ArticleNumber))}.");
        await StockService.SaveAsync(db, cancellationToken);
        return add.Count;
    }

    public async Task RemoveArticleAsync(Guid collectionId, Guid productId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PromotionsManage, cancellationToken);
        var collection = await db.Collections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == collectionId, cancellationToken)
            ?? throw new NotFoundException("The collection no longer exists.");
        var article = await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == productId).Select(p => new { p.ArticleNumber, p.CollectionId }).SingleOrDefaultAsync(cancellationToken);
        var row = await db.CollectionArticles.SingleOrDefaultAsync(a => a.CollectionId == collectionId && a.ProductId == productId, cancellationToken);
        if (row is null)
        {
            throw new AppValidationException(article?.CollectionId == collectionId
                ? $"{collection.Name} is chosen in the details of article {article.ArticleNumber}. Change it there (Products page)."
                : "The article is no longer in this collection.");
        }

        db.CollectionArticles.Remove(row);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.CollectionChanged, nameof(Collection), collectionId.ToString(), $"Taken out of {collection.Name}: {article?.ArticleNumber}.");
        await StockService.SaveAsync(db, cancellationToken);
    }

    // ------------------------------------------------------------------ helpers

    internal static PromotionState StateOf(Promotion promotion, DateOnly today) =>
        !promotion.IsActive ? PromotionState.Off
        : promotion.EndsOn < today ? PromotionState.Ended
        : promotion.MaxUses is { } most && promotion.TimesUsed >= most ? PromotionState.UsedUp
        : promotion.StartsOn > today ? PromotionState.Planned
        : PromotionState.Running;

    internal static string Bills(int count) => count == 1 ? "1 bill" : $"{count:N0} bills";

    internal static string SizeName(string label, SizeSystem system) =>
        system is SizeSystem.EU or SizeSystem.FreeSize || label.Contains(SizeLabels.SystemName(system), StringComparison.OrdinalIgnoreCase) ? label : $"{label} ({SizeLabels.SystemName(system)})";

    /// <summary>The articles of each collection: chosen in the article's details or on the Promotions page.</summary>
    internal static async Task<List<(Guid CollectionId, Guid ProductId)>> MembersAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var own = await db.Products.AsNoTracking().Where(p => p.CollectionId != null).Select(p => new { CollectionId = p.CollectionId!.Value, p.Id }).ToListAsync(cancellationToken);
        var added = await (from a in db.CollectionArticles.AsNoTracking() join p in db.Products.AsNoTracking() on a.ProductId equals p.Id select new { a.CollectionId, p.Id })
            .ToListAsync(cancellationToken);
        return [.. own.Concat(added).Select(m => (m.CollectionId, m.Id)).Distinct()];
    }

    /// <summary>The terms that stay as they are once an offer was used.</summary>
    private static PromotionTerms Core(PromotionTerms terms) => terms with
    {
        EndsOn = terms.StartsOn,
        MaxUses = null,
        MaxUsesPerCustomer = null,
        Priority = 1,
        Combines = false,
        WithMembership = false,
        BelowMinimumApproved = false,
    };

    private static string Describe(Promotion promotion, IReadOnlyDictionary<(PromotionTargetKind, Guid), string> names)
    {
        var terms = promotion.Terms;
        return string.Join("; ", new[]
        {
            PromotionText.Name(terms.Type) + ", " + PromotionText.Gives(terms),
            $"{Ledger.Day(terms.StartsOn)} to {Ledger.Day(terms.EndsOn)}",
            Covers(promotion.Targets.Select(t => (t.Kind, t.TargetId)), names),
            PromotionText.Needs(terms),
            $"priority {terms.Priority}",
            terms.Combines ? "combines with other offers" : null,
            terms.WithMembership ? "with the membership discount" : null,
            terms.BelowMinimumApproved ? "may sell below the lowest price" : null,
        }.Where(t => !string.IsNullOrEmpty(t)));
    }

    /// <summary>"Categories: Sandals, Heels · Colours: Black"; "Every article" without targets.</summary>
    internal static string Covers(IEnumerable<(PromotionTargetKind Kind, Guid Id)> targets, IReadOnlyDictionary<(PromotionTargetKind, Guid), string> names)
    {
        var kinds = targets.GroupBy(t => t.Kind).OrderBy(g => g.Key).Select(g =>
        {
            var all = g.Select(t => names.GetValueOrDefault(t, "deleted")).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            return $"{PromotionText.Name(g.Key, all.Count > 1)}: {string.Join(", ", all.Take(6))}{(all.Count > 6 ? $" and {all.Count - 6} more" : string.Empty)}";
        }).ToList();
        return kinds.Count == 0 ? "Every article" : string.Join(" · ", kinds);
    }

    internal static async Task<Dictionary<(PromotionTargetKind, Guid), string>> TargetNamesAsync(IAppDbContext db, IReadOnlyCollection<(PromotionTargetKind Kind, Guid Id)> targets,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<(PromotionTargetKind, Guid), string>();
        foreach (var group in targets.Distinct().GroupBy(t => t.Kind))
        {
            var ids = group.Select(t => t.Id).ToList();
            async Task Named<T>(IQueryable<T> items)
                where T : NamedMasterEntity
            {
                foreach (var item in await items.IgnoreQueryFilters().AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.Name }).ToListAsync(cancellationToken))
                {
                    result[(group.Key, item.Id)] = item.Name;
                }
            }

            switch (group.Key)
            {
                case PromotionTargetKind.Article:
                    foreach (var p in await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.ArticleNumber, p.Name }).ToListAsync(cancellationToken))
                    {
                        result[(group.Key, p.Id)] = $"{p.ArticleNumber} {p.Name}";
                    }

                    break;
                case PromotionTargetKind.Category:
                    await Named(db.Categories);
                    break;
                case PromotionTargetKind.Brand:
                    await Named(db.Brands);
                    break;
                case PromotionTargetKind.Collection:
                    await Named(db.Collections);
                    break;
                case PromotionTargetKind.Colour:
                    await Named(db.Colours);
                    break;
                default:
                    var sizes = await (from s in db.Sizes.IgnoreQueryFilters().AsNoTracking()
                                       join g in db.SizeGroups.IgnoreQueryFilters().AsNoTracking() on s.SizeGroupId equals g.Id
                                       where ids.Contains(s.Id)
                                       select new { s.Id, s.Label, g.System }).ToListAsync(cancellationToken);
                    foreach (var s in sizes)
                    {
                        result[(group.Key, s.Id)] = SizeName(s.Label, s.System);
                    }

                    break;
            }
        }

        return result;
    }

    /// <summary>On how many bills each offer was used, and what it took off in all.</summary>
    private static async Task<Dictionary<Guid, (int Bills, decimal Discount)>> UsedAsync(IAppDbContext db, Guid? promotionId, CancellationToken cancellationToken)
    {
        var rows = await db.SalePromotions.AsNoTracking().Where(p => p.PromotionId != null && (promotionId == null || p.PromotionId == promotionId))
            .Select(p => new { Id = p.PromotionId!.Value, p.SaleId, p.Amount }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => (g.Select(r => r.SaleId).Distinct().Count(), g.Sum(r => r.Amount)));
    }

    /// <summary>The articles an offer covers now, and those whose price with the offer is below their lowest price.</summary>
    private static async Task<PromotionCoverage> CoverageAsync(IAppDbContext db, Guid organizationId, PromotionRule rule, CancellationToken cancellationToken)
    {
        var products = await db.Products.AsNoTracking().Where(p => p.OrganizationId == organizationId && p.IsActive)
            .Select(p => new { p.Id, p.ArticleNumber, p.Name, p.CategoryId, p.BrandId, p.MinimumSalePrice, p.WholesalePrice }).ToListAsync(cancellationToken);
        var collections = (await MembersAsync(db, cancellationToken)).ToLookup(m => m.ProductId, m => m.CollectionId);
        var variants = (await db.ProductVariants.AsNoTracking().Where(v => v.IsActive).Select(v => new { v.ProductId, v.ColourId, v.SizeId, v.SalePrice }).ToListAsync(cancellationToken))
            .ToLookup(v => v.ProductId);
        var covered = 0;
        var below = new List<BelowMinimumArticle>();
        foreach (var product in products)
        {
            IReadOnlyCollection<Guid> inside = [.. collections[product.Id]];
            var prices = variants[product.Id]
                .Where(v => rule.Covers(new PromotionItem(product.Id, product.CategoryId, product.BrandId, inside, v.ColourId, v.SizeId, 1, v.SalePrice)))
                .Select(v => rule.Terms.Prices == PromotionPrices.Wholesale ? product.WholesalePrice ?? v.SalePrice : v.SalePrice).ToList();
            if (prices.Count == 0)
            {
                continue;
            }

            covered++;
            if (product.MinimumSalePrice is { } minimum && OfferPrice(rule.Terms, prices.Min()) is { } price && price < minimum)
            {
                below.Add(new BelowMinimumArticle(product.ArticleNumber, product.Name, price, minimum));
            }
        }

        return new PromotionCoverage(covered, [.. below.OrderBy(b => b.ArticleNumber.Length).ThenBy(b => b.ArticleNumber, StringComparer.Ordinal)]);
    }

    /// <summary>The price of one piece with the offer when the other pieces cost the same; null when it depends on the rest of the bill.</summary>
    private static decimal? OfferPrice(PromotionTerms terms, decimal price) => PromotionRules.MethodOf(terms.Type) switch
    {
        PromotionMethod.CheaperPieces => Money.Round(price * (1 - (terms.GetQuantity * terms.Value / (100m * (terms.BuyQuantity + terms.GetQuantity))))),
        _ when terms.DiscountType == DiscountType.Percentage => Money.Round(price * (1 - (terms.Value / 100m))),
        PromotionMethod.EachPiece => Math.Max(price - terms.Value, 0m),
        _ => null,
    };

    private static async Task<Guid> OrganizationAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
}

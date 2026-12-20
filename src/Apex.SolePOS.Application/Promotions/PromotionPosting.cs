using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Promotions;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Promotions;

/// <summary>Reads the offers for a bill and counts their use inside the transaction of the sale.</summary>
internal static class PromotionPosting
{
    private const string Busy = "An offer on this bill was used on another computer at the same moment. Nothing was saved: complete the sale again.";

    /// <summary>The offers running on <paramref name="today"/>. Those that need a code are left out unless it is <paramref name="couponPromotionId"/>.</summary>
    public static async Task<List<PromotionRule>> RulesAsync(IAppDbContext db, Guid organizationId, DateOnly today, Guid? couponPromotionId, CancellationToken cancellationToken) =>
        [.. (await db.Promotions.AsNoTracking().Include(p => p.Targets)
                .Where(p => p.OrganizationId == organizationId && p.IsActive && p.StartsOn <= today && p.EndsOn >= today
                    && (p.Type != PromotionType.Coupon || p.Id == couponPromotionId))
                .OrderBy(p => p.Priority).ThenBy(p => p.Name).ToListAsync(cancellationToken))
            .Where(p => p.MaxUses is not { } most || p.TimesUsed < most).Select(p => p.ToRule())];

    /// <summary>How often each customer used the offers that have a limit for each customer.</summary>
    public static async Task<Dictionary<Guid, IReadOnlyDictionary<Guid, int>>> UsesAsync(IAppDbContext db, IReadOnlyCollection<Guid> customerIds, CancellationToken cancellationToken)
    {
        var limited = await db.Promotions.AsNoTracking().Where(p => p.MaxUsesPerCustomer != null && p.IsActive).Select(p => p.Id).ToListAsync(cancellationToken);
        if (limited.Count == 0 || customerIds.Count == 0)
        {
            return [];
        }

        var rows = await (from o in db.SalePromotions.AsNoTracking()
                          join s in db.Sales.AsNoTracking() on o.SaleId equals s.Id
                          where s.Status == DocumentStatus.Posted && s.CustomerId != null && customerIds.Contains(s.CustomerId.Value)
                              && o.PromotionId != null && limited.Contains(o.PromotionId.Value)
                          select new { CustomerId = s.CustomerId!.Value, PromotionId = o.PromotionId!.Value, s.Id }).Distinct().ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.CustomerId).ToDictionary(g => g.Key,
            g => (IReadOnlyDictionary<Guid, int>)g.GroupBy(r => r.PromotionId).ToDictionary(p => p.Key, p => p.Count()));
    }

    /// <summary>The coupon of a code, with its offer; throws the reason when it cannot be used today.</summary>
    public static async Task<(Coupon Coupon, Promotion Promotion)> CouponAsync(IAppDbContext db, Guid organizationId, string code, DateOnly today, CancellationToken cancellationToken)
    {
        var key = Coupon.Normalize(code);
        var shown = code.Trim().ToUpperInvariant();
        if (key.Length == 0)
        {
            throw new AppValidationException("Type the coupon code.");
        }

        var coupon = await db.Coupons.AsNoTracking().SingleOrDefaultAsync(c => c.OrganizationId == organizationId && c.NormalizedCode == key, cancellationToken)
            ?? throw new AppValidationException($"There is no coupon with the code {shown}.");
        var promotion = await db.Promotions.AsNoTracking().SingleAsync(p => p.Id == coupon.PromotionId, cancellationToken);
        var reason = !coupon.IsActive || !promotion.IsActive ? "is no longer valid"
            : today < promotion.StartsOn ? $"can be used from {promotion.StartsOn:dd MMM yyyy}"
            : today > promotion.EndsOn ? $"ended on {promotion.EndsOn:dd MMM yyyy}"
            : coupon.MaxUses is { } most && coupon.TimesUsed >= most ? "was already used"
            : promotion.MaxUses is { } all && promotion.TimesUsed >= all ? "was already used on all the bills it was meant for"
            : null;
        return reason is null ? (coupon, promotion) : throw new AppValidationException($"The coupon {coupon.Code} {reason}.");
    }

    /// <summary>What the offers need to know about each size and colour (the quantity and price are filled in by the bill).</summary>
    public static async Task<Dictionary<Guid, PromotionItem>> ItemsAsync(IAppDbContext db, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var rows = await (from v in db.ProductVariants.IgnoreQueryFilters().AsNoTracking()
                          join p in db.Products.IgnoreQueryFilters().AsNoTracking() on v.ProductId equals p.Id
                          where variantIds.Contains(v.Id)
                          select new { v.Id, v.ProductId, v.ColourId, v.SizeId, p.CategoryId, p.BrandId }).ToListAsync(cancellationToken);
        var collections = await CollectionsAsync(db, [.. rows.Select(r => r.ProductId).Distinct()], cancellationToken);
        return rows.ToDictionary(r => r.Id,
            r => new PromotionItem(r.ProductId, r.CategoryId, r.BrandId, collections.GetValueOrDefault(r.ProductId) ?? [], r.ColourId, r.SizeId, 0, 0m));
    }

    /// <summary>The collections of each article: the one in its details and those it was put into on the Promotions page.</summary>
    public static async Task<Dictionary<Guid, IReadOnlyCollection<Guid>>> CollectionsAsync(IAppDbContext db, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        var own = await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => productIds.Contains(p.Id) && p.CollectionId != null)
            .Select(p => new { ProductId = p.Id, CollectionId = p.CollectionId!.Value }).ToListAsync(cancellationToken);
        var added = await db.CollectionArticles.AsNoTracking().Where(a => productIds.Contains(a.ProductId)).Select(a => new { a.ProductId, a.CollectionId }).ToListAsync(cancellationToken);
        return own.Concat(added).GroupBy(r => r.ProductId).ToDictionary(g => g.Key, g => (IReadOnlyCollection<Guid>)[.. g.Select(r => r.CollectionId).Distinct()]);
    }

    /// <summary>
    /// Counts the offers of a sale that have a limit, on the offers read again inside the transaction (their version token
    /// refuses a second sale that takes the last use at the same moment).
    /// </summary>
    public static async Task UseAsync(IAppDbContext db, Domain.Sales.Sale sale, CancellationToken cancellationToken)
    {
        var used = sale.Promotions.Where(p => p.PromotionId is not null).Select(p => p.PromotionId!.Value).Distinct().ToList();
        if (used.Count == 0)
        {
            return;
        }

        var promotions = await db.Promotions.Where(p => used.Contains(p.Id)).ToListAsync(cancellationToken);
        foreach (var promotion in promotions)
        {
            if (!promotion.IsActive)
            {
                throw new BillChangedException($"The offer \"{promotion.Name}\" was just switched off. Check the new total and complete the sale again.");
            }

            if (promotion.MaxUses is not null)
            {
                Guard.Domain(promotion.Use);
            }

            if (promotion.MaxUsesPerCustomer is { } most && sale.CustomerId is { } customer
                && (await UsesAsync(db, [customer], cancellationToken)).GetValueOrDefault(customer)?.GetValueOrDefault(promotion.Id) >= most)
            {
                throw new BillChangedException($"This customer has already used the offer \"{promotion.Name}\". Check the new total and complete the sale again.");
            }
        }

        var couponIds = sale.Promotions.Where(p => p.CouponId is not null).Select(p => p.CouponId!.Value).Distinct().ToList();
        foreach (var coupon in await db.Coupons.Where(c => couponIds.Contains(c.Id) && c.MaxUses != null).ToListAsync(cancellationToken))
        {
            Guard.Domain(coupon.Use);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new BillChangedException(Busy, ex);
        }
    }
}

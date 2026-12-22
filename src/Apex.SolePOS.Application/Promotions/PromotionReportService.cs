using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Promotions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Promotions;

public enum PromotionReportKind
{
    /// <summary>What each offer sold, cost and kept after returns.</summary>
    Effectiveness = 0,

    /// <summary>Every bill with an offer.</summary>
    Bills = 1,
    Articles = 2,
    Coupons = 3,
    Collections = 4,
}

public sealed record PromotionReportInfo(PromotionReportKind Kind, string Name, string Description)
{
    public override string ToString() => Name;
}

/// <summary>The operations of <see cref="PromotionReportService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IPromotionReportService
{
    Task<ReportTable> RunAsync(PromotionReportKind kind, DateOnly from, DateOnly to, Guid? promotionId = null, CancellationToken cancellationToken = default);
    Task ExportAsync(PromotionReportKind kind, DateOnly from, DateOnly to, Guid? promotionId, Stream destination, CancellationToken cancellationToken = default);
}

/// <summary>
/// The history and the effectiveness of offers, from the rows saved with each sale: later changes of an offer never change
/// them. When an offer covered only some pieces of an item, the item's sales, returns and cost count for it in that proportion.
/// </summary>
public sealed class PromotionReportService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    IReportExporter exporter,
    ILogger<PromotionReportService> logger) : IPromotionReportService
{
    public const int MaxRows = 5_000;

    public static IReadOnlyList<PromotionReportInfo> Catalog { get; } =
    [
        new(PromotionReportKind.Effectiveness, "How well offers worked", "What each offer sold and cost, what came back, and how its bills compare with bills without an offer."),
        new(PromotionReportKind.Bills, "Bills with offers", "Every bill an offer was used on."),
        new(PromotionReportKind.Articles, "Articles sold with offers", "Which articles each offer sold, at what price, and how many came back."),
        new(PromotionReportKind.Coupons, "Coupon codes", "Each code, how often it was used and what it took off."),
        new(PromotionReportKind.Collections, "Collections", "What the articles of each collection sold, with and without offers, and what is left in stock."),
    ];

    public async Task<ReportTable> RunAsync(PromotionReportKind kind, DateOnly from, DateOnly to, Guid? promotionId = null, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.PromotionsView);
        if (to < from)
        {
            throw new AppValidationException("The end date must be on or after the start date.");
        }

        await using var db = dbFactory.CreateDbContext();
        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        return kind switch
        {
            PromotionReportKind.Effectiveness => await EffectivenessAsync(db, organizationId, from, to, promotionId,
                session.HasPermission(Permissions.AccountsViewProfit) || session.HasPermission(Permissions.DashboardGrossProfit), cancellationToken),
            PromotionReportKind.Bills => await BillsAsync(db, from, to, promotionId, cancellationToken),
            PromotionReportKind.Articles => await ArticlesAsync(db, from, to, promotionId, cancellationToken),
            PromotionReportKind.Coupons => await CouponsAsync(db, organizationId, from, to, promotionId, cancellationToken),
            PromotionReportKind.Collections => await CollectionsAsync(db, organizationId, from, to, cancellationToken),
            _ => throw new AppValidationException("Choose a report."),
        };
    }

    public async Task ExportAsync(PromotionReportKind kind, DateOnly from, DateOnly to, Guid? promotionId, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        userContext.Demand(Permissions.DataExport);
        var report = await RunAsync(kind, from, to, promotionId, cancellationToken);
        exporter.Write(report, destination);
        logger.LogInformation("{User} exported the {Report} report ({Rows} rows)", userContext.CurrentUser?.Username, report.Title, report.Rows.Count);
    }

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(timeProvider.GetUtcNow().UtcDateTime));

    private static string Period(DateOnly from, DateOnly to) => from == to ? Ledger.Day(from) : $"{Ledger.Day(from)} to {Ledger.Day(to)}";

    /// <summary>What one offer did on one item of a sale, with the part of the item it covered.</summary>
    private sealed record Use(Guid PromotionId, string Name, Guid? CouponId, Guid SaleId, Guid ProductVariantId, int Pieces, decimal Amount, decimal FullPrice, decimal Sold,
        decimal Tax, decimal Cost, decimal ReturnedPieces, decimal Returned, decimal ReturnedTax, decimal ReturnedCost);

    private static async Task<List<Use>> UsesAsync(IAppDbContext db, DateOnly from, DateOnly to, Guid? promotionId, CancellationToken cancellationToken)
    {
        var rows = await (from o in db.SalePromotions.AsNoTracking()
                          join s in db.Sales.AsNoTracking() on o.SaleId equals s.Id
                          join l in db.SaleLines.AsNoTracking() on o.SaleLineId equals l.Id
                          where s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to && o.PromotionId != null
                              && (promotionId == null || o.PromotionId == promotionId)
                          select new
                          {
                              PromotionId = o.PromotionId!.Value,
                              o.Name,
                              o.CouponId,
                              o.SaleId,
                              o.SaleLineId,
                              o.Pieces,
                              o.Amount,
                              l.ProductVariantId,
                              l.Quantity,
                              l.UnitPrice,
                              l.NetAmount,
                              l.TaxAmount,
                              l.UnitCost,
                          }).ToListAsync(cancellationToken);
        var back = (await (from r in db.SaleReturnLines.AsNoTracking()
                           join d in db.SaleReturns.AsNoTracking() on r.SaleReturnId equals d.Id
                           join s in db.Sales.AsNoTracking() on d.OriginalSaleId equals s.Id
                           where d.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to && s.PromotionDiscount > 0
                           select new { SaleLineId = r.OriginalSaleLineId, r.Quantity, r.RefundAmount, r.TaxAmount }).ToListAsync(cancellationToken)).ToLookup(r => r.SaleLineId);
        return [.. rows.Select(r =>
        {
            var share = (decimal)r.Pieces / r.Quantity;
            var returned = back[r.SaleLineId].Sum(b => b.Quantity);
            return new Use(r.PromotionId, r.Name, r.CouponId, r.SaleId, r.ProductVariantId, r.Pieces, r.Amount, Money.Round(r.Pieces * r.UnitPrice), Money.Round(r.NetAmount * share),
                Money.Round(r.TaxAmount * share), Money.Round(r.Pieces * r.UnitCost), returned * share, Money.Round(back[r.SaleLineId].Sum(b => b.RefundAmount) * share),
                Money.Round(back[r.SaleLineId].Sum(b => b.TaxAmount) * share), Money.Round(returned * share * r.UnitCost));
        })];
    }

    private async Task<ReportTable> EffectivenessAsync(IAppDbContext db, Guid organizationId, DateOnly from, DateOnly to, Guid? promotionId, bool profit, CancellationToken cancellationToken)
    {
        var uses = (await UsesAsync(db, from, to, promotionId, cancellationToken)).ToLookup(u => u.PromotionId);
        var offers = await db.Promotions.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.OrganizationId == organizationId && (promotionId == null || p.Id == promotionId) && p.StartsOn <= to && p.EndsOn >= @from).ToListAsync(cancellationToken);
        var bills = await db.Sales.AsNoTracking().Where(s => s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to)
            .Select(s => new { s.Id, s.GrandTotal, s.PromotionDiscount }).ToListAsync(cancellationToken);
        var totals = bills.ToDictionary(b => b.Id, b => b.GrandTotal);
        var plain = bills.Where(b => b.PromotionDiscount == 0).ToList();
        var rows = offers.Select(p =>
        {
            var own = uses[p.Id].ToList();
            var sales = own.Select(u => u.SaleId).Distinct().ToList();
            return new
            {
                Offer = p,
                Bills = sales.Count,
                Pieces = own.Sum(u => u.Pieces),
                Discount = own.Sum(u => u.Amount),
                Sold = own.Sum(u => u.Sold),
                Returned = own.Sum(u => u.Returned),
                Kept = own.Sum(u => u.Sold - u.Returned),
                Profit = own.Sum(u => u.Sold - u.Tax - u.Cost - (u.Returned - u.ReturnedTax - u.ReturnedCost)),
                Average = sales.Count == 0 ? (decimal?)null : Money.Round(sales.Sum(s => totals.GetValueOrDefault(s)) / sales.Count),
            };
        }).OrderByDescending(r => r.Kept).ThenBy(r => r.Offer.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var used = uses.SelectMany(g => g).Select(u => u.SaleId).Distinct().Count();
        List<ReportColumn> columns =
        [
            new("Offer"), new("Gives"), new("Now"), new("Bills", ReportColumnKind.Number),
            new("Pieces", ReportColumnKind.Number), new("Discount", ReportColumnKind.Money), new("Sold for", ReportColumnKind.Money), new("Came back", ReportColumnKind.Money),
            new("Sales kept", ReportColumnKind.Money),
        ];
        if (profit)
        {
            columns.Add(new ReportColumn("Gross profit", ReportColumnKind.Money));
        }

        columns.AddRange([new("Average bill", ReportColumnKind.Money), new("First day", ReportColumnKind.Date), new("Last day", ReportColumnKind.Date), new("Kind")]);
        return new ReportTable("How well offers worked", Period(from, to), columns,
            [
                .. rows.Select(r =>
                {
                    List<object?> row =
                    [
                        r.Offer.Name, PromotionText.Gives(r.Offer.Terms), StateName(PromotionService.StateOf(r.Offer, Today)),
                        r.Bills, r.Pieces, r.Discount, r.Sold, r.Returned, r.Kept,
                    ];
                    if (profit)
                    {
                        row.Add(r.Profit);
                    }

                    row.AddRange([r.Average, r.Offer.StartsOn, r.Offer.EndsOn, PromotionText.Name(r.Offer.Type)]);
                    return row.ToArray();
                }),
            ],
            [
                .. new object?[] { "Total", null, null, used, null, rows.Sum(r => r.Discount), null, null, null },
                .. profit ? new object?[] { null } : [], null, null, null, null,
            ],
            (plain.Count == 0 ? "Every bill in these days had an offer. "
                : $"{PromotionService.Bills(plain.Count)} in these days had no offer; on average {Ledger.Rs(Money.Round(plain.Average(b => b.GrandTotal)))} each. ")
            + "A bill with two offers is counted at each of them, and once in the total.");
    }

    internal static string StateName(PromotionState state) => state switch
    {
        PromotionState.Running => "Running",
        PromotionState.Planned => "Planned",
        PromotionState.Ended => "Ended",
        PromotionState.UsedUp => "Used up",
        _ => "Switched off",
    };

    private async Task<ReportTable> BillsAsync(IAppDbContext db, DateOnly from, DateOnly to, Guid? promotionId, CancellationToken cancellationToken)
    {
        var uses = await UsesAsync(db, from, to, promotionId, cancellationToken);
        var saleIds = uses.Select(u => u.SaleId).ToHashSet();
        var sales = (await db.Sales.AsNoTracking().Where(s => s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to && s.PromotionDiscount > 0).Select(s => new
        {
            s.Id,
            s.Number,
            s.PostedAtUtc,
            s.GrandTotal,
            Customer = db.Customers.IgnoreQueryFilters().Where(c => c.Id == s.CustomerId).Select(c => c.Name).FirstOrDefault(),
            Cashier = db.Users.Where(u => u.Id == s.CashierUserId).Select(u => u.DisplayName).FirstOrDefault(),
        }).ToListAsync(cancellationToken)).Where(s => saleIds.Contains(s.Id)).ToDictionary(s => s.Id);
        var coupons = await CouponCodesAsync(db, uses, cancellationToken);
        var rows = uses.GroupBy(u => (u.SaleId, u.PromotionId)).Select(g => new
        {
            Sale = sales[g.Key.SaleId],
            g.First().Name,
            Coupon = g.First().CouponId is { } id ? coupons.GetValueOrDefault(id) : null,
            Pieces = g.Sum(u => u.Pieces),
            Discount = g.Sum(u => u.Amount),
            Sold = g.Sum(u => u.Sold),
            Returned = g.Sum(u => u.Returned),
        }).OrderByDescending(r => r.Sale.PostedAtUtc).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new ReportTable("Bills with offers", Period(from, to),
            [
                new("When", ReportColumnKind.DateTime), new("Receipt"), new("Offer"), new("Coupon"), new("Customer"), new("Cashier"), new("Pieces", ReportColumnKind.Number),
                new("Discount", ReportColumnKind.Money), new("Sold for", ReportColumnKind.Money), new("Came back", ReportColumnKind.Money), new("Bill total", ReportColumnKind.Money),
            ],
            [
                .. rows.Take(MaxRows).Select(r => new object?[]
                {
                    displayTimeZone.ToLocal(r.Sale.PostedAtUtc!.Value), r.Sale.Number, r.Name, r.Coupon, r.Sale.Customer ?? "Walk-in customer", r.Sale.Cashier, r.Pieces, r.Discount, r.Sold,
                    r.Returned, r.Sale.GrandTotal,
                }),
            ],
            ["Total", PromotionService.Bills(saleIds.Count), null, null, null, null, null, rows.Sum(r => r.Discount), null, null, null],
            rows.Count > MaxRows ? $"Only the latest {MaxRows:N0} rows are shown. Choose a shorter period." : null);
    }

    private static async Task<ReportTable> ArticlesAsync(IAppDbContext db, DateOnly from, DateOnly to, Guid? promotionId, CancellationToken cancellationToken)
    {
        var uses = await UsesAsync(db, from, to, promotionId, cancellationToken);
        var variants = await InventoryPoster.VariantInfoAsync(db, [.. uses.Select(u => u.ProductVariantId).Distinct()], cancellationToken);
        var rows = uses.GroupBy(u => (variants[u.ProductVariantId].ProductId, u.PromotionId)).Select(g => new
        {
            Article = variants[g.First().ProductVariantId],
            g.First().Name,
            Pieces = g.Sum(u => u.Pieces),
            Full = g.Sum(u => u.FullPrice),
            Discount = g.Sum(u => u.Amount),
            Sold = g.Sum(u => u.Sold),
            ReturnedPieces = decimal.Round(g.Sum(u => u.ReturnedPieces), 1),
            Returned = g.Sum(u => u.Returned),
        }).OrderByDescending(r => r.Pieces).ThenBy(r => r.Article.ArticleNumber, StringComparer.Ordinal).ToList();
        return new ReportTable("Articles sold with offers", Period(from, to),
            [
                new("Article"), new("Name"), new("Offer"), new("Pieces", ReportColumnKind.Number), new("Full price", ReportColumnKind.Money), new("Discount", ReportColumnKind.Money),
                new("Sold for", ReportColumnKind.Money), new("Pieces back", ReportColumnKind.Number), new("Came back", ReportColumnKind.Money),
            ],
            [
                .. rows.Take(MaxRows).Select(r => new object?[]
                {
                    r.Article.ArticleNumber, r.Article.ProductName, r.Name, r.Pieces, r.Full, r.Discount, r.Sold, r.ReturnedPieces, r.Returned,
                }),
            ],
            ["Total", null, null, null, null, rows.Sum(r => r.Discount), null, null, null],
            "Sold for: after every discount, also the cashier's and the membership discount. A piece with two offers is listed at each of them.");
    }

    private async Task<ReportTable> CouponsAsync(IAppDbContext db, Guid organizationId, DateOnly from, DateOnly to, Guid? promotionId, CancellationToken cancellationToken)
    {
        var uses = (await UsesAsync(db, from, to, promotionId, cancellationToken)).Where(u => u.CouponId is not null).ToLookup(u => u.CouponId!.Value);
        var all = await (from c in db.Coupons.AsNoTracking()
                         join p in db.Promotions.AsNoTracking() on c.PromotionId equals p.Id
                         where c.OrganizationId == organizationId && (promotionId == null || p.Id == promotionId)
                         select new { Coupon = c, Offer = p }).ToListAsync(cancellationToken);
        var rows = all.Where(a => (a.Offer.StartsOn <= to && a.Offer.EndsOn >= from) || uses.Contains(a.Coupon.Id)).Select(a => new
        {
            a.Coupon,
            a.Offer,
            Bills = uses[a.Coupon.Id].Select(u => u.SaleId).Distinct().Count(),
            Discount = uses[a.Coupon.Id].Sum(u => u.Amount),
            Sold = uses[a.Coupon.Id].Sum(u => u.Sold),
        }).OrderByDescending(r => r.Bills).ThenBy(r => r.Coupon.Code, StringComparer.Ordinal).ToList();
        return new ReportTable("Coupon codes", Period(from, to),
            [
                new("Code"), new("Offer"), new("Now"), new("Can be used", ReportColumnKind.Number), new("Bills", ReportColumnKind.Number), new("Discount", ReportColumnKind.Money),
                new("Sold for", ReportColumnKind.Money),
            ],
            [
                .. rows.Take(MaxRows).Select(r => new object?[]
                {
                    r.Coupon.Code, r.Offer.Name,
                    !r.Coupon.IsActive ? "Switched off" : r.Coupon.MaxUses is { } most && r.Coupon.TimesUsed >= most ? "Used up" : StateName(PromotionService.StateOf(r.Offer, Today)),
                    r.Coupon.MaxUses, r.Bills, r.Discount, r.Sold,
                }),
            ],
            ["Total", null, null, null, rows.Sum(r => r.Bills), rows.Sum(r => r.Discount), rows.Sum(r => r.Sold)],
            "Can be used: on how many bills in all; empty without a limit.");
    }

    private static async Task<ReportTable> CollectionsAsync(IAppDbContext db, Guid organizationId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var collections = await db.Collections.AsNoTracking().Where(c => c.OrganizationId == organizationId).ToListAsync(cancellationToken);
        var members = (await PromotionService.MembersAsync(db, cancellationToken)).ToLookup(m => m.CollectionId, m => m.ProductId);
        var sold = await (from l in db.SaleLines.AsNoTracking()
                          join s in db.Sales.AsNoTracking() on l.SaleId equals s.Id
                          join v in db.ProductVariants.IgnoreQueryFilters().AsNoTracking() on l.ProductVariantId equals v.Id
                          where s.Status == DocumentStatus.Posted && s.BusinessDate >= @from && s.BusinessDate <= to
                          select new { v.ProductId, l.Quantity, l.NetAmount, l.PromotionAmount }).ToListAsync(cancellationToken);
        var back = await (from r in db.SaleReturnLines.AsNoTracking()
                          join d in db.SaleReturns.AsNoTracking() on r.SaleReturnId equals d.Id
                          join v in db.ProductVariants.IgnoreQueryFilters().AsNoTracking() on r.ProductVariantId equals v.Id
                          where d.Status == DocumentStatus.Posted && d.BusinessDate >= @from && d.BusinessDate <= to
                          select new { v.ProductId, r.RefundAmount }).ToListAsync(cancellationToken);
        var stock = await (from b in db.InventoryBalances.AsNoTracking()
                           join v in db.ProductVariants.IgnoreQueryFilters().AsNoTracking() on b.ProductVariantId equals v.Id
                           where b.QuantityOnHand != 0
                           select new { v.ProductId, b.QuantityOnHand }).ToListAsync(cancellationToken);
        var rows = collections.Select(c =>
        {
            var inside = members[c.Id].ToHashSet();
            var lines = sold.Where(l => inside.Contains(l.ProductId)).ToList();
            return new
            {
                c.Name,
                Articles = inside.Count,
                Pieces = lines.Sum(l => l.Quantity),
                Offer = lines.Where(l => l.PromotionAmount > 0).Sum(l => l.Quantity),
                Discount = lines.Sum(l => l.PromotionAmount),
                Sold = lines.Sum(l => l.NetAmount),
                Returned = back.Where(b => inside.Contains(b.ProductId)).Sum(b => b.RefundAmount),
                Stock = stock.Where(s => inside.Contains(s.ProductId)).Sum(s => s.QuantityOnHand),
            };
        }).OrderByDescending(r => r.Sold).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new ReportTable("Collections", Period(from, to),
            [
                new("Collection"), new("Articles", ReportColumnKind.Number), new("Pieces sold", ReportColumnKind.Number), new("On items with offers", ReportColumnKind.Number),
                new("Offers", ReportColumnKind.Money), new("Sold for", ReportColumnKind.Money), new("Came back", ReportColumnKind.Money), new("In stock now", ReportColumnKind.Number),
            ],
            [.. rows.Select(r => new object?[] { r.Name, r.Articles, r.Pieces, r.Offer, r.Discount, r.Sold, r.Returned, r.Stock })], null,
            "Counted with the articles each collection has now. An article in two collections is counted at each of them.");
    }

    private static async Task<Dictionary<Guid, string>> CouponCodesAsync(IAppDbContext db, List<Use> uses, CancellationToken cancellationToken)
    {
        var ids = uses.Select(u => u.CouponId).OfType<Guid>().Distinct().ToList();
        return await db.Coupons.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Code, cancellationToken);
    }
}

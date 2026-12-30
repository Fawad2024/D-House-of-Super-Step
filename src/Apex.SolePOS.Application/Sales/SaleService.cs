using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Application.Tax;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Sales;

/// <summary>The operations of <see cref="SaleService"/>; in network mode the desktop reaches them through the API.</summary>
public interface ISaleService
{
    Task<TillInfo> GetTillAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PromotionRule>> GetOffersAsync(CancellationToken cancellationToken = default);
    Task<TillCustomer?> GetCustomerAsync(Guid customerId, CancellationToken cancellationToken = default);
    Task<TillCoupon> CheckCouponAsync(string? code, CancellationToken cancellationToken = default);
    Task<TillLookup> LookupAsync(string? text, CancellationToken cancellationToken = default);
    Task<TillArticle> GetArticleAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<SaleResult> CompleteAsync(CompleteSaleRequest request, CancellationToken cancellationToken = default);
    Task<Guid> HoldAsync(HoldRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HeldBillItem>> GetHeldAsync(CancellationToken cancellationToken = default);
    Task<ResumedBill> ResumeAsync(Guid heldSaleId, CancellationToken cancellationToken = default);
    Task DiscardHeldAsync(Guid heldSaleId, ManagerApprovalRequest? approval, CancellationToken cancellationToken = default);
    Task CancelDraftAsync(int pieces, decimal total, ManagerApprovalRequest? approval, CancellationToken cancellationToken = default);
    Task<ReceiptData> GetReceiptAsync(Guid saleId, bool again, CancellationToken cancellationToken = default);
    Task<Guid?> GetLastSaleIdAsync(CancellationToken cancellationToken = default);
    Task<SaleHistory> GetSalesAsync(SaleQuery query, CancellationToken cancellationToken = default);
    Task<SaleDetails> GetSaleAsync(Guid saleId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TillCustomer>> SearchCustomersAsync(string? text, CancellationToken cancellationToken = default);
    Task<TillCustomer> AddCustomerAsync(NewCustomerRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// The point of sale. A sale is completed in one database transaction: the invoice with its items and payments, the
/// stock taken out (at average cost, kept on each item as its historical cost), gift card and customer credit, and
/// the journal entry. The till creates an idempotency key when a bill starts: completing the same bill again returns
/// the first sale, so a double click, a retry after an error or a failed receipt print can never record it twice.
/// Printing happens after the commit and is never part of the sale.
/// </summary>
public sealed class SaleService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<SaleService> logger) : ISaleService
{
    public const int MaxLines = 200;
    public const int MaxPayments = 10;
    public const int MaxPiecesPerLine = 10_000;
    public const int MaxMatches = 30;

    /// <summary>An amount above this is taken for a typing mistake.</summary>
    public const decimal MaxAmount = 100_000_000m;

    /// <summary>For this long after a sale its cashier may print its receipt without the "Reprint invoice" permission.</summary>
    public static readonly TimeSpan OwnReceiptWindow = TimeSpan.FromMinutes(15);

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    // ------------------------------------------------------------------ till

    public async Task<TillInfo> GetTillAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var (counter, warehouse) = await TillAsync(db, context.Branch, cancellationToken);
        var methods = await db.PaymentMethods.AsNoTracking()
            .Where(m => m.OrganizationId == context.Organization.Id && m.IsActive && (m.UsedFor == PaymentUse.Sales || m.UsedFor == PaymentUse.Both)
                && m.Kind != PaymentKind.StoreCredit)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .Select(m => new TillPaymentMethod(m.Id, m.Name, m.Kind, m.RequiresReference))
            .ToListAsync(cancellationToken);
        var loyalty = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        if (!loyalty.PointsEnabled)
        {
            methods.RemoveAll(m => m.Kind == PaymentKind.LoyaltyPoints);
        }

        var settings = await SystemSettingsService.ReadSalesAsync(db, cancellationToken);
        var hardware = SystemSettingsService.ReadHardware(await AppSettingsStore.ReadAsync(db,
            SystemSettingsService.HardwareKeys, cancellationToken));
        var taxes = await TaxTable.LoadAsync(db, cancellationToken);
        var shift = await ShiftService.TillShiftAsync(db, counter, cancellationToken);
        var cash = await SystemSettingsService.ReadCashPolicyAsync(db, cancellationToken);
        var salespeople = await Employees.CommissionPosting.Salespeople(db, context.Branch.Id).OrderBy(e => e.FullName)
            .Select(e => new { e.Id, e.Code, e.FullName, e.UserId }).ToListAsync(cancellationToken);
        return new TillInfo(counter?.Name, warehouse.Id, warehouse.Name, methods, settings, hardware.ReceiptPrinter, hardware.CashDrawer)
        {
            Hardware = hardware,
            TaxPolicy = taxes.Policy,
            ChargesTax = taxes.ChargesTax,
            FbrNotice = await FbrService.NoticeAsync(db, cancellationToken),
            Loyalty = loyalty,
            Salespeople = [.. salespeople.Select(e => new Employees.NamedOption(e.Id, $"{e.FullName} ({e.Code})"))],
            OwnEmployeeId = salespeople.Find(e => e.UserId == session.UserId)?.Id,
            Offers = await PromotionPosting.RulesAsync(db, context.Organization.Id, Today, null, cancellationToken),
            HasCoupons = await HasCouponsAsync(db, context.Organization.Id, cancellationToken),
            ShiftNumber = shift?.Number,
            ShiftCashier = shift?.Cashier,
            ShiftRequired = cash.ShiftRequired && counter is not null,
            OutsideShifts = cash.ShiftRequired && counter is null,
            CanOpenShift = counter is not null && session.HasPermission(Permissions.SalesShift),
            CanDiscount = session.HasPermission(Permissions.SalesDiscount) || session.HasPermission(Permissions.SalesDiscountOverride),
            CanApproveDiscounts = session.HasPermission(Permissions.SalesDiscountOverride),
            CanHold = session.HasPermission(Permissions.SalesHold),
            CanResume = session.HasPermission(Permissions.SalesResume),
            CanCancelDraft = session.HasPermission(Permissions.SalesCancelDraft),
            CanReprint = session.HasPermission(Permissions.SalesReprint),
            CanSetCreditLimit = session.HasPermission(Permissions.SalesCreditLimit),
        };
    }

    /// <summary>The offers running now, for the till to read again after a sale (limits may have been reached).</summary>
    public async Task<IReadOnlyList<PromotionRule>> GetOffersAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        return await PromotionPosting.RulesAsync(db, context.Organization.Id, Today, null, cancellationToken);
    }

    /// <summary>A customer on the bill read again: what they owe, their points, discount and offers may have changed. Null when switched off meanwhile.</summary>
    public async Task<TillCustomer?> GetCustomerAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        return await TillCustomerAsync(db, customerId, cancellationToken);
    }

    /// <summary>Checks a coupon code and returns the offer it opens. The coupon is counted as used when the sale is completed.</summary>
    public async Task<TillCoupon> CheckCouponAsync(string? code, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        return await CouponAsync(db, context.Organization.Id, code ?? string.Empty, cancellationToken);
    }

    private async Task<TillCoupon> CouponAsync(IAppDbContext db, Guid organizationId, string code, CancellationToken cancellationToken)
    {
        var (coupon, promotion) = await PromotionPosting.CouponAsync(db, organizationId, code, Today, cancellationToken);
        return new TillCoupon(coupon.Id, coupon.Code, promotion.ToRule());
    }

    private async Task<bool> HasCouponsAsync(IAppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var today = Today;
        return await db.Promotions.AnyAsync(p => p.OrganizationId == organizationId && p.IsActive && p.Type == PromotionType.Coupon && p.StartsOn <= today && p.EndsOn >= today,
            cancellationToken);
    }

    // ------------------------------------------------------------------ articles

    /// <summary>
    /// Finds what the cashier typed or scanned: an exact article number, barcode, item code or supplier's article
    /// number gives the article at once (a barcode or item code also its size and colour); otherwise the articles
    /// whose number or name contains the text. A single match is returned as the article.
    /// </summary>
    public async Task<TillLookup> LookupAsync(string? text, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SalesCreate);
        var typed = (text ?? string.Empty).Trim();
        if (ArticleNumber.Normalize(typed).Length == 0)
        {
            return new TillLookup(null, []);
        }

        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var (_, warehouse) = await TillAsync(db, context.Branch, cancellationToken);
        var exact = await ExactAsync(db, context.Organization.Id, typed, cancellationToken);
        if (exact is { } found)
        {
            return new TillLookup(await ArticleAsync(db, found.ProductId, warehouse.Id, found.VariantId, Today, cancellationToken), []);
        }

        var products = db.Products.AsNoTracking().Where(p => p.OrganizationId == context.Organization.Id && p.IsActive);
        var rows = await ProductService.Matching(db, products, typed).Take(MaxMatches)
            .Select(p => new { p.Id, p.ArticleNumber, p.Name, Brand = db.Brands.Where(b => b.Id == p.BrandId).Select(b => b.Name).FirstOrDefault() })
            .ToListAsync(cancellationToken);
        if (rows.Count == 1)
        {
            return new TillLookup(await ArticleAsync(db, rows[0].Id, warehouse.Id, null, Today, cancellationToken), []);
        }

        var ids = rows.Select(r => r.Id).ToList();
        var variants = (await ProductService.VariantRowsAsync(db, ids, cancellationToken)).Where(v => v.IsActive).ToList();
        var available = await ProductService.AvailableAsync(db, variants.Select(v => v.Id).ToList(), cancellationToken, warehouse.Id);
        var thumbnails = await ProductService.ThumbnailsAsync(db, ids, cancellationToken);
        var matches = rows.Select(r =>
        {
            var prices = variants.Where(v => v.ProductId == r.Id).Select(v => v.SalePrice).DefaultIfEmpty(0).ToList();
            return new TillMatch(r.Id, r.ArticleNumber, r.Name, r.Brand, prices.Min(), prices.Max() != prices.Min() ? prices.Max() : null,
                variants.Where(v => v.ProductId == r.Id).Sum(v => Math.Max(available.GetValueOrDefault(v.Id), 0)), thumbnails.GetValueOrDefault(r.Id));
        }).ToList();
        return new TillLookup(null, matches);
    }

    /// <summary>An article chosen from a list of matches.</summary>
    public async Task<TillArticle> GetArticleAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var (_, warehouse) = await TillAsync(db, context.Branch, cancellationToken);
        return await ArticleAsync(db, productId, warehouse.Id, null, Today, cancellationToken);
    }

    // ------------------------------------------------------------------ completing a sale

    /// <summary>
    /// Completes a sale in one transaction. Checks the cashier's permissions, the prices, the discount limit (or the
    /// manager's approval), the stock, the payments (cash can be more than the bill: the rest is change; credit needs a
    /// customer with enough credit left; a gift card needs enough balance), then saves everything or nothing.
    /// </summary>
    public async Task<SaleResult> CompleteAsync(CompleteSaleRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.IdempotencyKey == Guid.Empty)
        {
            throw new ArgumentException("The sale needs its key.", nameof(request));
        }

        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesCreate, cancellationToken);
        if (await ExistingAsync(db, request.IdempotencyKey, cancellationToken) is { } done)
        {
            return done;
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var prepared = await PrepareAsync(db, actor, context, request, exchangeCredit: 0, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The same request sent twice at once waited here for the first one: that one stands.
        if (await ExistingAsync(db, request.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        PostedSale posted;
        try
        {
            posted = await PostAsync(db, actor, context, prepared, Now, exchangeNumber: null, cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // The same bill was completed at the same moment by a second click (its key is unique): that sale stands.
            if (await ExistingAsync(dbFactory, request.IdempotencyKey, cancellationToken) is { } first)
            {
                logger.LogInformation(ex, "Sale {Key} was already recorded", request.IdempotencyKey);
                return first;
            }

            throw;
        }

        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} completed sale {Number} ({Pieces} pieces, {Total})", actor.Session.Username, posted.Number, posted.Pieces, posted.Sale.GrandTotal);
        return posted.Result;
    }

    /// <summary>A sale checked and priced, ready to be posted.</summary>
    internal sealed record PreparedSale(CompleteSaleRequest Request, Counter? Counter, Warehouse Warehouse, IReadOnlyList<PricedLine> Priced, Customer? Customer,
        IReadOnlyDictionary<Guid, PaymentMethod> Methods, IReadOnlyList<SalePaymentInput> Payments, decimal BillDiscount, string? Notes, ManagerApproval? Approval,
        MemberBenefit Benefit, IReadOnlyList<string> Remarks);

    /// <summary>A posted sale (saved, not yet committed).</summary>
    internal sealed record PostedSale(Sale Sale, string Number, int Pieces, decimal OnCredit)
    {
        public SaleResult Result => new(Sale.Id, Number, Pieces, Sale.GrandTotal, Sale.AmountPaid, Sale.ChangeGiven, OnCredit, AlreadyRecorded: false);
    }

    /// <summary>
    /// Checks a sale before its transaction: lines, prices, customer, payments (with <paramref name="exchangeCredit"/>
    /// of returned items paying for part of it, in an exchange), discount rule and credit limit. A manager's discount
    /// approval is saved here.
    /// </summary>
    internal async Task<PreparedSale> PrepareAsync(IAppDbContext db, Actor actor, BranchContext context, CompleteSaleRequest request, decimal exchangeCredit,
        CancellationToken cancellationToken, ReturnedPieces? returned = null)
    {
        CheckLines(request.Lines);
        var payments = CheckPayments(request.Payments);
        var (counter, warehouse) = await TillAsync(db, context.Branch, cancellationToken);
        await ShiftService.ShiftForTillAsync(db, counter, cancellationToken);
        await Employees.CommissionPosting.CheckSalespersonAsync(db, context.Branch.Id, request.SalespersonId, cancellationToken);
        var (priced, customer, benefit, billDiscount, remarks) = await PriceAsync(db, context, request, returned, cancellationToken);
        var methods = await PaymentMethodsAsync(db, context.Organization.Id, payments, cancellationToken);
        if (exchangeCredit > 0)
        {
            var exchange = await db.PaymentMethods.AsNoTracking()
                .FirstOrDefaultAsync(m => m.OrganizationId == context.Organization.Id && m.Kind == PaymentKind.ExchangeCredit, cancellationToken)
                ?? throw new InvalidOperationException("The exchange credit payment method is missing.");
            methods[exchange.Id] = exchange;
            payments.Insert(0, new SalePaymentInput(exchange.Id, exchangeCredit, null, null));
        }

        // The sale is built first (not saved) so the rules below see the exact totals the domain works out.
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        var sale = Guard.Domain(() =>
        {
            var created = new Sale(context.Branch.Id, warehouse.Id, counter?.Id, null, actor.User.Id, request.IdempotencyKey, Today);
            created.SetPriceLevel(request.PriceLevel);
            created.SetCustomer(customer?.Id);
            created.SetNotes(notes);
            BillCalculator.Fill(created, [.. priced.Select(p => p.ToBillLine(0m))], billDiscount, benefit, PolicyOf(priced));
            return created;
        });
        if (request.ExpectedTotal is { } expected && expected != sale.GrandTotal)
        {
            throw new BillChangedException($"The bill is now {Rs(sale.GrandTotal)}, not {Rs(expected)}: the offers or the customer's discount changed meanwhile. "
                + "Nothing was saved. Tell the customer the new total and complete the sale again.");
        }

        if (exchangeCredit > sale.GrandTotal)
        {
            throw new InvalidOperationException("The exchange credit cannot be more than the new items.");
        }

        var settings = await SystemSettingsService.ReadSalesAsync(db, cancellationToken);
        var belowMinimum = BelowMinimum(sale, priced);
        var approval = await DiscountApprovalAsync(db, actor, sale, belowMinimum, settings, request.DiscountApproval, cancellationToken);
        if (belowMinimum is not null)
        {
            remarks = [.. remarks, $"{belowMinimum.Variant.Describe()} sold below its lowest price of {Rs(belowMinimum.MinimumPrice!.Value)}"];
        }

        CheckPaymentTotals(sale, payments, methods);
        if (PointsPayment(payments, methods) is { } byPoints)
        {
            if (customer is null)
            {
                throw new AppValidationException("Choose the customer (F3) whose points are used.");
            }

            LoyaltyPosting.PointsFor(byPoints.Amount, await LoyaltyPosting.ReadAsync(db, cancellationToken), customer.Name,
                (await LoyaltyPosting.UsableAsync(db, [customer], Today, cancellationToken))[customer.Id]);
        }

        var credit = payments.Where(p => methods[p.PaymentMethodId].Kind == PaymentKind.CustomerAccount).Sum(p => p.Amount);
        if (credit > 0)
        {
            if (customer is null)
            {
                throw new AppValidationException("Choose the customer (F3) before putting part of the bill on credit.");
            }

            var balance = await CustomerBalanceAsync(db, customer.Id, cancellationToken);
            if (balance + credit > customer.CreditLimit)
            {
                throw new AppValidationException(customer.CreditLimit == 0 && balance >= 0
                    ? $"{customer.Name} may not buy on credit. A manager can set a credit limit for the customer."
                    : $"{customer.Name} can buy at most {Rs(Math.Max(customer.CreditLimit - balance, 0))} more on credit (limit {Rs(customer.CreditLimit)}, "
                      + (balance < 0 ? $"credit in hand {Rs(-balance)})." : $"owed {Rs(balance)})."));
            }
        }

        return new PreparedSale(request, counter, warehouse, priced, customer, methods, payments, billDiscount, notes, approval, benefit, remarks);
    }

    /// <summary>The total of a bill at today's prices after its offers and discounts (for an exchange, before its payments are known).</summary>
    internal async Task<decimal> TotalAsync(IAppDbContext db, BranchContext context, CompleteSaleRequest request, ReturnedPieces? returned, CancellationToken cancellationToken)
    {
        CheckLines(request.Lines);
        var (priced, _, benefit, billDiscount, _) = await PriceAsync(db, context, request, returned, cancellationToken);
        return DraftTotal(context, priced, billDiscount, benefit);
    }

    private static decimal DraftTotal(BranchContext context, List<PricedLine> priced, decimal billDiscount, MemberBenefit benefit) => Guard.Domain(() =>
    {
        var draft = new Sale(context.Branch.Id, Guid.CreateVersion7(), null, null, Guid.CreateVersion7(), Guid.CreateVersion7(), DateOnly.MinValue);
        BillCalculator.Fill(draft, [.. priced.Select(p => p.ToBillLine(0m))], billDiscount, benefit, PolicyOf(priced));
        return draft.GrandTotal;
    });

    /// <summary>The pieces that came back in an exchange, with the sale they are from and what was paid for each.</summary>
    internal sealed record ReturnedPieces(string SaleNumber, IReadOnlyList<(Guid ProductId, decimal UnitPrice, decimal Paid)> Pieces);

    /// <summary>The items with today's prices and the offers they get, and the customer's membership discount.</summary>
    private async Task<(List<PricedLine> Lines, Customer? Customer, MemberBenefit Benefit, decimal BillDiscount, IReadOnlyList<string> Remarks)> PriceAsync(IAppDbContext db,
        BranchContext context, CompleteSaleRequest request, ReturnedPieces? returned, CancellationToken cancellationToken, bool checkPrices = true)
    {
        var billDiscount = Amount(request.BillDiscount, "The bill discount");
        if (!Enum.IsDefined(request.PriceLevel))
        {
            throw new AppValidationException("Choose retail or wholesale prices.");
        }

        var organizationId = context.Organization.Id;
        var priced = await PriceLinesAsync(db, request.Lines, request.PriceLevel, checkPrices, Today, cancellationToken);
        var customer = request.CustomerId is { } customerId ? await ActiveCustomerAsync(db, organizationId, customerId, cancellationToken) : null;
        var coupon = string.IsNullOrWhiteSpace(request.CouponCode) ? null : await CouponAsync(db, organizationId, request.CouponCode, cancellationToken);
        var rules = await PromotionPosting.RulesAsync(db, organizationId, Today, coupon?.Offer.Id, cancellationToken);
        var leftOut = request.LeftOutOffers ?? [];
        if (rules.Count > 0 || returned is not null)
        {
            var uses = customer is null ? null : (await PromotionPosting.UsesAsync(db, [customer.Id], cancellationToken)).GetValueOrDefault(customer.Id);
            var offers = new BillOffers(rules, new PromotionContext(Today, request.PriceLevel)
            {
                HasCustomer = customer is not null,
                IsMember = customer?.IsMember == true,
                Category = customer?.Category,
                UsesByCustomer = uses ?? new Dictionary<Guid, int>(),
                CouponPromotionId = coupon?.Offer.Id,
                LeftOut = leftOut,
            }, coupon?.Id);
            var known = await PromotionPosting.ItemsAsync(db, [.. priced.Select(p => p.Variant.Id)], cancellationToken);
            var items = priced.Select(p => known[p.Variant.Id] with { Quantity = p.Quantity, UnitPrice = p.UnitPrice }).ToList();
            var kept = returned is null ? null : BillCalculator.Kept(returned.SaleNumber, returned.Pieces, items);
            var outcomes = BillCalculator.Offers([.. items.Select((item, i) => new BillItem(item, priced[i].TaxRatePercent) { Kept = kept?[i], Tax = priced[i].Tax })], offers);
            priced = [.. priced.Select((p, i) => p with { Offers = outcomes[i], Kept = kept?[i] })];
            if (priced.Find(p => p.Discount > 0 && p.Discount + p.Offers.Amount > Money.Round(p.Quantity * p.UnitPrice)) is { } wrong)
            {
                throw new AppValidationException($"The discount on {wrong.Variant.Describe()} cannot be more than its price after the offers.");
            }
        }

        var benefit = BillCalculator.Benefit(await LoyaltyPosting.BenefitAsync(db, customer, cancellationToken), request.PriceLevel);
        return (priced, customer, benefit, billDiscount, [.. rules.Where(r => leftOut.Contains(r.Id)).Select(r => $"offer \"{r.Name}\" left out by the cashier")]);
    }

    /// <summary>
    /// Saves and posts a prepared sale inside the caller's transaction: the sale with the cost of each item now, its
    /// number, the stock taken out, gift card redemptions, the journal entry and the audit entry. The caller saves the
    /// stock and commits.
    /// </summary>
    internal async Task<PostedSale> PostAsync(IAppDbContext db, Actor actor, BranchContext context, PreparedSale prepared, DateTime now, string? exchangeNumber,
        CancellationToken cancellationToken)
    {
        var (request, counter, warehouse, priced, customer, methods, payments, billDiscount, notes, approval, benefit, remarks) = prepared;
        var giftCards = await GiftCardsAsync(db, context.Organization.Id, payments, methods, Today, cancellationToken);
        var costs = await AverageCostsAsync(db, warehouse.Id, priced.Select(p => p.Variant).ToList(), cancellationToken);

        // Read again inside the transaction: the shift may have closed or been handed over since the bill started.
        var shiftId = await ShiftService.ShiftForTillAsync(db, counter, cancellationToken);
        var sale = Guard.Domain(() =>
        {
            var final = new Sale(context.Branch.Id, warehouse.Id, counter?.Id, shiftId, actor.User.Id, request.IdempotencyKey, Today);
            final.SetPriceLevel(request.PriceLevel);
            final.SetCustomer(customer?.Id);
            final.SetSalesperson(request.SalespersonId);
            final.SetNotes(notes);
            BillCalculator.Fill(final, [.. priced.Select(p => p.ToBillLine(costs[p.Variant.Id]))], billDiscount, benefit, PolicyOf(priced));
            final.SetDiscountApproval(approval?.Id);
            foreach (var payment in payments)
            {
                var method = methods[payment.PaymentMethodId];
                final.AddPayment(method.Kind, payment.Amount, method.Id, giftCards.GetValueOrDefault(payment)?.Id,
                    string.IsNullOrWhiteSpace(payment.Reference) ? null : payment.Reference.Trim());
            }

            return final;
        });
        await PromotionPosting.UseAsync(db, sale, cancellationToken);
        db.Sales.Add(sale);
        await Receipts.ReceiptSnapshots.AddAsync(db, ReceiptDocumentKind.Sale, sale.Id, sale.BranchId, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var number = await DocumentNumbers.NextAsync(db, context.Branch, DocumentType.Sale, cancellationToken);
        var stockContext = new StockPostingContext(DocumentType.Sale, sale.Id, number, actor.User.Id, approval?.ApprovedByUserId, now, sale.BusinessDate);
        var reason = exchangeNumber is not null ? $"Given in exchange {exchangeNumber}"
            : customer is null ? "Sold" : PurchaseText.Truncate($"Sold to {customer.Name}", InventoryTransaction.ReasonMaxLength);
        var posted = await InventoryPoster.PostAsync(db, stockContext,
            [.. sale.Lines.Select(l => new StockChange(warehouse.Id, l.ProductVariantId, StockState.Good, InventoryTransactionType.Sale, -l.Quantity)
            {
                LineId = l.Id,
                Reason = reason,
            })],
            cancellationToken);
        foreach (var (payment, card) in giftCards)
        {
            db.GiftCardTransactions.Add(Guard.Domain(() => card.Record(GiftCardTransactionType.Redeem, payment.Amount, now, sale.Id, actor.User.Id)));
        }

        await Employees.CommissionPosting.EarnAsync(db, sale, actor.User.Id, now, cancellationToken);
        var points = await PointsAsync(db, context, sale, payments, methods, customer, benefit, actor.User.Id, now, cancellationToken);
        var journal = await PostJournalAsync(db, sale, number, customer, methods, posted, points.Cost, actor.User.Id, now, cancellationToken);
        Guard.Domain(() => sale.Post(number, now, actor.User.Id));
        await FbrQueue.AddAsync(db, sale.BranchId, Domain.Tax.FbrDocumentKind.Sale, sale.Id, number, sale.GrandTotal, sale.TaxTotal, now, cancellationToken);
        var pieces = sale.Lines.Sum(l => l.Quantity);
        var onCredit = sale.Payments.Where(p => p.Kind == PaymentKind.CustomerAccount).Sum(p => p.Amount);
        AuditTrail.Record(db, now, actor.Session, AuditActions.SaleCompleted, nameof(Sale), sale.Id.ToString(),
            $"{number}: {Pieces(pieces)} for {Rs(sale.GrandTotal)}"
            + (exchangeNumber is null ? string.Empty : $" in exchange {exchangeNumber}")
            + (sale.TotalDiscount > 0 ? $", discount {Rs(sale.TotalDiscount)}" + (approval is null ? string.Empty : $" approved by {approval.ApprovedByName}") : string.Empty)
            + string.Concat(Offers(sale.Promotions).Select(o => $", offer \"{o.Name}\" {Rs(o.Amount)}"))
            + string.Concat(remarks.Select(r => $", {r}"))
            + (sale.Payments.Count == 0 ? string.Empty : $", paid by {string.Join(" + ", sale.Payments.Select(p => $"{methods[p.PaymentMethodId!.Value].Name} {Rs(p.Amount)}"))}")
            + (sale.ChangeGiven > 0 ? $", change {Rs(sale.ChangeGiven)}" : string.Empty)
            + (customer is null ? string.Empty : $", customer {customer.Code} {customer.Name}")
            + (points.Used == 0 ? string.Empty : $", {LoyaltyPosting.Points(points.Used)} used")
            + (points.Earned == 0 ? string.Empty : $", {LoyaltyPosting.Points(points.Earned)} earned")
            + (journal is null ? "." : $"; journal {journal}."))
            .With(newValues: AuditValues.Of(("Invoice", number), ("Pairs", pieces), ("Total", sale.GrandTotal), ("Discount", sale.TotalDiscount),
                    ("Tax", sale.TaxTotal), ("On account", onCredit == 0 ? null : onCredit)),
                reason: approval?.Reason, approvedByUserId: approval?.ApprovedByUserId, approvedBy: approval?.ApprovedByName);
        return new PostedSale(sale, number, pieces, onCredit);
    }

    /// <summary>What each offer took off the whole bill.</summary>
    private static List<ReceiptOffer> Offers(IEnumerable<SalePromotion> promotions) =>
        [.. promotions.OrderBy(p => p.LineNumber).GroupBy(p => (p.PromotionId, p.Name)).Select(g => new ReceiptOffer(g.Key.Name, g.Sum(p => p.Amount)))];

    private static SalePaymentInput? PointsPayment(IReadOnlyList<SalePaymentInput> payments, IReadOnlyDictionary<Guid, PaymentMethod> methods)
    {
        var found = payments.Where(p => methods[p.PaymentMethodId].Kind == PaymentKind.LoyaltyPoints).ToList();
        return found.Count <= 1 ? found.SingleOrDefault() : throw new AppValidationException("Points can be used once on a bill. Put the whole amount in one line.");
    }

    /// <summary>
    /// Uses the points that pay for part of the sale and gives the points it earns, on the customer read again inside
    /// the transaction (its version token refuses a second sale that uses the same points at the same moment). Only the
    /// part not paid with points earns new ones. Returns the value of the points given, for the journal.
    /// </summary>
    private async Task<(int Used, int Earned, decimal Cost)> PointsAsync(IAppDbContext db, BranchContext context, Sale sale, IReadOnlyList<SalePaymentInput> payments,
        IReadOnlyDictionary<Guid, PaymentMethod> methods, Customer? customer, MemberBenefit benefit, Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        var payment = PointsPayment(payments, methods);
        if (customer is null || (payment is null && !customer.IsMember))
        {
            return (0, 0, 0m);
        }

        var settings = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        if (payment is null && !settings.PointsEnabled)
        {
            return (0, 0, 0m);
        }

        var locked = await LoyaltyPosting.LockAsync(db, context.Branch.Id, customer.Id, settings, Today, now, userId, cancellationToken);
        var used = 0;
        if (payment is not null)
        {
            used = LoyaltyPosting.PointsFor(payment.Amount, settings, locked.Name, Math.Max(locked.PointsBalance, 0));
            db.LoyaltyTransactions.Add(Guard.Domain(() => locked.RecordPoints(LoyaltyTransactionType.Redeemed, -used, now, null, sale.Id, null, userId, null)));
        }

        var earned = locked.IsMember ? LoyaltyMath.Earned(sale.GrandTotal - (payment?.Amount ?? 0m), settings.RupeesPerPoint, benefit.PointsMultiplier) : 0;
        if (earned > 0)
        {
            // A moment later than the points used, so the history always reads in this order.
            db.LoyaltyTransactions.Add(Guard.Domain(() => locked.RecordPoints(LoyaltyTransactionType.Earned, earned, now.AddMilliseconds(2),
                LoyaltyMath.ExpiresOn(sale.BusinessDate, settings.ExpiryMonths), sale.Id, null, userId, null)));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new AppValidationException($"The points of {customer.Name} were changed on another computer at the same moment. Nothing was saved: complete the sale again.", ex);
        }

        return (used, earned, earned * settings.PointValue);
    }

    // ------------------------------------------------------------------ held bills and cancelling

    /// <summary>Puts a bill aside. Its pieces are reserved, so nobody sells them meanwhile; resuming or throwing it away releases them.</summary>
    public async Task<Guid> HoldAsync(HoldRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lines = CheckLines(request.Lines?.Select(l => new SaleLineInput(l.VariantId, l.Quantity, l.UnitPrice, l.Discount)).ToList());
        var billDiscount = Amount(request.BillDiscount, "The bill discount");
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesHold, cancellationToken);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var (counter, warehouse) = await TillAsync(db, context.Branch, cancellationToken);
        var bill = new CompleteSaleRequest(Guid.Empty, lines, [], billDiscount, request.CustomerId, request.PriceLevel)
        {
            CouponCode = request.CouponCode,
            LeftOutOffers = request.LeftOutOffers,
        };
        var (priced, customer, benefit, _, _) = await PriceAsync(db, context, bill, null, cancellationToken, checkPrices: false);
        var total = DraftTotal(context, priced, billDiscount, benefit);
        var now = Now;
        var label = string.IsNullOrWhiteSpace(request.Label)
            ? customer?.Name ?? $"Bill of {displayTimeZone.ToLocal(now).ToString("hh:mm tt", CultureInfo.InvariantCulture)}"
            : request.Label.Trim();
        var cart = System.Text.Json.JsonSerializer.Serialize(new HeldCart(
            [.. lines.Select(l => new HeldLine(l.VariantId, l.Quantity, l.UnitPrice, l.Discount))], billDiscount, request.PriceLevel,
            string.IsNullOrWhiteSpace(request.CouponCode) ? null : request.CouponCode.Trim(), request.LeftOutOffers,
            request.SalespersonId));
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var held = Guard.Domain(() =>
        {
            var created = new HeldSale(context.Branch.Id, counter?.Id, actor.User.Id, PurchaseText.Truncate(label, HeldSale.LabelMaxLength), cart, total, now);
            created.SetCustomer(customer?.Id);
            return created;
        });
        db.HeldSales.Add(held);
        await InventoryPoster.ReserveAsync(db, warehouse.Id, [.. lines.Select(l => (l.VariantId, l.Quantity))], ReservationReason.HeldSale, held.Id,
            cancellationToken);
        AuditTrail.Record(db, now, actor.Session, AuditActions.SaleHeld, nameof(HeldSale), held.Id.ToString(),
            $"\"{held.Label}\": {Pieces(lines.Sum(l => l.Quantity))}, {Rs(total)} put on hold.");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return held.Id;
    }

    /// <summary>Bills waiting on hold in this branch (from any counter), oldest first.</summary>
    public async Task<IReadOnlyList<HeldBillItem>> GetHeldAsync(CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var rows = await db.HeldSales.AsNoTracking().Where(h => h.BranchId == branch.Id && h.ResumedAtUtc == null)
            .OrderBy(h => h.HeldAtUtc)
            .Select(h => new
            {
                h.Id,
                h.Label,
                h.Total,
                h.HeldAtUtc,
                h.CartJson,
                HeldBy = db.Users.Where(u => u.Id == h.HeldByUserId).Select(u => u.DisplayName).FirstOrDefault(),
                Customer = db.Customers.Where(c => c.Id == h.CustomerId).Select(c => c.Name).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new HeldBillItem(r.Id, r.Label, HeldCart.Read(r.CartJson).Lines.Sum(l => l.Quantity), r.Total, r.HeldAtUtc,
            r.HeldBy ?? string.Empty, r.Customer))];
    }

    /// <summary>
    /// Brings a held bill back to the till with today's prices and stock. Items that can no longer be sold are left
    /// out and named in <see cref="ResumedBill.Notes"/>.
    /// </summary>
    public async Task<ResumedBill> ResumeAsync(Guid heldSaleId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesResume, cancellationToken);
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var (_, warehouse) = await TillAsync(db, context.Branch, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var held = await WaitingHeldAsync(db, context.Branch.Id, heldSaleId, cancellationToken);
        var now = Now;
        await InventoryPoster.ReleaseAsync(db, held.Id, now, cancellationToken);
        Guard.Domain(() => held.Resume(now, null));
        AuditTrail.Record(db, now, actor.Session, AuditActions.HeldSaleResumed, nameof(HeldSale), held.Id.ToString(), $"\"{held.Label}\" resumed.");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var cart = HeldCart.Read(held.CartJson);
        var lines = new List<ResumedLine>();
        var notes = new List<string>();
        var articles = new Dictionary<Guid, TillArticle>();
        var productIds = await db.ProductVariants.AsNoTracking().IgnoreQueryFilters().Where(v => cart.Lines.Select(l => l.VariantId).Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.ProductId, cancellationToken);
        foreach (var line in cart.Lines)
        {
            if (!productIds.TryGetValue(line.VariantId, out var productId))
            {
                notes.Add("An item no longer exists and was left out.");
                continue;
            }

            if (!articles.TryGetValue(productId, out var article))
            {
                article = await ArticleAsync(db, productId, warehouse.Id, null, Today, cancellationToken, requireActive: false);
                articles[productId] = article;
            }

            var variant = article.Variants.FirstOrDefault(v => v.VariantId == line.VariantId);
            if (variant is null || !variant.IsActive)
            {
                notes.Add($"{article.ArticleNumber} {variant?.Label} is no longer sold and was left out.");
                continue;
            }

            var price = variant.Price(cart.PriceLevel);
            if (price != line.UnitPrice)
            {
                notes.Add($"{article.ArticleNumber} {variant.Label}: the price is now {Rs(price)} (was {Rs(line.UnitPrice)}).");
            }

            lines.Add(new ResumedLine(article, variant, line.Quantity, price, Math.Min(line.Discount, Money.Round(line.Quantity * price))));
        }

        var customer = held.CustomerId is { } customerId ? await TillCustomerAsync(db, customerId, cancellationToken) : null;
        TillCoupon? coupon = null;
        if (cart.CouponCode is { } code)
        {
            try
            {
                coupon = await CouponAsync(db, context.Organization.Id, code, cancellationToken);
            }
            catch (AppValidationException ex)
            {
                notes.Add(ex.Message);
            }
        }

        return new ResumedBill(lines, cart.BillDiscount, customer, cart.PriceLevel, notes)
        {
            Coupon = coupon,
            LeftOutOffers = cart.LeftOutOffers ?? [],
            SalespersonId = cart.SalespersonId is { } id && await Employees.CommissionPosting.Salespeople(db, context.Branch.Id).AnyAsync(e => e.Id == id, cancellationToken) ? id : null,
        };
    }

    /// <summary>Throws away a held bill (its reserved pieces are released). Needs "Cancel draft sale" or a manager's approval.</summary>
    public async Task DiscardHeldAsync(Guid heldSaleId, ManagerApprovalRequest? approval, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesCreate, cancellationToken);
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var held = await WaitingHeldAsync(db, branch.Id, heldSaleId, cancellationToken);
        var approvedBy = await CancelApprovalAsync(db, actor, approval, "Throw away a held bill", held.Id, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        held = await WaitingHeldAsync(db, branch.Id, heldSaleId, cancellationToken);
        var now = Now;
        await InventoryPoster.ReleaseAsync(db, held.Id, now, cancellationToken);
        Guard.Domain(() => held.Resume(now, null));
        AuditTrail.Record(db, now, actor.Session, AuditActions.HeldSaleDiscarded, nameof(HeldSale), held.Id.ToString(),
            $"\"{held.Label}\" ({Rs(held.Total)}) thrown away" + (approvedBy is null ? "." : $", approved by {approvedBy}."));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Records that an unpaid bill on the screen was cancelled. The bill was never saved, so nothing else changes,
    /// but the cancellation is in the audit log (with the manager who approved it, for a cashier without "Cancel draft
    /// sale").
    /// </summary>
    public async Task CancelDraftAsync(int pieces, decimal total, ManagerApprovalRequest? approval, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesCreate, cancellationToken);
        var approvedBy = await CancelApprovalAsync(db, actor, approval, "Cancel an unpaid bill", null, cancellationToken);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.SaleDraftCancelled, nameof(Sale), null,
            $"Unpaid bill of {Pieces(Math.Max(pieces, 0))}, {Rs(Math.Max(total, 0))} cancelled" + (approvedBy is null ? "." : $", approved by {approvedBy}."));
        await db.SaveChangesAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ receipts and history

    /// <summary>
    /// The receipt of a sale. Its cashier may print it during <see cref="OwnReceiptWindow"/> after the sale (also when
    /// the first print failed); anyone else, or later, needs "Reprint invoice". <paramref name="again"/> marks the copy
    /// as a reprint (written on it and in the audit log).
    /// </summary>
    public async Task<ReceiptData> GetReceiptAsync(Guid saleId, bool again, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var sale = await db.Sales.AsNoTracking().Include(s => s.Lines).Include(s => s.Payments)
            .SingleOrDefaultAsync(s => s.Id == saleId && s.Status == DocumentStatus.Posted, cancellationToken)
            ?? throw new NotFoundException("The sale no longer exists.");
        var own = sale.CashierUserId == session.UserId && sale.PostedAtUtc is { } posted && Now - posted <= OwnReceiptWindow;
        if (!own && !session.HasPermission(Permissions.SalesReprint))
        {
            throw new PermissionDeniedException(
                $"Printing an earlier receipt needs the \"{Permissions.All[Permissions.SalesReprint]}\" permission. Ask a manager.")
            { Permission = Permissions.SalesReprint };
        }

        var receipt = await ReceiptAsync(db, sale, again, cancellationToken);
        if (again)
        {
            AuditTrail.Record(db, Now, session, AuditActions.ReceiptPrinted, nameof(Sale), sale.Id.ToString(), $"Receipt {sale.Number} printed again.");
            await db.SaveChangesAsync(cancellationToken);
        }

        return receipt;
    }

    /// <summary>The most recent sale of the signed-in cashier (for "Reprint last receipt").</summary>
    public async Task<Guid?> GetLastSaleIdAsync(CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        return await db.Sales.AsNoTracking().Where(s => s.CashierUserId == session.UserId && s.Status == DocumentStatus.Posted)
            .OrderByDescending(s => s.PostedAtUtc).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Completed sales, newest first. Without "View all sales" only the person's own sales of today.</summary>
    public async Task<SaleHistory> GetSalesAsync(SaleQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var session = userContext.Demand(Permissions.SalesCreate);
        var all = session.HasPermission(Permissions.SalesViewAll);
        var showProfit = CanSeeProfit(session);
        await using var db = dbFactory.CreateDbContext();
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var sales = db.Sales.AsNoTracking().Where(s => s.BranchId == branch.Id && s.Status == DocumentStatus.Posted);
        if (all)
        {
            if (query.From is { } from)
            {
                sales = sales.Where(s => s.BusinessDate >= from);
            }

            if (query.To is { } to)
            {
                sales = sales.Where(s => s.BusinessDate <= to);
            }
        }
        else
        {
            var today = Today;
            sales = sales.Where(s => s.CashierUserId == session.UserId && s.BusinessDate == today);
        }

        var search = (query.Search ?? string.Empty).Trim();
        if (search.Length > 0)
        {
            var upper = search.ToUpperInvariant();
            var digits = new string([.. search.Where(char.IsAsciiDigit)]);
#pragma warning disable CA1862 // EF Core translates ToUpper() to SQL; a comparison type cannot be translated
            sales = sales.Where(s => s.Number!.ToUpper().Contains(upper)
                || db.Customers.Any(c => c.Id == s.CustomerId && (c.Name.ToUpper().Contains(upper) || (digits.Length >= 4 && c.NormalizedPhone!.Contains(digits)))));
#pragma warning restore CA1862
        }

        var rows = await sales.OrderByDescending(s => s.PostedAtUtc).Take(Math.Clamp(query.Take, 1, 2000))
            .Select(s => new
            {
                s.Id,
                s.Number,
                s.PostedAtUtc,
                Cashier = db.Users.Where(u => u.Id == s.CashierUserId).Select(u => u.DisplayName).FirstOrDefault(),
                Customer = db.Customers.Where(c => c.Id == s.CustomerId).Select(c => c.Name).FirstOrDefault(),
                s.GrandTotal,
                s.LineDiscountTotal,
                s.BillDiscount,
            })
            .ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.Id).ToList();
        // Summed here: money is stored in minor units on SQLite, and cost × quantity must not run in SQL.
        var lineRows = await db.SaleLines.AsNoTracking().Where(l => ids.Contains(l.SaleId))
            .Select(l => new { l.SaleId, l.Quantity, l.UnitCost, l.NetAmount, l.TaxAmount }).ToListAsync(cancellationToken);
        var paymentRows = await db.SalePayments.AsNoTracking().Where(p => ids.Contains(p.SaleId))
            .Select(p => new { p.SaleId, p.Kind, p.Amount, Method = db.PaymentMethods.Where(m => m.Id == p.PaymentMethodId).Select(m => m.Name).FirstOrDefault() })
            .ToListAsync(cancellationToken);
        var items = rows.Select(r =>
        {
            var own = lineRows.Where(l => l.SaleId == r.Id).ToList();
            var paid = paymentRows.Where(p => p.SaleId == r.Id).ToList();
            var profit = showProfit ? own.Sum(l => l.NetAmount - l.TaxAmount - Money.Round(l.Quantity * l.UnitCost)) : (decimal?)null;
            return new SaleListItem(r.Id, r.Number!, r.PostedAtUtc!.Value, r.Cashier ?? string.Empty, r.Customer, own.Sum(l => l.Quantity), r.GrandTotal,
                r.LineDiscountTotal + r.BillDiscount, string.Join(", ", paid.Select(p => p.Method ?? p.Kind.ToString()).Distinct()),
                paid.Where(p => p.Kind == PaymentKind.CustomerAccount).Sum(p => p.Amount), profit);
        }).ToList();
        return new SaleHistory(items, !all, showProfit);
    }

    /// <summary>One sale with its receipt; cost and profit only for people who may see profit.</summary>
    public async Task<SaleDetails> GetSaleAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var session = userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var sale = await db.Sales.AsNoTracking().Include(s => s.Lines).Include(s => s.Payments)
            .SingleOrDefaultAsync(s => s.Id == saleId && s.Status == DocumentStatus.Posted, cancellationToken)
            ?? throw new NotFoundException("The sale no longer exists.");
        if (!session.HasPermission(Permissions.SalesViewAll) && (sale.CashierUserId != session.UserId || sale.BusinessDate != Today))
        {
            throw new PermissionDeniedException($"Other sales need the \"{Permissions.All[Permissions.SalesViewAll]}\" permission.")
            {
                Permission = Permissions.SalesViewAll,
            };
        }

        var receipt = await ReceiptAsync(db, sale, isReprint: false, cancellationToken);
        var approvedBy = sale.DiscountApprovalId is { } approvalId
            ? await db.ManagerApprovals.AsNoTracking().Where(a => a.Id == approvalId).Select(a => a.ApprovedByName).FirstOrDefaultAsync(cancellationToken)
            : null;
        var salesperson = sale.SalespersonEmployeeId is { } employeeId
            ? await db.Employees.IgnoreQueryFilters().AsNoTracking().Where(e => e.Id == employeeId).Select(e => e.FullName).FirstOrDefaultAsync(cancellationToken)
            : null;
        if (!CanSeeProfit(session))
        {
            return new SaleDetails(receipt, null, null, approvedBy) { Salesperson = salesperson };
        }

        var cost = sale.Lines.Sum(l => Money.Round(l.Quantity * l.UnitCost));
        return new SaleDetails(receipt, cost, sale.Lines.Sum(l => l.NetAmount - l.TaxAmount) - cost, approvedBy) { Salesperson = salesperson };
    }

    // ------------------------------------------------------------------ customers

    /// <summary>Customers whose name, code or phone matches (at most 30), with what they owe on credit.</summary>
    public async Task<IReadOnlyList<TillCustomer>> SearchCustomersAsync(string? text, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.SalesCreate);
        await using var db = dbFactory.CreateDbContext();
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var customers = CustomerEntry.Matching(db.Customers.AsNoTracking().Where(c => c.OrganizationId == organization.Id && c.IsActive), text);
        return await TillCustomersAsync(db, await customers.OrderBy(c => c.Name).Take(MaxMatches).ToListAsync(cancellationToken), Today, cancellationToken);
    }

    /// <summary>Registers a customer at the till. A credit limit above zero needs "Set customer credit limits".</summary>
    public async Task<TillCustomer> AddCustomerAsync(NewCustomerRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var limit = Amount(request.CreditLimit, "The credit limit");
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesCreate, cancellationToken);
        if (limit > 0)
        {
            CustomerEntry.DemandCreditLimit(actor);
        }

        // The next number is read and used in one transaction, so two counters never take the same one.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var organization = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization;
        var code = await CustomerEntry.NextCodeAsync(db, organization.Id, cancellationToken);
        var customer = Guard.Domain(() => new Customer(organization.Id, code, CustomerEntry.CheckName(request.Name), CustomerEntry.Clean(request.Phone)));
        var now = Now;
        await CustomerEntry.ApplyAsync(db, customer, new SaveCustomerRequest(null, request.Name, request.Phone, request.WhatsAppNumber, PreferredSize: request.PreferredSize,
            IsMember: request.JoinMembership, CreditLimit: limit, AllowsMessages: request.AllowsMessages), Today, now, cancellationToken);
        db.Customers.Add(customer);
        AuditTrail.Record(db, now, actor.Session, AuditActions.CustomerCreated, nameof(Customer), customer.Id.ToString(), CustomerEntry.Describe(customer));
        await CustomerEntry.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await TillCustomersAsync(db, [customer], Today, cancellationToken))[0];
    }

    // ------------------------------------------------------------------ helpers: till and articles

    /// <summary>The counter of this computer (if registered) and the stock location it sells from.</summary>
    internal static async Task<(Counter? Counter, Warehouse Warehouse)> TillAsync(IAppDbContext db, Branch branch, CancellationToken cancellationToken)
    {
        var machine = Workstation.TerminalMatch;
        var counterId = await db.Terminals.AsNoTracking().Where(t => t.NormalizedMachineName == machine && t.IsActive && t.BranchId == branch.Id)
            .Select(t => t.CounterId).FirstOrDefaultAsync(cancellationToken);
        var counter = counterId is { } id ? await db.Counters.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.IsActive, cancellationToken) : null;
        var warehouses = db.Warehouses.AsNoTracking().Where(w => w.BranchId == branch.Id && w.IsActive);
        var warehouse = counter?.DefaultWarehouseId is { } warehouseId ? await warehouses.SingleOrDefaultAsync(w => w.Id == warehouseId, cancellationToken) : null;
        warehouse ??= await warehouses.OrderByDescending(w => w.IsDefault).ThenBy(w => w.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken)
            ?? throw new AppValidationException("No stock location is set up to sell from. Add one on the Stock page.");
        return (counter, warehouse);
    }

    /// <summary>The article and (for a barcode or item code) the size and colour of an exact code; null when nothing matches exactly.</summary>
    private static async Task<(Guid ProductId, Guid? VariantId)?> ExactAsync(IAppDbContext db, Guid organizationId, string text,
        CancellationToken cancellationToken)
    {
        var article = ArticleNumber.Normalize(text);
        var product = await db.Products.AsNoTracking().Where(p => p.OrganizationId == organizationId && p.NormalizedArticleNumber == article)
            .Select(p => new { p.Id, p.ArticleNumber, p.IsActive }).FirstOrDefaultAsync(cancellationToken);
        if (product is not null)
        {
            return product.IsActive ? (product.Id, null) : throw new AppValidationException($"Article {product.ArticleNumber} is switched off and cannot be sold.");
        }

        var upper = text.ToUpperInvariant();
        var variant = await db.ProductBarcodes.AsNoTracking().Where(b => b.Value == text)
                .Join(db.ProductVariants, b => b.ProductVariantId, v => v.Id, (b, v) => new { v.Id, v.ProductId }).FirstOrDefaultAsync(cancellationToken)
            ?? await db.ProductVariants.AsNoTracking().Where(v => v.Sku == upper).Select(v => new { v.Id, v.ProductId }).FirstOrDefaultAsync(cancellationToken);
        if (variant is not null && await db.Products.AsNoTracking().AnyAsync(p => p.Id == variant.ProductId && p.OrganizationId == organizationId && p.IsActive,
                cancellationToken))
        {
            return (variant.ProductId, variant.Id);
        }

        var bySupplier = await db.SupplierProductReferences.AsNoTracking().Where(r => r.NormalizedSupplierArticleNumber == article)
            .Join(db.Products.Where(p => p.OrganizationId == organizationId && p.IsActive), r => r.ProductId, p => p.Id, (r, p) => p.Id)
            .Distinct().Take(2).ToListAsync(cancellationToken);
        return bySupplier.Count == 1 ? (bySupplier[0], null) : null;
    }

    private static async Task<TillArticle> ArticleAsync(IAppDbContext db, Guid productId, Guid warehouseId, Guid? scannedVariantId, DateOnly day,
        CancellationToken cancellationToken, bool requireActive = true)
    {
        var product = await db.Products.AsNoTracking().Where(p => p.Id == productId)
            .Select(p => new
            {
                p.Id,
                p.ArticleNumber,
                p.Name,
                p.IsActive,
                p.WholesalePrice,
                p.CategoryId,
                p.BrandId,
                Brand = db.Brands.Where(b => b.Id == p.BrandId).Select(b => b.Name).FirstOrDefault(),
                p.TaxCategoryId,
            })
            .SingleOrDefaultAsync(cancellationToken) ?? throw new NotFoundException("The article no longer exists.");
        if (requireActive && !product.IsActive)
        {
            throw new AppValidationException($"Article {product.ArticleNumber} is switched off and cannot be sold.");
        }

        var variants = await ProductService.VariantRowsAsync(db, [productId], cancellationToken);
        var available = await ProductService.AvailableAsync(db, [.. variants.Select(v => v.Id)], cancellationToken, warehouseId);
        var thumbnail = (await ProductService.ThumbnailsAsync(db, [productId], cancellationToken)).GetValueOrDefault(productId);
        var rows = variants.OrderBy(v => v.Colour, StringComparer.CurrentCultureIgnoreCase).ThenBy(v => v.SizeOrder).ThenBy(v => v.Width)
            .Select(v => new TillVariant(v.Id, v.ColourId, v.Colour, v.SizeId, v.Size, v.SizeOrder, v.Width, v.Sku, v.SalePrice,
                product.WholesalePrice ?? v.SalePrice, Math.Max(available.GetValueOrDefault(v.Id), 0), v.IsActive && product.IsActive))
            .ToList();
        var tax = (await TaxTable.LoadAsync(db, cancellationToken)).For(product.TaxCategoryId, day);
        return new TillArticle(product.Id, product.ArticleNumber, product.Name, product.Brand, tax.Rate, thumbnail, rows, scannedVariantId)
        {
            Tax = tax,
            HasWholesalePrice = product.WholesalePrice is not null,
            CategoryId = product.CategoryId,
            BrandId = product.BrandId,
            CollectionIds = (await PromotionPosting.CollectionsAsync(db, [productId], cancellationToken)).GetValueOrDefault(productId) ?? [],
        };
    }

    internal sealed record PricedLine(VariantInfo Variant, int Quantity, decimal UnitPrice, decimal Discount, LineTax Tax, decimal? MinimumPrice)
    {
        public LineOutcome Offers { get; init; } = LineOutcome.None;
        public KeptPrice? Kept { get; init; }

        /// <summary>The shop's tax rules when the bill was priced (the same for every line).</summary>
        public SaleTaxPolicy Policy { get; init; } = SaleTaxPolicy.Default;

        public decimal TaxRatePercent => Tax.Rate;

        public BillCalculator.BillLine ToBillLine(decimal cost) => new(Variant.Id, Quantity, UnitPrice, Discount, Tax.Rate, Offers, cost) { Tax = Tax };
    }

    /// <summary>The tax rules of a priced bill.</summary>
    private static SaleTaxPolicy PolicyOf(IReadOnlyList<PricedLine> priced) => priced.Count == 0 ? SaleTaxPolicy.Default : priced[0].Policy;

    /// <summary>The items with today's price list; a price that changed since the item was put on the bill is refused (unless the bill is only put aside).</summary>
    private static async Task<List<PricedLine>> PriceLinesAsync(IAppDbContext db, IReadOnlyList<SaleLineInput> lines, SalePriceLevel level, bool check, DateOnly day,
        CancellationToken cancellationToken)
    {
        var variants = await InventoryPoster.VariantInfoAsync(db, [.. lines.Select(l => l.VariantId)], cancellationToken);
        if (variants.Count != lines.Count)
        {
            throw new AppValidationException("Some items on the bill no longer exist. Remove them and add them again.");
        }

        var productIds = variants.Values.Select(v => v.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().IgnoreQueryFilters().Where(p => productIds.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.WholesalePrice,
                p.MinimumSalePrice,
                p.TaxCategoryId,
            })
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var taxes = await TaxTable.LoadAsync(db, cancellationToken);
        var priced = new List<PricedLine>(lines.Count);
        foreach (var line in lines)
        {
            var variant = variants[line.VariantId];
            if (check && (!variant.IsActive || !variant.ProductIsActive))
            {
                throw new AppValidationException($"{variant.Describe()} is switched off and cannot be sold. Remove it from the bill.");
            }

            var product = products[variant.ProductId];
            var price = level == SalePriceLevel.Wholesale ? product.WholesalePrice ?? variant.SalePrice : variant.SalePrice;
            if (!check)
            {
                price = line.UnitPrice;
            }
            else if (price != line.UnitPrice)
            {
                throw new AppValidationException($"The price of {variant.Describe()} is now {Rs(price)}. Remove it from the bill and add it again.");
            }

            if (line.Discount > Money.Round(line.Quantity * price))
            {
                throw new AppValidationException($"The discount on {variant.Describe()} cannot be more than its price.");
            }

            priced.Add(new PricedLine(variant, line.Quantity, price, line.Discount, taxes.For(product.TaxCategoryId, day), product.MinimumSalePrice) { Policy = taxes.Policy });
        }

        return priced;
    }

    /// <summary>Average cost per piece now (the article's purchase cost where nothing is in stock), kept on the sale for profit reports.</summary>
    private static async Task<Dictionary<Guid, decimal>> AverageCostsAsync(IAppDbContext db, Guid warehouseId, IReadOnlyList<VariantInfo> variants,
        CancellationToken cancellationToken)
    {
        var ids = variants.Select(v => v.Id).ToList();
        var averages = await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == warehouseId && ids.Contains(b.ProductVariantId))
            .Select(b => new { b.ProductVariantId, b.AverageUnitCost }).ToDictionaryAsync(b => b.ProductVariantId, b => b.AverageUnitCost, cancellationToken);
        return variants.ToDictionary(v => v.Id, v => averages.GetValueOrDefault(v.Id) is > 0 and var average ? average : v.CostPrice);
    }

    // ------------------------------------------------------------------ helpers: discounts, payments, journal

    /// <summary>
    /// The first item sold below its lowest price through any discount: an offer, the cashier's or the membership discount.
    /// Not counted are pieces that keep the price of an earlier sale in an exchange, and offers a manager allowed to go
    /// below it (as long as the cashier gives no discount on top). A plain list price is never questioned.
    /// </summary>
    private static PricedLine? BelowMinimum(Sale sale, IReadOnlyList<PricedLine> priced) =>
        sale.Lines.Zip(priced).FirstOrDefault(p => p.Second is { MinimumPrice: { } minimum } line
            && p.First.NetAmount < p.First.GrossAmount
            && p.First.NetAmount - (line.Kept?.Value ?? 0m) < Money.Round(minimum * (line.Quantity - (line.Kept?.Pieces ?? 0)))
            && !(line.Offers.BelowMinimumApproved && sale.GivenDiscount == 0)).Second;

    /// <summary>
    /// A discount needs a manager when the cashier may not give discounts, when it is above the shop's limit, or when
    /// an item would sell below its lowest price (also through an offer); a person with "Approve large discounts" needs
    /// nobody. The approval is checked and stored before the sale (a refused password is recorded even though the sale is not).
    /// </summary>
    private async Task<ManagerApproval?> DiscountApprovalAsync(IAppDbContext db, Actor actor, Sale sale, PricedLine? belowMinimum, SalesSettings settings,
        ManagerApprovalRequest? approval, CancellationToken cancellationToken)
    {
        // Offers and the membership discount are the shop's own rules and need nobody's approval, except below the lowest price.
        var discount = sale.GivenDiscount;
        if ((discount == 0 && belowMinimum is null) || actor.Permissions.Contains(Permissions.SalesDiscountOverride))
        {
            return null;
        }

        var percent = sale.Subtotal == 0 ? 0 : discount * 100 / sale.Subtotal;
        string? reason = null;
        if (discount > 0 && !actor.Permissions.Contains(Permissions.SalesDiscount))
        {
            reason = $"You may not give discounts on your own. Ask a manager to approve the discount of {Rs(discount)}.";
        }
        else if (percent > settings.MaxDiscountPercent)
        {
            reason = $"The discount is {percent.ToString("0.#", CultureInfo.InvariantCulture)}% of the bill; above "
                     + $"{settings.MaxDiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)}% a manager must approve it. "
                     + $"Ask a manager to approve the discount of {Rs(discount)}.";
        }
        else if (belowMinimum is not null)
        {
            reason = $"{belowMinimum.Variant.Describe()} would sell below its lowest price ({Rs(belowMinimum.MinimumPrice!.Value)} each). "
                     + (discount > 0 ? $"Ask a manager to approve the discount of {Rs(discount)}." : "Ask a manager to approve this price, or take the offer off the bill.");
        }

        if (reason is null)
        {
            return null;
        }

        if (approval is null)
        {
            throw new ManagerApprovalRequiredException(reason, Permissions.SalesDiscountOverride);
        }


        var outcome = await ManagerApprovals.VerifyAsync(db, passwordHasher, Now,
            approval with { Permission = Permissions.SalesDiscountOverride, Action = belowMinimum is null ? "Sale discount" : "Sale below the lowest price", EntityType = nameof(Sale) },
            actor.User.Id, $"{actor.User.DisplayName} ({actor.User.Username})", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return outcome.Approval ?? throw new AppValidationException(outcome.Error!);
    }

    /// <summary>Who approved cancelling a bill (null when the person may cancel bills alone).</summary>
    private async Task<string?> CancelApprovalAsync(IAppDbContext db, Actor actor, ManagerApprovalRequest? approval, string action, Guid? entityId,
        CancellationToken cancellationToken)
    {
        if (actor.Permissions.Contains(Permissions.SalesCancelDraft))
        {
            return null;
        }

        if (approval is null)
        {
            throw new ManagerApprovalRequiredException("Cancelling a bill needs a manager's approval.", Permissions.SalesCancelDraft);
        }

        var outcome = await ManagerApprovals.VerifyAsync(db, passwordHasher, Now,
            approval with { Permission = Permissions.SalesCancelDraft, Action = action, EntityType = entityId is null ? null : nameof(HeldSale), EntityId = entityId?.ToString() },
            actor.User.Id, $"{actor.User.DisplayName} ({actor.User.Username})", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return outcome.Approval?.ApprovedByName ?? throw new AppValidationException(outcome.Error!);
    }

    private static async Task<Dictionary<Guid, PaymentMethod>> PaymentMethodsAsync(IAppDbContext db, Guid organizationId, IReadOnlyList<SalePaymentInput> payments,
        CancellationToken cancellationToken)
    {
        var ids = payments.Select(p => p.PaymentMethodId).Distinct().ToList();
        var methods = await db.PaymentMethods.AsNoTracking().Where(m => ids.Contains(m.Id) && m.OrganizationId == organizationId)
            .ToDictionaryAsync(m => m.Id, cancellationToken);
        foreach (var payment in payments)
        {
            if (!methods.TryGetValue(payment.PaymentMethodId, out var method) || !method.IsActive
                || method.UsedFor is not (PaymentUse.Sales or PaymentUse.Both) || method.Kind == PaymentKind.StoreCredit)
            {
                throw new AppValidationException("Choose how the customer paid.");
            }

            if (method.RequiresReference && string.IsNullOrWhiteSpace(payment.Reference))
            {
                throw new AppValidationException($"Type the {method.Name} transaction number.");
            }

            if (method.Kind == PaymentKind.Card && SalePayment.LooksLikeCardNumber(payment.Reference))
            {
                throw new AppValidationException("Do not type the card number. Type only the slip or approval number from the card machine.");
            }

            if (method.Kind == PaymentKind.GiftCard && string.IsNullOrWhiteSpace(payment.GiftCardNumber))
            {
                throw new AppValidationException("Type the gift card number.");
            }
        }

        return methods;
    }

    /// <summary>The payments must cover the bill; only cash may be more (the rest is change).</summary>
    private static void CheckPaymentTotals(Sale sale, IReadOnlyList<SalePaymentInput> payments, IReadOnlyDictionary<Guid, PaymentMethod> methods)
    {
        var paid = payments.Sum(p => p.Amount);
        var notCash = payments.Where(p => methods[p.PaymentMethodId].Kind != PaymentKind.Cash).Sum(p => p.Amount);
        if (paid < sale.GrandTotal)
        {
            throw new AppValidationException($"{Rs(sale.GrandTotal - paid)} of the bill is not paid yet. Take the rest, or put it on the customer's credit.");
        }

        if (notCash > sale.GrandTotal)
        {
            throw new AppValidationException("Only cash can be more than the bill. Lower the card, wallet, credit or gift card amount.");
        }

        if (payments.Count == 0 && sale.GrandTotal > 0)
        {
            throw new AppValidationException("Take the payment first.");
        }
    }

    /// <summary>The gift cards used, checked and tracked (their balance changes with the sale).</summary>
    private static async Task<Dictionary<SalePaymentInput, GiftCard>> GiftCardsAsync(IAppDbContext db, Guid organizationId, IReadOnlyList<SalePaymentInput> payments,
        IReadOnlyDictionary<Guid, PaymentMethod> methods, DateOnly today, CancellationToken cancellationToken)
    {
        var result = new Dictionary<SalePaymentInput, GiftCard>(ReferenceEqualityComparer.Instance);
        foreach (var payment in payments.Where(p => methods[p.PaymentMethodId].Kind == PaymentKind.GiftCard))
        {
            var number = payment.GiftCardNumber!.Trim().ToUpperInvariant();
            var card = db.GiftCards.Local.FirstOrDefault(g => g.CardNumber == number && g.OrganizationId == organizationId)
                ?? await db.GiftCards.SingleOrDefaultAsync(g => g.CardNumber == number && g.OrganizationId == organizationId, cancellationToken)
                ?? throw new AppValidationException($"There is no gift card with the number {payment.GiftCardNumber!.Trim()}.");
            if (card.Status != GiftCardStatus.Active)
            {
                throw new AppValidationException($"Gift card {card.CardNumber} is blocked.");
            }

            if (card.ExpiresOn is { } expires && expires < today)
            {
                throw new AppValidationException($"Gift card {card.CardNumber} expired on {expires:dd-MMM-yyyy}.");
            }

            var usedHere = result.Where(r => ReferenceEquals(r.Value, card)).Sum(r => r.Key.Amount);
            if (card.Balance - usedHere < payment.Amount)
            {
                throw new AppValidationException($"Gift card {card.CardNumber} has only {Rs(Math.Max(card.Balance - usedHere, 0))} left.");
            }

            result[payment] = card;
        }

        return result;
    }

    /// <summary>
    /// The sale's journal entry: each payment (cash after change) into its account against Retail sales, or Wholesale
    /// sales for a bill at wholesale prices (discounts are already off, so they are never counted twice); the tax part of
    /// the sale on to Sales tax payable; the value of points given as a cost and a liability; the cost of the pieces from Inventory to the cost of sales of footwear or accessories.
    /// </summary>
    private static async Task<string?> PostJournalAsync(IAppDbContext db, Sale sale, string number, Customer? customer,
        IReadOnlyDictionary<Guid, PaymentMethod> methods, IReadOnlyList<PostedStockChange> stock, decimal pointsCost, Guid userId, DateTime now,
        CancellationToken cancellationToken)
    {
        var accountIds = methods.Values.Where(m => m.AccountId is not null).Select(m => m.AccountId!.Value).ToList();
        var codes = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Code, cancellationToken);
        var lines = new List<InventoryJournalLine>();
        var income = sale.PriceLevel == SalePriceLevel.Wholesale ? SystemAccounts.WholesaleSales : SystemAccounts.Sales;
        var change = sale.ChangeGiven;
        foreach (var payment in sale.Payments)
        {
            var method = methods[payment.PaymentMethodId!.Value];
            var amount = payment.Amount;
            if (payment.Kind == PaymentKind.Cash && change > 0)
            {
                var given = Math.Min(change, amount);
                amount -= given;
                change -= given;
            }

            // Points always come off the Loyalty points account, which is checked against the members' points.
            var account = payment.Kind != PaymentKind.LoyaltyPoints && method.AccountId is { } id && codes.TryGetValue(id, out var code) ? code : DefaultAccount(payment.Kind);
            lines.Add(new InventoryJournalLine(account, income, amount));
        }

        lines.Add(new InventoryJournalLine(income, SystemAccounts.SalesTax, sale.TaxTotal));
        lines.Add(new InventoryJournalLine(SystemAccounts.LoyaltyCost, SystemAccounts.LoyaltyPoints, pointsCost));
        lines.AddRange((await CostByAccountAsync(db, stock, cancellationToken)).Select(c => new InventoryJournalLine(c.Key, SystemAccounts.Inventory, -c.Value)));
        var description = $"{number}: sale" + (customer is null ? " to a walk-in customer" : $" to {customer.Name}");
        return await InventoryJournal.PostAsync(db, sale.BranchId, sale.BusinessDate, description, DocumentType.Sale, sale.Id, lines, now, userId, cancellationToken);
    }

    /// <summary>The value of stock movements by cost of sales account: footwear, or accessories by the category of the article.</summary>
    internal static async Task<Dictionary<string, decimal>> CostByAccountAsync(IAppDbContext db, IReadOnlyList<PostedStockChange> stock, CancellationToken cancellationToken)
    {
        var variantIds = stock.Select(s => s.Change.VariantId).Distinct().ToList();
        var accessories = (await (from v in db.ProductVariants.IgnoreQueryFilters()
                                  join p in db.Products.IgnoreQueryFilters() on v.ProductId equals p.Id
                                  join c in db.Categories.IgnoreQueryFilters() on p.CategoryId equals c.Id
                                  where variantIds.Contains(v.Id) && c.IsAccessory
                                  select v.Id).ToListAsync(cancellationToken)).ToHashSet();
        return stock.GroupBy(s => accessories.Contains(s.Change.VariantId) ? SystemAccounts.AccessoriesCostOfSales : SystemAccounts.CostOfGoodsSold)
            .ToDictionary(g => g.Key, g => g.Sum(s => s.Value.Value), StringComparer.Ordinal);
    }

    internal static string DefaultAccount(PaymentKind kind) => kind switch
    {
        PaymentKind.Cash => SystemAccounts.CashInShop,
        PaymentKind.MobileWallet => SystemAccounts.MobileWallets,
        PaymentKind.CustomerAccount => SystemAccounts.Customers,
        PaymentKind.GiftCard => SystemAccounts.GiftCards,
        PaymentKind.ExchangeCredit => SystemAccounts.ExchangeCredit,
        PaymentKind.LoyaltyPoints => SystemAccounts.LoyaltyPoints,
        _ => SystemAccounts.Bank,
    };

    // ------------------------------------------------------------------ helpers: customers, receipts, checks

    private static async Task<Customer> ActiveCustomerAsync(IAppDbContext db, Guid organizationId, Guid customerId, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == customerId && c.OrganizationId == organizationId, cancellationToken)
            ?? throw new AppValidationException("The customer no longer exists. Choose the customer again.");
        return customer.IsActive ? customer : throw new AppValidationException($"{customer.Name} is switched off and cannot be chosen.");
    }

    private async Task<TillCustomer?> TillCustomerAsync(IAppDbContext db, Guid customerId, CancellationToken cancellationToken) =>
        await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == customerId && c.IsActive, cancellationToken) is { } customer
            ? (await TillCustomersAsync(db, [customer], Today, cancellationToken))[0]
            : null;

    /// <summary>The customers with what they owe, the points they can use today and their membership discount.</summary>
    internal static async Task<List<TillCustomer>> TillCustomersAsync(IAppDbContext db, List<Customer> customers, DateOnly today, CancellationToken cancellationToken)
    {
        if (customers.Count == 0)
        {
            return [];
        }

        var balances = await CustomerBalancesAsync(db, [.. customers.Select(c => c.Id)], cancellationToken);
        var points = await LoyaltyPosting.UsableAsync(db, customers, today, cancellationToken);
        var levels = await LoyaltyPosting.LevelsAsync(db, customers[0].OrganizationId, cancellationToken);
        var settings = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        var uses = await PromotionPosting.UsesAsync(db, [.. customers.Select(c => c.Id)], cancellationToken);
        return [.. customers.Select(c => new TillCustomer(c.Id, c.Code, c.Name, c.Phone, c.CreditLimit, balances.GetValueOrDefault(c.Id))
        {
            MembershipNumber = c.MembershipNumber,
            Category = c.Category,
            Points = points[c.Id],
            Benefit = LoyaltyPosting.Benefit(c, levels, settings),
            OfferUses = uses.GetValueOrDefault(c.Id) ?? new Dictionary<Guid, int>(),
        })];
    }

    /// <summary>
    /// What a customer owes: credit taken at the till less what they paid back and less returns refunded to their
    /// account. A negative balance is credit in hand (store credit) that pays for their next purchase.
    /// </summary>
    internal static async Task<decimal> CustomerBalanceAsync(IAppDbContext db, Guid customerId, CancellationToken cancellationToken) =>
        (await CustomerBalancesAsync(db, [customerId], cancellationToken)).GetValueOrDefault(customerId);

    /// <summary>What each of these customers owes (see <see cref="CustomerBalanceAsync"/>); also used to check moved data.</summary>
    public static async Task<Dictionary<Guid, decimal>> CustomerBalancesAsync(IAppDbContext db, IReadOnlyCollection<Guid> customerIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(customerIds);
        // Summed here: money is stored in minor units on SQLite.
        var credit = await db.SalePayments.AsNoTracking().Where(p => p.Kind == PaymentKind.CustomerAccount)
            .Join(db.Sales.Where(s => s.Status == DocumentStatus.Posted && s.CustomerId != null && customerIds.Contains(s.CustomerId.Value)),
                p => p.SaleId, s => s.Id, (p, s) => new { CustomerId = s.CustomerId!.Value, p.Amount })
            .ToListAsync(cancellationToken);
        var paid = await db.CustomerPayments.AsNoTracking().Where(p => p.Status == DocumentStatus.Posted && customerIds.Contains(p.CustomerId))
            .Select(p => new { p.CustomerId, p.Amount }).ToListAsync(cancellationToken);
        var returned = await db.SaleReturns.AsNoTracking()
            .Where(r => r.Status == DocumentStatus.Posted && r.RefundMethod == RefundMethod.StoreCredit && r.CustomerId != null && customerIds.Contains(r.CustomerId.Value))
            .Select(r => new { CustomerId = r.CustomerId!.Value, r.RefundPaid }).ToListAsync(cancellationToken);
        var entries = await db.CustomerAccountEntries.AsNoTracking().Where(e => customerIds.Contains(e.CustomerId))
            .Select(e => new { e.CustomerId, e.Change }).ToListAsync(cancellationToken);
        return customerIds.ToDictionary(id => id, id => entries.Where(e => e.CustomerId == id).Sum(e => e.Change) + credit.Where(c => c.CustomerId == id).Sum(c => c.Amount) - paid.Where(p => p.CustomerId == id).Sum(p => p.Amount)
            - returned.Where(r => r.CustomerId == id).Sum(r => r.RefundPaid));
    }

    private static async Task<HeldSale> WaitingHeldAsync(IAppDbContext db, Guid branchId, Guid heldSaleId, CancellationToken cancellationToken)
    {
        var held = await db.HeldSales.SingleOrDefaultAsync(h => h.Id == heldSaleId && h.BranchId == branchId, cancellationToken)
            ?? throw new NotFoundException("The held bill no longer exists.");
        return held.IsWaiting ? held : throw new AppValidationException("This held bill was already resumed or thrown away.");
    }

    internal static async Task<ReceiptData> ReceiptAsync(IAppDbContext db, Sale sale, bool isReprint, CancellationToken cancellationToken)
    {
        var variants = await InventoryPoster.VariantInfoAsync(db, [.. sale.Lines.Select(l => l.ProductVariantId)], cancellationToken);
        var methodIds = sale.Payments.Where(p => p.PaymentMethodId != null).Select(p => p.PaymentMethodId!.Value).ToList();
        var methods = await db.PaymentMethods.AsNoTracking().IgnoreQueryFilters().Where(m => methodIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var cashier = await db.Users.AsNoTracking().Where(u => u.Id == sale.CashierUserId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken);
        var counter = sale.CounterId is { } counterId
            ? await db.Counters.AsNoTracking().IgnoreQueryFilters().Where(c => c.Id == counterId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken)
            : null;
        var customer = sale.CustomerId is { } customerId
            ? await db.Customers.AsNoTracking().IgnoreQueryFilters().Where(c => c.Id == customerId).Select(c => new { c.Name, c.Phone }).FirstOrDefaultAsync(cancellationToken)
            : null;
        var promotions = await db.SalePromotions.AsNoTracking().Where(p => p.SaleId == sale.Id).ToListAsync(cancellationToken);
        var lines = sale.Lines.OrderBy(l => l.LineNumber).Select(l =>
        {
            var variant = variants.GetValueOrDefault(l.ProductVariantId);
            return new ReceiptLine(variant?.ArticleNumber ?? string.Empty, variant?.ProductName ?? string.Empty, variant?.Label ?? string.Empty, l.Quantity,
                l.UnitPrice, l.DiscountAmount, l.GrossAmount - l.DiscountAmount)
            {
                Size = variant?.Size is { } size ? variant.Width is { } width ? $"{size} {width}" : size : null,
                Colour = variant?.Colour,
                Offers = [.. promotions.Where(p => p.SaleLineId == l.Id).OrderBy(p => p.LineNumber).Select(p => new ReceiptOffer(p.Name, p.Amount))],
            };
        }).ToList();
        var payments = sale.Payments.OrderBy(p => p.LineNumber)
            .Select(p => new ReceiptPayment(p.PaymentMethodId is { } id ? methods.GetValueOrDefault(id, p.Kind.ToString()) : p.Kind.ToString(), p.Amount, p.Reference))
            .ToList();
        var points = await db.LoyaltyTransactions.AsNoTracking().Where(p => p.SaleId == sale.Id && p.SaleReturnId == null).ToListAsync(cancellationToken);
        var onCredit = sale.Payments.Where(p => p.Kind == PaymentKind.CustomerAccount).Sum(p => p.Amount);
        decimal? balance = null;
        if (onCredit > 0 && sale.CustomerId is { } owing)
        {
            // What the customer owed right after this sale, also when the receipt is printed again later.
            balance = (await Accounts.CustomerAccountService.EventsAsync(db, owing, cancellationToken)).Where(e => e.AtUtc < sale.PostedAtUtc!.Value).Sum(e => e.Change)
                + onCredit;
        }

        var business = await Receipts.ReceiptSnapshots.FindAsync(db, ReceiptDocumentKind.Sale, sale.Id, sale.BranchId, cancellationToken);
        return new ReceiptData(sale.Id, sale.Number!, sale.PostedAtUtc!.Value, cashier ?? string.Empty, counter, customer?.Name, customer?.Phone, sale.PriceLevel,
            lines, sale.Subtotal, sale.LineDiscountTotal, sale.BillDiscount, sale.TaxTotal, sale.GrandTotal, payments, sale.AmountPaid, sale.ChangeGiven,
            sale.Payments.Where(p => p.Kind == PaymentKind.CustomerAccount).Sum(p => p.Amount), sale.Notes, isReprint)
        {
            Offers = Offers(promotions),
            MembershipDiscount = sale.MembershipDiscount,
            MembershipName = sale.MembershipName,
            PointsUsed = -points.Where(p => p.Type == LoyaltyTransactionType.Redeemed).Sum(p => p.Points),
            PointsEarned = points.Where(p => p.Type == LoyaltyTransactionType.Earned).Sum(p => p.Points),
            PointsBalance = points.Count == 0 ? null : points.OrderBy(p => p.OccurredAtUtc).Last().BalanceAfter,
            Business = business,
            CustomerBalance = balance,
            TaxAdded = sale.Lines.Where(l => !l.TaxIncluded).Sum(l => l.TaxAmount),
            FbrInvoiceNumber = await db.FbrSubmissions.AsNoTracking()
                .Where(f => f.Kind == Domain.Tax.FbrDocumentKind.Sale && f.DocumentId == sale.Id && f.Status == Domain.Tax.FbrSubmissionStatus.Accepted)
                .Select(f => f.FbrInvoiceNumber).FirstOrDefaultAsync(cancellationToken),
        };
    }

    private static async Task<SaleResult?> ExistingAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken)
    {
        var sale = await db.Sales.AsNoTracking().Include(s => s.Lines).Include(s => s.Payments)
            .SingleOrDefaultAsync(s => s.IdempotencyKey == key && s.Status == DocumentStatus.Posted, cancellationToken);
        return sale is null
            ? null
            : new SaleResult(sale.Id, sale.Number!, sale.Lines.Sum(l => l.Quantity), sale.GrandTotal, sale.AmountPaid, sale.ChangeGiven,
                sale.Payments.Where(p => p.Kind == PaymentKind.CustomerAccount).Sum(p => p.Amount), AlreadyRecorded: true);
    }

    private static async Task<SaleResult?> ExistingAsync(IAppDbContextFactory factory, Guid key, CancellationToken cancellationToken)
    {
        await using var db = factory.CreateDbContext();
        return await ExistingAsync(db, key, cancellationToken);
    }

    private static List<SaleLineInput> CheckLines(IReadOnlyList<SaleLineInput>? lines)
    {
        var list = lines?.ToList() ?? [];
        if (list.Count == 0)
        {
            throw new AppValidationException("The bill is empty. Add an item first.");
        }

        if (list.Count > MaxLines)
        {
            throw new AppValidationException($"A bill can have at most {MaxLines} items. Complete this one and start another.");
        }

        if (list.Any(l => l.Quantity is < 1 or > MaxPiecesPerLine))
        {
            throw new AppValidationException($"Type a quantity from 1 to {MaxPiecesPerLine:N0}.");
        }

        if (list.GroupBy(l => l.VariantId).Any(g => g.Count() > 1))
        {
            throw new AppValidationException("The same size and colour is on the bill twice. Change the quantity of the first one instead.");
        }

        foreach (var line in list)
        {
            Amount(line.UnitPrice, "A price");
            Amount(line.Discount, "A discount");
        }

        return list;
    }

    private static List<SalePaymentInput> CheckPayments(IReadOnlyList<SalePaymentInput>? payments)
    {
        var list = payments?.ToList() ?? [];
        if (list.Count > MaxPayments)
        {
            throw new AppValidationException($"A bill can be paid in at most {MaxPayments} parts.");
        }

        foreach (var payment in list)
        {
            if (Amount(payment.Amount, "A payment") <= 0)
            {
                throw new AppValidationException("Each payment must be more than zero.");
            }

            if (payment.Reference?.Trim().Length > SalePayment.ReferenceMaxLength)
            {
                throw new AppValidationException($"A transaction number can have at most {SalePayment.ReferenceMaxLength} characters.");
            }
        }

        return list;
    }

    private static decimal Amount(decimal amount, string field)
    {
        if (amount < 0)
        {
            throw new AppValidationException($"{field} cannot be negative.");
        }

        if (decimal.Round(amount, 2) != amount)
        {
            throw new AppValidationException($"{field} can have at most 2 decimal places.");
        }

        return amount > MaxAmount ? throw new AppValidationException($"{field} is too large. Check the amount.") : amount;
    }

    private static bool CanSeeProfit(AuthenticatedUser session) =>
        session.HasPermission(Permissions.AccountsViewProfit) || session.HasPermission(Permissions.DashboardGrossProfit);

    internal static string Rs(decimal amount) => TillMath.Rs(amount);

    private static string Pieces(int count) => count == 1 ? "1 piece" : $"{count:N0} pieces";

    /// <summary>The cart of a held bill as stored.</summary>
    private sealed record HeldCart(IReadOnlyList<HeldLine> Lines, decimal BillDiscount, SalePriceLevel PriceLevel, string? CouponCode = null,
        IReadOnlyList<Guid>? LeftOutOffers = null, Guid? SalespersonId = null)
    {
        public static HeldCart Read(string json) =>
            System.Text.Json.JsonSerializer.Deserialize<HeldCart>(json) ?? new HeldCart([], 0, SalePriceLevel.Retail);
    }
}

/// <summary>Text helpers shared by sale messages.</summary>
internal static class PurchaseText
{
    public static string Truncate(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

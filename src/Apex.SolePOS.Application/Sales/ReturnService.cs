using System.Globalization;
using System.Security.Cryptography;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Sales;

/// <summary>The operations of <see cref="ReturnService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IReturnService
{
    Task<ReturnDesk> GetDeskAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReturnSaleMatch>> FindSalesAsync(ReturnSearch search, CancellationToken cancellationToken = default);
    Task<ReturnableSale> GetSaleAsync(Guid saleId, CancellationToken cancellationToken = default);
    Task<ReturnResult> ReturnAsync(ReturnRequest request, CancellationToken cancellationToken = default);
    Task<ReturnResult> ExchangeAsync(ExchangeRequest request, CancellationToken cancellationToken = default);
    Task<ReturnReceiptData> GetReceiptAsync(Guid returnId, bool again, CancellationToken cancellationToken = default);
    Task<ReturnReport> GetReturnsAsync(ReturnQuery query, CancellationToken cancellationToken = default);
}

/// <summary>
/// Returns, refunds and exchanges against posted sales. The original sale is never changed: a return is its own
/// posted document (<c>SR-</c>) whose lines point to the sold lines, so what is left to return is always worked out
/// from the posted returns. Each return is one database transaction: the return, the pieces back into stock at the
/// cost recorded on the sale (resellable pieces into saleable stock, damaged or faulty pieces into damaged stock),
/// the refund and the journal entry. An exchange also posts the new sale and links both (<c>EX-</c>) in the same
/// transaction; the returned value pays for the new items through the exchange credit account.
/// <para>
/// Protection against mistakes and misuse: the value refunded is worked out here from the sale (never typed), so it
/// can never be more than was paid; more pieces than were sold cannot be returned; each request has an idempotency
/// key (a second click returns the first result); money refunds are limited to what was paid in money; refunds above
/// the shop's limit and returns outside the return period need "Approve refund" or a manager's approval.
/// </para>
/// </summary>
public sealed class ReturnService(
    IAppDbContextFactory dbFactory,
    IPasswordHasher passwordHasher,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    SaleService saleService,
    ILogger<ReturnService> logger) : IReturnService
{
    public const int MaxLines = SaleService.MaxLines;
    public const int MaxMatches = 50;

    /// <summary>The usual reasons offered on the screen (any other reason may be typed).</summary>
    public static readonly IReadOnlyList<string> CommonReasons =
    [
        "Size does not fit",
        "Wrong colour",
        "Faulty or damaged",
        "Not comfortable",
        "Changed mind",
        "Other",
    ];

    /// <summary>For this long after a return its cashier may print its receipt again without "Reprint invoice".</summary>
    public static readonly TimeSpan OwnReceiptWindow = SaleService.OwnReceiptWindow;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    // ------------------------------------------------------------------ desk and finding the sale

    public async Task<ReturnDesk> GetDeskAsync(CancellationToken cancellationToken = default)
    {
        var session = DemandDesk();
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var policy = await SystemSettingsService.ReadReturnPolicyAsync(db, cancellationToken);
        var (_, warehouse) = await SaleService.TillAsync(db, context.Branch, cancellationToken);
        var damaged = await DamagedLocationAsync(db, policy, warehouse, cancellationToken);
        var methods = await db.PaymentMethods.AsNoTracking()
            .Where(m => m.OrganizationId == context.Organization.Id && m.IsActive && (m.UsedFor == PaymentUse.Sales || m.UsedFor == PaymentUse.Both))
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .Select(m => new TillPaymentMethod(m.Id, m.Name, m.Kind, m.RequiresReference))
            .ToListAsync(cancellationToken);
        var refunds = methods.Where(m => IsRefundKind(m.Kind) && (policy.MoneyRefunds || m.Kind == PaymentKind.CustomerAccount)).ToList();
        var payments = methods.Where(m => m.Kind is not (PaymentKind.StoreCredit or PaymentKind.ExchangeCredit or PaymentKind.LoyaltyPoints)).ToList();
        var hardware = SystemSettingsService.ReadHardware(await AppSettingsStore.ReadAsync(db,
            SystemSettingsService.HardwareKeys, cancellationToken));
        return new ReturnDesk(policy, refunds, payments, CommonReasons, warehouse.Name,
            damaged.Id == warehouse.Id ? $"{warehouse.Name} (damaged stock)" : $"{damaged.Name} (damaged stock)", hardware.ReceiptPrinter)
        {
            Today = Today,
            TaxPolicy = (await Tax.TaxTable.LoadAsync(db, cancellationToken)).Policy,
            Offers = await PromotionPosting.RulesAsync(db, context.Organization.Id, Today, null, cancellationToken),
            CanReturn = session.HasPermission(Permissions.SalesReturn),
            CanExchange = session.HasPermission(Permissions.SalesExchange) && session.HasPermission(Permissions.SalesCreate),
            CanApproveRefunds = session.HasPermission(Permissions.SalesApproveRefund),
            CanSeeAll = session.HasPermission(Permissions.SalesViewAll),
            CanReprint = session.HasPermission(Permissions.SalesReprint),
        };
    }

    /// <summary>
    /// Finds posted sales of this branch by invoice number (also the number scanned from the receipt barcode, or
    /// just its digits), article number, customer phone or name, and/or date.
    /// </summary>
    public async Task<IReadOnlyList<ReturnSaleMatch>> FindSalesAsync(ReturnSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        DemandDesk();
        var text = (search.Text ?? string.Empty).Trim();
        if (text.Length == 0 && search.From is null && search.To is null)
        {
            return [];
        }

        if (search.From is { } f && search.To is { } t && f > t)
        {
            throw new AppValidationException("The first date must be before the last date.");
        }

        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var sales = db.Sales.AsNoTracking().Where(s => s.BranchId == context.Branch.Id && s.Status == DocumentStatus.Posted);
        if (search.From is { } from)
        {
            sales = sales.Where(s => s.BusinessDate >= from);
        }

        if (search.To is { } to)
        {
            sales = sales.Where(s => s.BusinessDate <= to);
        }

        if (text.Length > 0)
        {
            var upper = text.ToUpperInvariant();
            var digits = new string([.. text.Where(char.IsAsciiDigit)]);
            var article = ArticleNumber.Normalize(text);
            var byArticle = db.SaleLines.Where(l => db.ProductVariants.Any(v => v.Id == l.ProductVariantId
                    && db.Products.IgnoreQueryFilters().Any(p => p.Id == v.ProductId && p.OrganizationId == context.Organization.Id && p.NormalizedArticleNumber == article)))
                .Select(l => l.SaleId);
#pragma warning disable CA1862 // EF Core translates ToUpper() to SQL; a comparison type cannot be translated
            var customers = db.Customers.IgnoreQueryFilters().Where(c => c.OrganizationId == context.Organization.Id
                    && (c.Name.ToUpper().Contains(upper) || c.Code == upper || (digits.Length >= 4 && c.NormalizedPhone != null && c.NormalizedPhone.Contains(digits))))
                .Select(c => c.Id);
#pragma warning restore CA1862

            // "25" finds DH-000025: an invoice number is often read out without its prefix and zeros.
            var numberEnd = digits.Length is > 0 and <= 9 && digits.Length == text.Length ? "-" + digits.PadLeft(6, '0') : null;
            sales = sales.Where(s => s.Number == upper
                || (numberEnd != null && s.Number!.EndsWith(numberEnd))
                || (upper.Length >= 3 && s.Number!.Contains(upper))
                || (article.Length > 0 && byArticle.Contains(s.Id))
                || (s.CustomerId != null && customers.Contains(s.CustomerId.Value)));
        }

        var rows = await sales.OrderByDescending(s => s.PostedAtUtc).ThenByDescending(s => s.Number).Take(MaxMatches)
            .Select(s => new
            {
                s.Id,
                s.Number,
                s.PostedAtUtc,
                s.GrandTotal,
                Customer = db.Customers.IgnoreQueryFilters().Where(c => c.Id == s.CustomerId).Select(c => new { c.Name, c.Phone }).FirstOrDefault(),
                Cashier = db.Users.Where(u => u.Id == s.CashierUserId).Select(u => u.DisplayName).FirstOrDefault(),
                Pieces = db.SaleLines.Where(l => l.SaleId == s.Id).Sum(l => l.Quantity),
            })
            .ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.Id).ToList();
        var returned = await ReturnedPiecesAsync(db, ids, cancellationToken);
        return [.. rows.Select(r => new ReturnSaleMatch(r.Id, r.Number!, r.PostedAtUtc!.Value, r.Customer?.Name, r.Customer?.Phone, r.Pieces,
            returned.GetValueOrDefault(r.Id), r.GrandTotal, r.Cashier ?? string.Empty))];
    }

    /// <summary>A sale with what is left to return, its payments and what the return policy says about it.</summary>
    public async Task<ReturnableSale> GetSaleAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        DemandDesk();
        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var policy = await SystemSettingsService.ReadReturnPolicyAsync(db, cancellationToken);
        var sale = await PostedSaleAsync(db, context, saleId, cancellationToken);
        return await ReturnableAsync(db, sale, policy, cancellationToken);
    }

    // ------------------------------------------------------------------ return and exchange

    /// <summary>Takes pieces back and pays their value back (or puts it on the customer's account), in one transaction.</summary>
    public async Task<ReturnResult> ReturnAsync(ReturnRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesReturn, cancellationToken);
        if (await ExistingAsync(db, request.IdempotencyKey, cancellationToken) is { } done)
        {
            return done;
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var plan = await PlanAsync(db, context, request.SaleId, request.Lines, exchange: false, cancellationToken);
        var rest = plan.Value - plan.PointsBackValue;
        if (request.RefundMethodId is null && (rest > 0 || plan.PointsBack == 0))
        {
            throw new AppValidationException("Choose how the money is paid back.");
        }

        // Nothing is left to pay back when points had paid for all of it.
        var refund = rest == 0 && plan.PointsBack > 0
            ? null
            : await RefundAsync(db, context, plan, rest, request.RefundMethodId, request.RefundReference, request.CustomerId, cancellationToken);
        await ShiftService.ShiftForTillAsync(db, (await SaleService.TillAsync(db, context.Branch, cancellationToken)).Counter, cancellationToken);
        var approval = await ApprovalAsync(db, actor, plan, refund, exchange: false, request.Approval, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The same request sent twice at once waited here for the first one: that one stands.
        if (await ExistingAsync(db, request.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var now = Now;
        SaleReturn saleReturn;
        try
        {
            saleReturn = await PostReturnAsync(db, actor, context, plan, refund, approval, exchangeCredit: 0, request.IdempotencyKey, request.Notes, now, cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            if (await ExistingAsync(dbFactory, request.IdempotencyKey, cancellationToken) is { } first)
            {
                logger.LogInformation(ex, "Return {Key} was already recorded", request.IdempotencyKey);
                return first;
            }

            throw;
        }

        AuditTrail.Record(db, now, actor.Session, AuditActions.SaleReturned, nameof(SaleReturn), saleReturn.Id.ToString(),
            $"{saleReturn.Number} for {plan.Sale.Number}: {Pieces(plan.Pieces)} worth {Rs(plan.Value)}"
            + (refund is null ? string.Empty
                : $", {(plan.PointsBack == 0 ? string.Empty : $"{Rs(refund.Amount)} ")}"
                  + (refund.Method.Kind == PaymentKind.CustomerAccount ? $"put on the account of {refund.Customer!.Name}" : $"paid back by {refund.Method.Name}"))
            + (plan.PointsBack == 0 ? string.Empty : $", {LoyaltyPosting.Points(plan.PointsBack)} given back")
            + (plan.PointsTakenBack == 0 ? string.Empty : $", {LoyaltyPosting.Points(plan.PointsTakenBack)} taken back")
            + Approved(approval) + ".")
            .With(newValues: AuditValues.Of(("Return", saleReturn.Number), ("Sale", plan.Sale.Number), ("Pairs", plan.Pieces), ("Value", plan.Value),
                    ("Refund", refund?.Amount), ("Refund by", refund?.Method.Name)),
                reason: string.Join("; ", request.Lines.Select(l => l.Reason).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct().DefaultIfEmpty(request.Notes ?? string.Empty)),
                approvedByUserId: approval?.ApprovedByUserId, approvedBy: approval?.ApprovedByName);
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} posted return {Number} for {Sale} ({Value})", actor.Session.Username, saleReturn.Number, plan.Sale.Number, plan.Value);
        return new ReturnResult(saleReturn.Id, saleReturn.Number!, plan.Pieces, plan.Value, saleReturn.RefundPaid, refund?.Method.Name, 0, null, null, null, 0, 0, 0,
            AlreadyRecorded: false)
        {
            PointsBack = plan.PointsBack,
            PointsBackValue = plan.PointsBackValue,
            PointsTakenBack = plan.PointsTakenBack,
        };
    }

    /// <summary>
    /// Exchanges returned pieces for new items in one transaction: the return, the new sale (its stock checked and
    /// taken), the payment of any extra or the refund of the difference, both journal entries and the link.
    /// </summary>
    public async Task<ReturnResult> ExchangeAsync(ExchangeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.NewSale);
        CheckKey(request.IdempotencyKey);
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.SalesExchange, cancellationToken);
        userContext.Demand(Permissions.SalesCreate);
        if (await ExistingAsync(db, request.IdempotencyKey, cancellationToken) is { } done)
        {
            return done;
        }

        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var plan = await PlanAsync(db, context, request.SaleId, request.Lines, exchange: true, cancellationToken);
        if (request.NewSale.Lines is not { Count: > 0 })
        {
            throw new AppValidationException("Choose the new items the customer takes.");
        }

        // The new items count for the same salesperson, unless they left or moved to another shop.
        var salesperson = plan.Sale.SalespersonEmployeeId is { } soldBy && await Employees.CommissionPosting.Salespeople(db, context.Branch.Id).AnyAsync(e => e.Id == soldBy, cancellationToken)
            ? soldBy
            : (Guid?)null;
        var newSale = request.NewSale with
        {
            IdempotencyKey = SaleKeyFor(request.IdempotencyKey),
            CustomerId = request.NewSale.CustomerId ?? plan.Sale.CustomerId,
            SalespersonId = request.NewSale.SalespersonId ?? salesperson,
        };

        // A piece exchanged for another size or colour of the same article keeps the price that was paid.
        var returned = new SaleService.ReturnedPieces(plan.Sale.Number!, [.. plan.Lines.SelectMany(l =>
            ReturnableLine.PiecesOf(l.SaleLine.NetAmount, l.SaleLine.Quantity, l.Before.Amount, l.Before.Quantity, l.Quantity)
                .Select(paid => (l.Variant.ProductId, l.SaleLine.UnitPrice, paid)))]);
        var newTotal = await saleService.TotalAsync(db, context, newSale, returned, cancellationToken);
        var credit = Math.Min(plan.Value, newTotal);
        var back = plan.Value - credit;
        if (back == 0 && newSale.Payments.Sum(p => p.Amount) > 0 && newTotal - credit == 0)
        {
            throw new AppValidationException("The returned items already pay for the new items: remove the payment.");
        }

        var refund = back > 0
            ? await RefundAsync(db, context, plan, back, request.RefundMethodId
                ?? throw new AppValidationException($"The new items cost {Rs(back)} less. Choose how the difference is paid back."),
                request.RefundReference, newSale.CustomerId, cancellationToken)
            : null;
        await ShiftService.ShiftForTillAsync(db, (await SaleService.TillAsync(db, context.Branch, cancellationToken)).Counter, cancellationToken);
        var approval = await ApprovalAsync(db, actor, plan, refund, exchange: true, request.Approval, cancellationToken);
        var prepared = await saleService.PrepareAsync(db, actor, context, newSale, credit, cancellationToken, returned);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The same request sent twice at once waited here for the first one: that one stands.
        if (await ExistingAsync(db, request.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var now = Now;
        SaleReturn saleReturn;
        SaleService.PostedSale posted;
        Exchange exchange;
        try
        {
            saleReturn = await PostReturnAsync(db, actor, context, plan, refund, approval, credit, request.IdempotencyKey, request.Notes, now, cancellationToken);

            // The returned pieces are in stock (and saved) before the new items are taken out, so the costs are right.
            await StockService.SaveAsync(db, cancellationToken);
            var exchangeNumber = await DocumentNumbers.NextAsync(db, context.Branch, DocumentType.Exchange, cancellationToken);
            posted = await saleService.PostAsync(db, actor, context, prepared, now, exchangeNumber, cancellationToken);
            exchange = Guard.Domain(() =>
            {
                var created = new Exchange(context.Branch.Id, saleReturn.Id, posted.Sale.Id, Today);
                created.SetDifference(posted.Sale.GrandTotal, plan.Value);
                return created;
            });
            db.Exchanges.Add(exchange);
            await db.SaveChangesAsync(cancellationToken);
            Guard.Domain(() => exchange.Post(exchangeNumber, now, actor.User.Id));
        }
        catch (DbUpdateException ex)
        {
            if (await ExistingAsync(dbFactory, request.IdempotencyKey, cancellationToken) is { } first)
            {
                logger.LogInformation(ex, "Exchange {Key} was already recorded", request.IdempotencyKey);
                return first;
            }

            throw;
        }

        var paid = posted.Sale.AmountPaid - posted.Sale.ChangeGiven - credit;
        AuditTrail.Record(db, now, actor.Session, AuditActions.ExchangeCompleted, nameof(Exchange), exchange.Id.ToString(),
            $"{exchange.Number}: {Pieces(plan.Pieces)} of {plan.Sale.Number} worth {Rs(plan.Value)} ({saleReturn.Number}) exchanged for "
            + $"{Pieces(posted.Pieces)} worth {Rs(posted.Sale.GrandTotal)} ({posted.Number})"
            + (exchange.DifferenceAmount > 0 ? $", customer paid {Rs(exchange.DifferenceAmount)}" : string.Empty)
            + (refund is null ? string.Empty
                : refund.Method.Kind == PaymentKind.CustomerAccount ? $", {Rs(back)} put on the account of {refund.Customer!.Name}"
                : $", {Rs(back)} paid back by {refund.Method.Name}")
            + Approved(approval) + ".")
            .With(newValues: AuditValues.Of(("Exchange", exchange.Number), ("Return", saleReturn.Number), ("New sale", posted.Number),
                    ("Returned value", plan.Value), ("New sale total", posted.Sale.GrandTotal)),
                reason: approval?.Reason, approvedByUserId: approval?.ApprovedByUserId, approvedBy: approval?.ApprovedByName);
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} posted exchange {Number} ({Return} → {Sale})", actor.Session.Username, exchange.Number, saleReturn.Number, posted.Number);
        return new ReturnResult(saleReturn.Id, saleReturn.Number!, plan.Pieces, plan.Value, saleReturn.RefundPaid, refund?.Method.Name, credit, posted.Sale.Id,
            posted.Number, exchange.Number, posted.Sale.GrandTotal, Math.Max(paid, 0), posted.Sale.ChangeGiven, AlreadyRecorded: false)
        {
            PointsTakenBack = plan.PointsTakenBack,
        };
    }

    // ------------------------------------------------------------------ receipts and history

    /// <summary>
    /// The return or exchange receipt. Printing it again (<paramref name="again"/>) is allowed to its cashier for
    /// 15 minutes, otherwise with "Reprint invoice"; every copy printed again is audited.
    /// </summary>
    public async Task<ReturnReceiptData> GetReceiptAsync(Guid returnId, bool again, CancellationToken cancellationToken = default)
    {
        var session = DemandDesk();
        await using var db = dbFactory.CreateDbContext();
        var saleReturn = await db.SaleReturns.AsNoTracking().Include(r => r.Lines).SingleOrDefaultAsync(r => r.Id == returnId, cancellationToken)
            ?? throw new NotFoundException("The return no longer exists.");
        if (saleReturn.Status != DocumentStatus.Posted)
        {
            throw new NotFoundException("The return no longer exists.");
        }

        if (again)
        {
            var own = saleReturn.CashierUserId == session.UserId && Now - saleReturn.PostedAtUtc!.Value <= OwnReceiptWindow;
            if (!own && !session.HasPermission(Permissions.SalesReprint))
            {
                userContext.Demand(Permissions.SalesReprint);
            }

            AuditTrail.Record(db, Now, session, AuditActions.ReturnReceiptPrinted, nameof(SaleReturn), saleReturn.Id.ToString(),
                $"Receipt {saleReturn.Number} printed again.");
            await db.SaveChangesAsync(cancellationToken);
        }

        return await ReceiptAsync(db, saleReturn, again, cancellationToken);
    }

    /// <summary>
    /// Refund history and the returns report. Without "View all sales" a person sees only their own returns of today;
    /// the cost of the returned pieces only with "View purchase costs" or "View profit".
    /// </summary>
    public async Task<ReturnReport> GetReturnsAsync(ReturnQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var session = DemandDesk();
        var all = session.HasPermission(Permissions.SalesViewAll);
        var from = all ? query.From ?? Today.AddDays(-30) : Today;
        var to = all ? query.To ?? Today : Today;
        if (from > to)
        {
            throw new AppValidationException("The first date must be before the last date.");
        }

        await using var db = dbFactory.CreateDbContext();
        var context = await BranchContext.GetAsync(db, tracking: false, cancellationToken);
        var returns = db.SaleReturns.AsNoTracking()
            .Where(r => r.BranchId == context.Branch.Id && r.Status == DocumentStatus.Posted && r.BusinessDate >= from && r.BusinessDate <= to);
        if (!all)
        {
            returns = returns.Where(r => r.CashierUserId == session.UserId);
        }

        var search = (query.Search ?? string.Empty).Trim().ToUpperInvariant();
        if (search.Length > 0)
        {
#pragma warning disable CA1862 // EF Core translates ToUpper() to SQL; a comparison type cannot be translated
            returns = returns.Where(r => r.Number!.Contains(search)
                || db.Sales.Any(s => s.Id == r.OriginalSaleId && s.Number!.Contains(search))
                || db.Customers.IgnoreQueryFilters().Any(c => c.Id == r.CustomerId && (c.Name.ToUpper().Contains(search) || (c.Phone != null && c.Phone.Contains(search)))));
#pragma warning restore CA1862
        }

        var list = await returns.Include(r => r.Lines).OrderByDescending(r => r.PostedAtUtc).ThenByDescending(r => r.Number).Take(Math.Clamp(query.Take, 1, 2000)).ToListAsync(cancellationToken);
        var ids = list.Select(r => r.Id).ToList();
        var saleIds = list.Select(r => r.OriginalSaleId).Distinct().ToList();
        var saleNumbers = await db.Sales.AsNoTracking().Where(s => saleIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Number!, cancellationToken);
        var exchanges = await db.Exchanges.AsNoTracking().Where(e => ids.Contains(e.SaleReturnId))
            .Select(e => new { e.SaleReturnId, e.Number, NewSale = db.Sales.Where(s => s.Id == e.NewSaleId).Select(s => s.Number).FirstOrDefault() })
            .ToDictionaryAsync(e => e.SaleReturnId, cancellationToken);
        var customerIds = list.Where(r => r.CustomerId != null).Select(r => r.CustomerId!.Value).Distinct().ToList();
        var customers = await db.Customers.AsNoTracking().IgnoreQueryFilters().Where(c => customerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var userIds = list.Select(r => r.CashierUserId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var approvalIds = list.Where(r => r.ApprovalId != null).Select(r => r.ApprovalId!.Value).ToList();
        var approvals = await db.ManagerApprovals.AsNoTracking().Where(a => approvalIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.ApprovedByName, cancellationToken);
        var methodIds = list.Where(r => r.RefundPaymentMethodId != null).Select(r => r.RefundPaymentMethodId!.Value).Distinct().ToList();
        var methods = await db.PaymentMethods.AsNoTracking().IgnoreQueryFilters().Where(m => methodIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var variants = await InventoryPoster.VariantInfoAsync(db, [.. list.SelectMany(r => r.Lines).Select(l => l.ProductVariantId).Distinct()], cancellationToken);

        string How(SaleReturn r) => r.RefundMethod switch
        {
            RefundMethod.Exchange => "Exchange",
            _ when r.PointsBack > 0 && r.RefundPaid == 0 => "Loyalty points",
            _ when r.RefundPaymentMethodId is { } id && exchanges.ContainsKey(r.Id) => $"Exchange + {methods.GetValueOrDefault(id, "refund")}",
            RefundMethod.StoreCredit => "Customer credit",
            _ => r.RefundPaymentMethodId is { } id ? methods.GetValueOrDefault(id, r.RefundMethod.ToString()) : r.RefundMethod.ToString(),
        };

        var items = list.Select(r => new ReturnListItem(r.Id, r.Number!, r.PostedAtUtc!.Value, saleNumbers.GetValueOrDefault(r.OriginalSaleId, string.Empty),
                exchanges.GetValueOrDefault(r.Id)?.Number, exchanges.GetValueOrDefault(r.Id)?.NewSale,
                r.CustomerId is { } c ? customers.GetValueOrDefault(c) : null, users.GetValueOrDefault(r.CashierUserId, string.Empty),
                r.Lines.Sum(l => l.Quantity), r.RefundTotal, r.RefundPaid, r.ExchangeCredit, How(r),
                string.Join(", ", r.Lines.Select(l => l.Reason).Where(x => !string.IsNullOrEmpty(x)).Distinct()),
                r.ApprovalId is { } a ? approvals.GetValueOrDefault(a) : null))
            .ToList();
        var lines = list.SelectMany(r => r.Lines.Select(l => (Return: r, Line: l))).ToList();
        var soldPieces = await db.Sales.AsNoTracking()
            .Where(s => s.BranchId == context.Branch.Id && s.Status == DocumentStatus.Posted && s.BusinessDate >= from
                && s.BusinessDate <= to && (all || s.CashierUserId == session.UserId))
            .Join(db.SaleLines.AsNoTracking(), s => s.Id, l => l.SaleId, (_, l) => l)
            .SumAsync(l => (int?)l.Quantity, cancellationToken) ?? 0;
        var pieces = items.Sum(i => i.Pieces);
        var canSeeCost = session.HasPermission(Permissions.DashboardPurchaseCosts) || session.HasPermission(Permissions.AccountsViewProfit);
        return new ReturnReport(
            items,
            OnlyOwnToday: !all,
            Count: items.Count,
            Exchanges: items.Count(i => i.ExchangeNumber is not null),
            Pieces: pieces,
            Value: items.Sum(i => i.Value),
            RefundedMoney: list.Where(r => r.RefundMethod is RefundMethod.Cash or RefundMethod.OriginalPayment).Sum(r => r.RefundPaid),
            RefundedToAccounts: list.Where(r => r.RefundMethod == RefundMethod.StoreCredit).Sum(r => r.RefundPaid),
            ExchangedValue: items.Sum(i => i.ExchangeCredit),
            ReturnRatePercent: soldPieces == 0 ? null : Math.Round(pieces * 100m / soldPieces, 1),
            CostReturned: canSeeCost ? lines.Sum(x => Money.Round(x.Line.Quantity * x.Line.UnitCost)) : null,
            ByRefund: [.. list.GroupBy(How).Select(g => new ReturnTotal(g.Key, g.Count(), g.Sum(r => r.Lines.Sum(l => l.Quantity)), g.Sum(r => r.RefundTotal)))
                .OrderByDescending(t => t.Amount)],
            ByReason: [.. lines.GroupBy(x => string.IsNullOrEmpty(x.Line.Reason) ? "Not given" : x.Line.Reason!)
                .Select(g => new ReturnTotal(g.Key, g.Count(), g.Sum(x => x.Line.Quantity), g.Sum(x => x.Line.RefundAmount))).OrderByDescending(t => t.Pieces)],
            ByCondition: [.. lines.GroupBy(x => x.Line.Condition)
                .Select(g => new ReturnTotal(ConditionText(g.Key), g.Count(), g.Sum(x => x.Line.Quantity), g.Sum(x => x.Line.RefundAmount))).OrderByDescending(t => t.Pieces)],
            ByArticle: [.. lines.GroupBy(x => variants.TryGetValue(x.Line.ProductVariantId, out var v) ? $"{v.ArticleNumber} {v.ProductName}" : "Unknown article")
                .Select(g => new ReturnTotal(g.Key, g.Count(), g.Sum(x => x.Line.Quantity), g.Sum(x => x.Line.RefundAmount))).OrderByDescending(t => t.Pieces).Take(20)]);
    }

    public static string ConditionText(ReturnCondition condition) => condition switch
    {
        ReturnCondition.Damaged => "Damaged",
        ReturnCondition.Defective => "Faulty",
        _ => "Resellable",
    };

    // ------------------------------------------------------------------ planning

    /// <summary>The pieces to return, checked against the sale, with their value, tax and cost.</summary>
    private sealed record PlannedLine(SaleLine SaleLine, VariantInfo Variant, int Quantity, decimal Value, decimal Tax, ReturnCondition Condition, string Reason,
        Guid WarehouseId, Returned Before);

    private sealed record ReturnPlan(Sale Sale, Customer? SaleCustomer, ReturnPolicy Policy, Warehouse Warehouse, Warehouse DamagedLocation,
        IReadOnlyList<PlannedLine> Lines, int DaysSinceSale, decimal MoneyRefundable, IReadOnlyDictionary<Guid, int> ReturnedBefore)
    {
        /// <summary>Used points given back (none in an exchange: there the value pays for the new items).</summary>
        public int PointsBack { get; init; }

        /// <summary>What those points had paid.</summary>
        public decimal PointsBackValue { get; init; }

        /// <summary>Points the returned items had earned.</summary>
        public int PointsTakenBack { get; init; }

        public decimal Value => Lines.Sum(l => l.Value);
        public decimal Tax => Lines.Sum(l => l.Tax);
        public int Pieces => Lines.Sum(l => l.Quantity);
    }

    /// <summary>How <paramref name="Amount"/> goes back to the customer.</summary>
    private sealed record Refund(PaymentMethod Method, string AccountCode, Customer? Customer, string? Reference, RefundMethod Kind, decimal Amount);

    private async Task<ReturnPlan> PlanAsync(IAppDbContext db, BranchContext context, Guid saleId, IReadOnlyList<ReturnLineInput>? lines, bool exchange,
        CancellationToken cancellationToken)
    {
        if (lines is not { Count: > 0 } || lines.All(l => l.Quantity == 0))
        {
            throw new AppValidationException(exchange ? "Choose the item the customer brings back." : "Choose the items the customer brings back.");
        }

        if (lines.Count > MaxLines)
        {
            throw new AppValidationException($"A return can have at most {MaxLines} items.");
        }

        if (lines.GroupBy(l => l.SaleLineId).Any(g => g.Count() > 1))
        {
            throw new AppValidationException("Each sold item can be chosen once.");
        }

        var policy = await SystemSettingsService.ReadReturnPolicyAsync(db, cancellationToken);
        var sale = await PostedSaleAsync(db, context, saleId, cancellationToken);
        var customer = sale.CustomerId is { } customerId
            ? await db.Customers.AsNoTracking().IgnoreQueryFilters().SingleOrDefaultAsync(c => c.Id == customerId, cancellationToken)
            : null;
        var (_, warehouse) = await SaleService.TillAsync(db, context.Branch, cancellationToken);
        var damaged = await DamagedLocationAsync(db, policy, warehouse, cancellationToken);
        var returned = await ReturnedLinesAsync(db, sale.Id, cancellationToken);
        var variants = await InventoryPoster.VariantInfoAsync(db, [.. sale.Lines.Select(l => l.ProductVariantId)], cancellationToken);
        var planned = new List<PlannedLine>();
        foreach (var input in lines.Where(l => l.Quantity != 0))
        {
            var saleLine = sale.Lines.FirstOrDefault(l => l.Id == input.SaleLineId)
                ?? throw new AppValidationException("An item chosen is not on this sale. Open the sale again.");
            var variant = variants[saleLine.ProductVariantId];
            var before = returned.GetValueOrDefault(saleLine.Id);
            if (input.Quantity < 0 || input.Quantity > saleLine.Quantity - before.Quantity)
            {
                throw new AppValidationException(saleLine.Quantity == before.Quantity
                    ? $"{variant.Describe()} was already returned in full."
                    : $"Only {Pieces(saleLine.Quantity - before.Quantity)} of {variant.Describe()} can still be returned ({Pieces(saleLine.Quantity)} sold, {before.Quantity} returned).");
            }

            if (!Enum.IsDefined(input.Condition))
            {
                throw new AppValidationException($"Choose the condition of {variant.Describe()}.");
            }

            var reason = (input.Reason ?? string.Empty).Trim();
            if (reason.Length == 0)
            {
                throw new AppValidationException($"Choose why {variant.Describe()} is brought back.");
            }

            var value = SaleReturnLine.Share(saleLine.NetAmount, saleLine.Quantity, before.Amount, before.Quantity, input.Quantity);
            var tax = Math.Min(SaleReturnLine.Share(saleLine.TaxAmount, saleLine.Quantity, before.Tax, before.Quantity, input.Quantity), value);
            planned.Add(new PlannedLine(saleLine, variant, input.Quantity, value, tax, input.Condition,
                PurchaseText.Truncate(reason, SaleReturnLine.ReasonMaxLength), input.Condition == ReturnCondition.Resellable ? warehouse.Id : damaged.Id, before));
        }

        var days = Today.DayNumber - sale.BusinessDate.DayNumber;
        var moneyRefundable = await MoneyRefundableAsync(db, sale, cancellationToken);
        var total = planned.Sum(p => p.Value);
        var points = await LoyaltyPosting.OfSaleAsync(db, sale.Id, sale.GrandTotal, returned.Values.Sum(r => r.Amount), Today, cancellationToken);
        var (back, backValue) = exchange ? (0, 0m) : points.Back(total);
        return new ReturnPlan(sale, customer, policy, warehouse, damaged, planned, days, moneyRefundable,
            returned.ToDictionary(r => r.Key, r => r.Value.Quantity))
        {
            PointsBack = back,
            PointsBackValue = backValue,
            PointsTakenBack = points.TakenBack(total),
        };
    }

    /// <summary>The way the value goes back, checked against the policy and what was paid in money.</summary>
    private static async Task<Refund> RefundAsync(IAppDbContext db, BranchContext context, ReturnPlan plan, decimal amount, Guid? methodId, string? reference,
        Guid? customerId, CancellationToken cancellationToken)
    {
        var method = methodId is { } id
            ? await db.PaymentMethods.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id && m.OrganizationId == context.Organization.Id, cancellationToken)
            : null;
        if (method is null || !method.IsActive || !IsRefundKind(method.Kind) || method.UsedFor is not (PaymentUse.Sales or PaymentUse.Both))
        {
            throw new AppValidationException("Choose how the money is paid back.");
        }

        var text = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        if (text?.Length > SaleReturn.ReferenceMaxLength)
        {
            throw new AppValidationException($"The reference can have at most {SaleReturn.ReferenceMaxLength} characters.");
        }

        if (method.Kind == PaymentKind.Card && SalePayment.LooksLikeCardNumber(text))
        {
            throw new AppValidationException("Do not type the card number. Type only the slip or approval number from the card machine.");
        }

        var codes = method.AccountId is { } accountId
            ? await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Code).FirstOrDefaultAsync(cancellationToken)
            : null;
        var account = codes ?? SaleService.DefaultAccount(method.Kind);
        if (method.Kind == PaymentKind.CustomerAccount)
        {
            var id2 = plan.Sale.CustomerId ?? customerId
                ?? throw new AppValidationException("Choose the customer whose account receives the credit (F3), or pay the money back another way.");
            var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id2 && c.OrganizationId == context.Organization.Id, cancellationToken)
                ?? throw new AppValidationException("The customer no longer exists. Choose the customer again.");
            if (!customer.IsActive)
            {
                throw new AppValidationException($"{customer.Name} is switched off and cannot receive credit.");
            }

            return new Refund(method, account, customer, text, RefundMethod.StoreCredit, amount);
        }

        if (!plan.Policy.MoneyRefunds)
        {
            throw new AppValidationException("The shop gives no money back for returns: exchange the items or put the value on the customer's account.");
        }

        if (method.RequiresReference && text is null)
        {
            throw new AppValidationException($"Type the {method.Name} transaction number of the refund.");
        }

        if (amount > plan.MoneyRefundable)
        {
            throw new AppValidationException(plan.MoneyRefundable == 0
                ? $"Nothing of {plan.Sale.Number} was paid in money (it was on credit, a gift card or points): put the value on the customer's account."
                : $"Only {Rs(plan.MoneyRefundable)} of {plan.Sale.Number} can still be paid back in money; the rest was paid on credit, with a gift card or with points. "
                  + "Put it on the customer's account.");
        }

        return new Refund(method, account, plan.SaleCustomer, text, method.Kind == PaymentKind.Cash ? RefundMethod.Cash : RefundMethod.OriginalPayment, amount);
    }

    /// <summary>
    /// Refunds above the shop's limit and returns outside the period need "Approve refund" (the person themselves or
    /// a manager with username and password). Returns null when nothing needs approving.
    /// </summary>
    private async Task<ManagerApproval?> ApprovalAsync(IAppDbContext db, Actor actor, ReturnPlan plan, Refund? refund, bool exchange,
        ManagerApprovalRequest? approval, CancellationToken cancellationToken)
    {
        var reasons = new List<string>();
        var period = exchange ? plan.Policy.ExchangeDays : plan.Policy.ReturnDays;
        if (period is { } days && plan.DaysSinceSale > days)
        {
            reasons.Add($"{plan.Sale.Number} was sold {plan.DaysSinceSale} days ago; the shop takes {(exchange ? "exchanges" : "returns")} within {days} days.");
        }

        if (refund is not null && refund.Amount > plan.Policy.RefundApprovalLimit)
        {
            reasons.Add(plan.Policy.RefundApprovalLimit == 0
                ? $"Every refund needs approval ({Rs(refund.Amount)})."
                : $"Refunds above {Rs(plan.Policy.RefundApprovalLimit)} need approval ({Rs(refund.Amount)}).");
        }

        if (reasons.Count == 0 || actor.Permissions.Contains(Permissions.SalesApproveRefund))
        {
            return null;
        }

        if (approval is null)
        {
            throw new ManagerApprovalRequiredException(string.Join(" ", reasons) + " Ask a manager to approve.", Permissions.SalesApproveRefund);
        }

        var outcome = await ManagerApprovals.VerifyAsync(db, passwordHasher, Now,
            approval with
            {
                Permission = Permissions.SalesApproveRefund,
                Action = exchange ? "Exchange" : "Refund",
                EntityType = nameof(Sale),
                EntityId = plan.Sale.Id.ToString(),
            },
            actor.User.Id, $"{actor.User.DisplayName} ({actor.User.Username})", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return outcome.Approval ?? throw new AppValidationException(outcome.Error!);
    }

    // ------------------------------------------------------------------ posting

    private async Task<SaleReturn> PostReturnAsync(IAppDbContext db, Actor actor, BranchContext context, ReturnPlan plan, Refund? refund, ManagerApproval? approval,
        decimal exchangeCredit, Guid key, string? notes, DateTime now, CancellationToken cancellationToken)
    {
        // Inside the transaction (transactions run one after another): a return posted on another computer since the screen
        // opened must not let the same pieces be returned twice.
        var returnedNow = await ReturnedLinesAsync(db, plan.Sale.Id, cancellationToken);
        if (plan.Lines.Any(l => returnedNow.GetValueOrDefault(l.SaleLine.Id).Quantity != plan.ReturnedBefore.GetValueOrDefault(l.SaleLine.Id)))
        {
            throw new AppValidationException($"Items of {plan.Sale.Number} were returned on another computer just now. Open the sale again.");
        }

        var text = string.IsNullOrWhiteSpace(notes) ? null : PurchaseText.Truncate(notes.Trim(), SaleReturn.ReasonMaxLength);
        var (counter, _) = await SaleService.TillAsync(db, context.Branch, cancellationToken);
        var shiftId = await ShiftService.ShiftForTillAsync(db, counter, cancellationToken);
        if (shiftId is { } shift && refund is { Kind: RefundMethod.Cash })
        {
            await ShiftService.EnsureDrawerCashAsync(db, shift, refund.Amount, cancellationToken);
        }

        var saleReturn = Guard.Domain(() =>
        {
            var created = new SaleReturn(context.Branch.Id, plan.Warehouse.Id, plan.Sale.Id, shiftId, actor.User.Id, key, Today, text);
            created.SetCustomer(refund?.Customer?.Id ?? plan.Sale.CustomerId);
            foreach (var line in plan.Lines)
            {
                created.AddLine(line.SaleLine.Id, line.Variant.Id, line.Quantity, line.Value, line.Tax, line.SaleLine.UnitCost, line.Condition, line.Reason, line.WarehouseId);
            }

            created.SetPointsBack(plan.PointsBack, plan.PointsBackValue);
            created.SetRefund(exchangeCredit, refund?.Kind ?? (plan.PointsBack > 0 ? RefundMethod.OriginalPayment : RefundMethod.Exchange), refund?.Method.Id, refund?.Reference);
            created.SetApproval(approval?.Id);
            return created;
        });
        db.SaleReturns.Add(saleReturn);
        await Receipts.ReceiptSnapshots.AddAsync(db, ReceiptDocumentKind.Return, saleReturn.Id, saleReturn.BranchId, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var number = await DocumentNumbers.NextAsync(db, context.Branch, DocumentType.SaleReturn, cancellationToken);
        var stockContext = new StockPostingContext(DocumentType.SaleReturn, saleReturn.Id, number, actor.User.Id, approval?.ApprovedByUserId, now,
            saleReturn.BusinessDate);
        var posted = await InventoryPoster.PostAsync(db, stockContext,
            [.. saleReturn.Lines.Select(l => new StockChange(l.StockWarehouseId, l.ProductVariantId, l.Restock ? StockState.Good : StockState.Damaged,
                InventoryTransactionType.SaleReturn, l.Quantity)
            {
                UnitCost = l.UnitCost,
                LineId = l.Id,
                Reason = PurchaseText.Truncate($"Returned from {plan.Sale.Number}: {l.Reason} ({ConditionText(l.Condition).ToLowerInvariant()})",
                    InventoryTransaction.ReasonMaxLength),
            })],
            cancellationToken);
        var costs = await SaleService.CostByAccountAsync(db, posted, cancellationToken);
        if (costs.TryGetValue(SystemAccounts.AccessoriesCostOfSales, out var accessories) && !await SoldAsAccessoriesAsync(db, plan.Sale.Id, cancellationToken))
        {
            // The sale was posted before the category counted as accessories: its cost goes back where it was.
            costs = new Dictionary<string, decimal>(StringComparer.Ordinal)
            {
                [SystemAccounts.CostOfGoodsSold] = costs.GetValueOrDefault(SystemAccounts.CostOfGoodsSold) + accessories,
            };
        }

        // Sales returns 4100 takes the value back out of sales; the tax part comes back from Sales tax payable; the
        // value goes to the exchange credit (new items) and to the way of paying back; the pieces come back into
        // Inventory at the cost recorded on the sale.
        var journalLines = new List<InventoryJournalLine>
        {
            new(SystemAccounts.SalesReturns, SystemAccounts.ExchangeCredit, saleReturn.ExchangeCredit),
            new(SystemAccounts.SalesTax, SystemAccounts.SalesReturns, saleReturn.TaxTotal),
        };
        journalLines.AddRange(costs.Select(c => new InventoryJournalLine(SystemAccounts.Inventory, c.Key, c.Value)));
        if (refund is not null)
        {
            journalLines.Insert(1, new InventoryJournalLine(SystemAccounts.SalesReturns, refund.AccountCode, saleReturn.RefundPaid));
        }

        await Employees.CommissionPosting.TakeBackAsync(db, saleReturn, actor.User.Id, now, cancellationToken);
        journalLines.AddRange(await PointsAsync(db, context, plan, saleReturn, actor.User.Id, now, cancellationToken));
        var customerName = refund?.Customer?.Name ?? plan.SaleCustomer?.Name;
        var journal = await InventoryJournal.PostAsync(db, context.Branch.Id, saleReturn.BusinessDate,
            $"{number}: return of {plan.Sale.Number}" + (customerName is null ? string.Empty : $" by {customerName}"),
            DocumentType.SaleReturn, saleReturn.Id, journalLines, now, actor.User.Id, cancellationToken);
        logger.LogDebug("Return {Number} posted journal {Journal}", number, journal);
        Guard.Domain(() => saleReturn.Post(number, now, actor.User.Id));
        await Tax.FbrQueue.AddAsync(db, context.Branch.Id, Domain.Tax.FbrDocumentKind.Return, saleReturn.Id, number, saleReturn.RefundTotal, saleReturn.TaxTotal, now,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return saleReturn;
    }

    /// <summary>
    /// Takes back the points the returned items had earned and gives back those that had paid for them. Returns the
    /// journal lines: the value the points had paid leaves the returns; points are owed at what a point is worth now, and
    /// a difference is a cost of the loyalty programme.
    /// </summary>
    private async Task<List<InventoryJournalLine>> PointsAsync(IAppDbContext db, BranchContext context, ReturnPlan plan, SaleReturn saleReturn, Guid userId, DateTime now,
        CancellationToken cancellationToken)
    {
        if (plan.Sale.CustomerId is not { } customerId || (plan.PointsBack == 0 && plan.PointsTakenBack == 0))
        {
            return [];
        }

        var settings = await LoyaltyPosting.ReadAsync(db, cancellationToken);
        var customer = await LoyaltyPosting.LockAsync(db, context.Branch.Id, customerId, settings, Today, now.AddMilliseconds(-1), userId, cancellationToken);
        if (plan.PointsBack > 0)
        {
            db.LoyaltyTransactions.Add(Guard.Domain(() => customer.RecordPoints(LoyaltyTransactionType.GivenBack, plan.PointsBack, now.AddMilliseconds(-1),
                LoyaltyMath.ExpiresOn(Today, settings.ExpiryMonths), plan.Sale.Id, saleReturn.Id, userId, null)));
        }

        if (plan.PointsTakenBack > 0)
        {
            // Before the points of the new sale of an exchange, which is posted at the same moment.
            db.LoyaltyTransactions.Add(Guard.Domain(() => customer.RecordPoints(LoyaltyTransactionType.Reversed, -plan.PointsTakenBack, now, null,
                plan.Sale.Id, saleReturn.Id, userId, null)));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new AppValidationException($"The points of {customer.Name} were changed on another computer at the same moment. Nothing was saved: try again.", ex);
        }

        return
        [
            new(SystemAccounts.SalesReturns, SystemAccounts.LoyaltyPoints, plan.PointsBackValue),
            new(SystemAccounts.LoyaltyCost, SystemAccounts.LoyaltyPoints, (plan.PointsBack * settings.PointValue) - plan.PointsBackValue),
            new(SystemAccounts.LoyaltyPoints, SystemAccounts.LoyaltyCost, plan.PointsTakenBack * settings.PointValue),
        ];
    }

    // ------------------------------------------------------------------ helpers

    private AuthenticatedUser DemandDesk()
    {
        var session = userContext.DemandAuthenticated();
        return session.HasPermission(Permissions.SalesReturn) || session.HasPermission(Permissions.SalesExchange)
            ? session
            : userContext.Demand(Permissions.SalesReturn);
    }

    private static void CheckKey(Guid key)
    {
        if (key == Guid.Empty)
        {
            throw new ArgumentException("The return needs its key.", nameof(key));
        }
    }

    private static Task<bool> SoldAsAccessoriesAsync(IAppDbContext db, Guid saleId, CancellationToken cancellationToken) =>
        (from j in db.JournalEntries
         join l in db.JournalEntryLines on j.Id equals l.JournalEntryId
         join a in db.Accounts.IgnoreQueryFilters() on l.AccountId equals a.Id
         where j.SourceDocumentType == DocumentType.Sale && j.SourceDocumentId == saleId && a.Code == SystemAccounts.AccessoriesCostOfSales
         select l.Id).AnyAsync(cancellationToken);

    /// <summary>Ways the value of a return can go back: money (cash, card, transfer, wallet) or the customer's account.</summary>
    private static bool IsRefundKind(PaymentKind kind) =>
        kind is PaymentKind.Cash or PaymentKind.Card or PaymentKind.BankTransfer or PaymentKind.MobileWallet or PaymentKind.CustomerAccount;

    /// <summary>The key of an exchange's new sale, worked out from the exchange's key so a retry finds the same sale.</summary>
    internal static Guid SaleKeyFor(Guid exchangeKey)
    {
        Span<byte> input = stackalloc byte[32];
        exchangeKey.TryWriteBytes(input);
        "exchange-sale"u8.CopyTo(input[16..]);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(input, hash);
        hash[7] = (byte)((hash[7] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash[..16]);
    }

    private static async Task<Sale> PostedSaleAsync(IAppDbContext db, BranchContext context, Guid saleId, CancellationToken cancellationToken)
    {
        var sale = await db.Sales.AsNoTracking().Include(s => s.Lines).Include(s => s.Payments).SingleOrDefaultAsync(s => s.Id == saleId, cancellationToken)
            ?? throw new NotFoundException("The sale no longer exists.");
        if (sale.Status != DocumentStatus.Posted)
        {
            throw new AppValidationException("Only completed sales can be returned.");
        }

        return sale.BranchId == context.Branch.Id
            ? sale
            : throw new AppValidationException($"{sale.Number} was sold at another branch: return it there.");
    }

    private static async Task<Warehouse> DamagedLocationAsync(IAppDbContext db, ReturnPolicy policy, Warehouse warehouse, CancellationToken cancellationToken)
    {
        if (policy.DamagedReturnsLocationId is not { } id || id == warehouse.Id)
        {
            return warehouse;
        }

        var location = await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id && w.IsActive, cancellationToken);
        return location is not null && location.BranchId == warehouse.BranchId ? location : warehouse;
    }

    private readonly record struct Returned(int Quantity, decimal Amount, decimal Tax);

    /// <summary>What was returned of each sold line in posted returns.</summary>
    private static async Task<Dictionary<Guid, Returned>> ReturnedLinesAsync(IAppDbContext db, Guid saleId, CancellationToken cancellationToken)
    {
        var rows = await db.SaleReturns.AsNoTracking().Where(r => r.OriginalSaleId == saleId && r.Status == DocumentStatus.Posted)
            .Join(db.SaleReturnLines.AsNoTracking(), r => r.Id, l => l.SaleReturnId, (_, l) => l)
            .Select(l => new { l.OriginalSaleLineId, l.Quantity, l.RefundAmount, l.TaxAmount })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.OriginalSaleLineId)
            .ToDictionary(g => g.Key, g => new Returned(g.Sum(r => r.Quantity), g.Sum(r => r.RefundAmount), g.Sum(r => r.TaxAmount)));
    }

    private static async Task<Dictionary<Guid, int>> ReturnedPiecesAsync(IAppDbContext db, IReadOnlyCollection<Guid> saleIds, CancellationToken cancellationToken)
    {
        var rows = await db.SaleReturnLines.AsNoTracking()
            .Join(db.SaleReturns.Where(r => saleIds.Contains(r.OriginalSaleId) && r.Status == DocumentStatus.Posted), l => l.SaleReturnId, r => r.Id,
                (l, r) => new { r.OriginalSaleId, l.Quantity })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.OriginalSaleId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
    }

    /// <summary>
    /// The most that may go back as money for <paramref name="sale"/>: what was paid in money (exchange credit counts,
    /// customer account, gift cards and points do not) less change and earlier money refunds, and never more than the money
    /// left in its exchange chain (the first sale and every sale made by exchanging its items). So items taken in an
    /// exchange can be refunded in money only as far as money was really paid for them, however often they were exchanged.
    /// </summary>
    private static async Task<decimal> MoneyRefundableAsync(IAppDbContext db, Sale sale, CancellationToken cancellationToken)
    {
        var own = sale.Payments.Where(p => p.Kind is not (PaymentKind.CustomerAccount or PaymentKind.GiftCard or PaymentKind.LoyaltyPoints)).Sum(p => p.Amount) - sale.ChangeGiven
                  - await MoneyRefundedAsync(db, [sale.Id], cancellationToken);
        if (!sale.Payments.Any(p => p.Kind == PaymentKind.ExchangeCredit)
            && !await db.SaleReturns.AnyAsync(r => r.OriginalSaleId == sale.Id && db.Exchanges.Any(e => e.SaleReturnId == r.Id), cancellationToken))
        {
            return Math.Max(own, 0);
        }

        var family = await ExchangeFamilyAsync(db, sale.Id, cancellationToken);
        var payments = await db.SalePayments.AsNoTracking().Where(p => family.Contains(p.SaleId)).Select(p => new { p.Kind, p.Amount }).ToListAsync(cancellationToken);
        var change = (await db.Sales.AsNoTracking().Where(s => family.Contains(s.Id)).Select(s => s.ChangeGiven).ToListAsync(cancellationToken)).Sum();
        var familyMoney = payments.Where(p => p.Kind is not (PaymentKind.CustomerAccount or PaymentKind.GiftCard or PaymentKind.ExchangeCredit or PaymentKind.LoyaltyPoints)).Sum(p => p.Amount)
                          - change - await MoneyRefundedAsync(db, family, cancellationToken);
        return Math.Max(Math.Min(own, familyMoney), 0);
    }

    private static async Task<decimal> MoneyRefundedAsync(IAppDbContext db, IReadOnlyCollection<Guid> saleIds, CancellationToken cancellationToken) =>
        (await db.SaleReturns.AsNoTracking()
            .Where(r => saleIds.Contains(r.OriginalSaleId) && r.Status == DocumentStatus.Posted && (r.RefundMethod == RefundMethod.Cash || r.RefundMethod == RefundMethod.OriginalPayment))
            .Select(r => r.RefundPaid).ToListAsync(cancellationToken))
        .Sum();

    /// <summary>The first sale of an exchange chain and every sale made from it by exchanges (a handful of sales at most).</summary>
    private static async Task<List<Guid>> ExchangeFamilyAsync(IAppDbContext db, Guid saleId, CancellationToken cancellationToken)
    {
        // Up to the first sale.
        var root = saleId;
        for (var depth = 0; depth < 50; depth++)
        {
            var current = root;
            var parent = await db.Exchanges.AsNoTracking().Where(e => e.NewSaleId == current)
                .Join(db.SaleReturns, e => e.SaleReturnId, r => r.Id, (e, r) => (Guid?)r.OriginalSaleId).FirstOrDefaultAsync(cancellationToken);
            if (parent is not { } found || found == current)
            {
                break;
            }

            root = found;
        }

        // Down through every exchange.
        var family = new List<Guid> { root };
        var frontier = new List<Guid> { root };
        for (var depth = 0; depth < 50 && frontier.Count > 0; depth++)
        {
            var next = await db.SaleReturns.AsNoTracking().Where(r => frontier.Contains(r.OriginalSaleId))
                .Join(db.Exchanges, r => r.Id, e => e.SaleReturnId, (r, e) => e.NewSaleId).ToListAsync(cancellationToken);
            frontier = [.. next.Where(id => !family.Contains(id)).Distinct()];
            family.AddRange(frontier);
        }

        return family;
    }

    private async Task<ReturnableSale> ReturnableAsync(IAppDbContext db, Sale sale, ReturnPolicy policy, CancellationToken cancellationToken)
    {
        var returned = await ReturnedLinesAsync(db, sale.Id, cancellationToken);
        var variants = await InventoryPoster.VariantInfoAsync(db, [.. sale.Lines.Select(l => l.ProductVariantId)], cancellationToken);
        var lines = sale.Lines.OrderBy(l => l.LineNumber).Select(l =>
        {
            var variant = variants.GetValueOrDefault(l.ProductVariantId);
            var before = returned.GetValueOrDefault(l.Id);
            return new ReturnableLine(l.Id, l.ProductVariantId, variant?.ProductId ?? Guid.Empty, variant?.ArticleNumber ?? string.Empty, variant?.ProductName ?? string.Empty,
                variant?.Label ?? string.Empty, l.Quantity, before.Quantity, l.UnitPrice, l.NetAmount, before.Amount, l.TaxAmount, before.Tax);
        }).ToList();
        var methodIds = sale.Payments.Where(p => p.PaymentMethodId != null).Select(p => p.PaymentMethodId!.Value).ToList();
        var methods = await db.PaymentMethods.AsNoTracking().IgnoreQueryFilters().Where(m => methodIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var payments = sale.Payments.OrderBy(p => p.LineNumber)
            .Select(p => $"{(p.PaymentMethodId is { } id ? methods.GetValueOrDefault(id, p.Kind.ToString()) : p.Kind.ToString())} {Rs(p.Amount)}")
            .Concat(sale.ChangeGiven > 0 ? [$"change {Rs(sale.ChangeGiven)}"] : [])
            .ToList();
        var earlier = await db.SaleReturns.AsNoTracking().Include(r => r.Lines)
            .Where(r => r.OriginalSaleId == sale.Id && r.Status == DocumentStatus.Posted).OrderBy(r => r.PostedAtUtc).ToListAsync(cancellationToken);
        var earlierIds = earlier.Select(r => r.Id).ToList();
        var exchanged = await db.Exchanges.AsNoTracking().Where(e => earlierIds.Contains(e.SaleReturnId)).Select(e => e.SaleReturnId).ToListAsync(cancellationToken);
        var cashier = await db.Users.AsNoTracking().Where(u => u.Id == sale.CashierUserId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken);
        var customer = sale.CustomerId is { } customerId ? await CustomerAsync(db, customerId, cancellationToken) : null;
        var days = Today.DayNumber - sale.BusinessDate.DayNumber;
        string? Note(int? limit, string what) => limit is { } d && days > d
            ? $"Sold {days} days ago: the shop takes {what} within {d} days. A manager must approve."
            : null;
        return new ReturnableSale(sale.Id, sale.Number!, sale.PostedAtUtc!.Value, cashier ?? string.Empty, customer, sale.GrandTotal, payments, lines,
            [.. earlier.Select(r => new EarlierReturn(r.Id, r.Number!, r.PostedAtUtc!.Value, r.Lines.Sum(l => l.Quantity), r.RefundTotal,
                exchanged.Contains(r.Id) ? "Exchange" : r is { PointsBack: > 0, RefundPaid: 0m } ? "Loyalty points" : r.RefundMethod == RefundMethod.StoreCredit ? "Customer credit" : "Refund"))],
            days, await MoneyRefundableAsync(db, sale, cancellationToken), Note(policy.ReturnDays, "returns"), Note(policy.ExchangeDays, "exchanges"))
        {
            Points = await LoyaltyPosting.OfSaleAsync(db, sale.Id, sale.GrandTotal, returned.Values.Sum(r => r.Amount), Today, cancellationToken),
        };
    }

    private async Task<TillCustomer?> CustomerAsync(IAppDbContext db, Guid customerId, CancellationToken cancellationToken) =>
        await db.Customers.AsNoTracking().IgnoreQueryFilters().SingleOrDefaultAsync(c => c.Id == customerId, cancellationToken) is { } customer
            ? (await SaleService.TillCustomersAsync(db, [customer], Today, cancellationToken))[0]
            : null;

    private static async Task<ReturnReceiptData> ReceiptAsync(IAppDbContext db, SaleReturn saleReturn, bool isReprint, CancellationToken cancellationToken)
    {
        var sale = await db.Sales.AsNoTracking().Where(s => s.Id == saleReturn.OriginalSaleId).Select(s => new { s.Number, s.PostedAtUtc }).SingleAsync(cancellationToken);
        var variants = await InventoryPoster.VariantInfoAsync(db, [.. saleReturn.Lines.Select(l => l.ProductVariantId)], cancellationToken);
        var cashier = await db.Users.AsNoTracking().Where(u => u.Id == saleReturn.CashierUserId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken);
        var customer = saleReturn.CustomerId is { } customerId
            ? await db.Customers.AsNoTracking().IgnoreQueryFilters().Where(c => c.Id == customerId).Select(c => new { c.Name, c.Phone }).FirstOrDefaultAsync(cancellationToken)
            : null;
        var method = saleReturn.RefundPaymentMethodId is { } methodId
            ? await db.PaymentMethods.AsNoTracking().IgnoreQueryFilters().Where(m => m.Id == methodId).Select(m => m.Name).FirstOrDefaultAsync(cancellationToken)
            : null;
        var approvedBy = saleReturn.ApprovalId is { } approvalId
            ? await db.ManagerApprovals.AsNoTracking().Where(a => a.Id == approvalId).Select(a => a.ApprovedByName).FirstOrDefaultAsync(cancellationToken)
            : null;
        var exchange = await db.Exchanges.AsNoTracking().Where(e => e.SaleReturnId == saleReturn.Id).Select(e => new { e.Number, e.NewSaleId }).FirstOrDefaultAsync(cancellationToken);
        ReceiptData? newSale = null;
        if (exchange is not null)
        {
            var created = await db.Sales.AsNoTracking().Include(s => s.Lines).Include(s => s.Payments).SingleAsync(s => s.Id == exchange.NewSaleId, cancellationToken);
            newSale = await SaleService.ReceiptAsync(db, created, isReprint, cancellationToken);
        }

        var lines = saleReturn.Lines.OrderBy(l => l.LineNumber).Select(l =>
        {
            var variant = variants.GetValueOrDefault(l.ProductVariantId);
            return new ReturnReceiptLine(variant?.ArticleNumber ?? string.Empty, variant?.ProductName ?? string.Empty, variant?.Label ?? string.Empty, l.Quantity,
                l.RefundAmount, ConditionText(l.Condition), l.Reason)
            {
                Size = variant?.Size is { } size ? variant.Width is { } width ? $"{size} {width}" : size : null,
                Colour = variant?.Colour,
            };
        }).ToList();
        var points = await db.LoyaltyTransactions.AsNoTracking().Where(p => p.SaleReturnId == saleReturn.Id).ToListAsync(cancellationToken);
        return new ReturnReceiptData(saleReturn.Id, saleReturn.Number!, sale.Number!, sale.PostedAtUtc!.Value, saleReturn.PostedAtUtc!.Value, cashier ?? string.Empty,
            customer?.Name, customer?.Phone, lines, saleReturn.RefundTotal, saleReturn.TaxTotal, saleReturn.ExchangeCredit, saleReturn.RefundPaid,
            saleReturn.RefundMethod == RefundMethod.StoreCredit ? "Customer account" : method, saleReturn.RefundReference, approvedBy, saleReturn.Reason,
            exchange?.Number, newSale, isReprint)
        {
            PointsBack = saleReturn.PointsBack,
            PointsBackValue = saleReturn.PointsBackValue,
            PointsTakenBack = -points.Where(p => p.Type == LoyaltyTransactionType.Reversed).Sum(p => p.Points),
            PointsBalance = points.Count == 0 ? null : points.OrderBy(p => p.OccurredAtUtc).Last().BalanceAfter,
            Business = await Receipts.ReceiptSnapshots.FindAsync(db, ReceiptDocumentKind.Return, saleReturn.Id, saleReturn.BranchId, cancellationToken),
        };
    }

    private static async Task<ReturnResult?> ExistingAsync(IAppDbContext db, Guid key, CancellationToken cancellationToken)
    {
        var saleReturn = await db.SaleReturns.AsNoTracking().Include(r => r.Lines)
            .SingleOrDefaultAsync(r => r.IdempotencyKey == key && r.Status == DocumentStatus.Posted, cancellationToken);
        if (saleReturn is null)
        {
            return null;
        }

        var method = saleReturn.RefundPaymentMethodId is { } methodId
            ? await db.PaymentMethods.AsNoTracking().IgnoreQueryFilters().Where(m => m.Id == methodId).Select(m => m.Name).FirstOrDefaultAsync(cancellationToken)
            : null;
        var exchange = await db.Exchanges.AsNoTracking().Where(e => e.SaleReturnId == saleReturn.Id)
            .Select(e => new { e.Number, Sale = db.Sales.Where(s => s.Id == e.NewSaleId).Select(s => new { s.Id, s.Number, s.GrandTotal, s.AmountPaid, s.ChangeGiven }).First() })
            .FirstOrDefaultAsync(cancellationToken);
        return new ReturnResult(saleReturn.Id, saleReturn.Number!, saleReturn.Lines.Sum(l => l.Quantity), saleReturn.RefundTotal, saleReturn.RefundPaid, method,
            saleReturn.ExchangeCredit, exchange?.Sale.Id, exchange?.Sale.Number, exchange?.Number, exchange?.Sale.GrandTotal ?? 0,
            exchange is null ? 0 : Math.Max(exchange.Sale.AmountPaid - exchange.Sale.ChangeGiven - saleReturn.ExchangeCredit, 0), exchange?.Sale.ChangeGiven ?? 0, AlreadyRecorded: true)
        {
            PointsBack = saleReturn.PointsBack,
            PointsBackValue = saleReturn.PointsBackValue,
            PointsTakenBack = -await db.LoyaltyTransactions.Where(t => t.SaleReturnId == saleReturn.Id && t.Type == LoyaltyTransactionType.Reversed)
                .SumAsync(t => t.Points, cancellationToken),
        };
    }

    private static async Task<ReturnResult?> ExistingAsync(IAppDbContextFactory factory, Guid key, CancellationToken cancellationToken)
    {
        await using var db = factory.CreateDbContext();
        return await ExistingAsync(db, key, cancellationToken);
    }

    private static string Approved(ManagerApproval? approval) => approval is null ? string.Empty : $", approved by {approval.ApprovedByName}";

    private static string Rs(decimal amount) => SaleService.Rs(amount);

    private static string Pieces(int count) => count == 1 ? "1 piece" : $"{count.ToString("N0", CultureInfo.InvariantCulture)} pieces";
}

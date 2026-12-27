using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Purchasing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Purchasing;

/// <summary>The operations of <see cref="PurchaseService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IPurchaseService
{
    Task<PurchaseResult> PostDirectPurchaseAsync(DirectPurchaseRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, VariantPrices>> GetPricesAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PurchaseListItem>> GetPurchasesAsync(PurchaseListFilter filter = PurchaseListFilter.All, Guid? supplierId = null,
            DateOnly? from = null, DateOnly? to = null, string? search = null, int take = 500, CancellationToken cancellationToken = default);
    Task<PurchaseDetails> GetPurchaseAsync(Guid invoiceId, CancellationToken cancellationToken = default);
    Task<(Guid Id, string? Number)> CreateOrderAsync(PurchaseOrderRequest request, bool approve = false, CancellationToken cancellationToken = default);
    Task<string> ApproveOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task CancelOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task CloseOrderAsync(Guid orderId, string? reason, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PurchaseOrderListItem>> GetOrdersAsync(bool openOnly = false, Guid? supplierId = null, int take = 300,
            CancellationToken cancellationToken = default);
    Task<PurchaseOrderDetails> GetOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<GoodsReceiptResult> ReceiveAsync(GoodsReceiptRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReceiptItem>> GetUnbilledReceiptsAsync(Guid supplierId, CancellationToken cancellationToken = default);
    Task<PurchaseResult> EnterBillAsync(SupplierBillRequest request, CancellationToken cancellationToken = default);
    Task<PurchaseReturnResult> ReturnAsync(PurchaseReturnRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PurchaseReturnItem>> GetReturnsAsync(Guid? supplierId = null, int take = 300, DateOnly? from = null, DateOnly? to = null,
            CancellationToken cancellationToken = default);
}

/// <summary>
/// Purchases. The default is the direct purchase: goods and the supplier's bill arrive together and are entered on
/// one screen. The purchase order workflow stays available: approve an order, receive the goods in one or more
/// deliveries, then enter the supplier's bill for the receipts. Stock comes in only with goods receipts (a direct
/// purchase posts one), and a receipt can be billed only once, so a receipt and a bill never add the same pieces twice.
/// </summary>
public sealed class PurchaseService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<PurchaseService> logger) : IPurchaseService
{
    public const int MaxLines = 2000;

    /// <summary>The most documents one list reads: enough for a report, which says when there were more.</summary>
    public const int MaxList = Reports.ReportCenterService.MaxRows + 1;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    private DateOnly Today => DateOnly.FromDateTime(displayTimeZone.ToLocal(Now));

    private bool CanSeeCost => userContext.HasPermission(Permissions.PurchasingViewSupplierCost);

    // ------------------------------------------------------------------ direct purchase

    /// <summary>
    /// Posts a direct purchase in one transaction: the goods receipt (stock in at landed cost), the supplier's bill
    /// and, when something was paid, the payment. New retail prices are saved with the purchase.
    /// </summary>
    public async Task<PurchaseResult> PostDirectPurchaseAsync(DirectPurchaseRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lines = CheckLines(request.Lines?.Select(l => (l.VariantId, l.Quantity, (decimal?)l.UnitCost)).ToList() ?? []);
        var totals = PurchaseTotals.Of(request.Lines!.Select(l => (l.Quantity, l.UnitCost)), PurchasePosting.Amount(request.Discount, "The discount"),
            PurchasePosting.Amount(request.Freight, "Freight"), PurchasePosting.Amount(request.Tax, "Tax"));
        if (totals.Discount > totals.Subtotal)
        {
            throw new AppValidationException("The discount cannot be more than the value of the goods.");
        }

        var paid = PurchasePosting.Amount(request.AmountPaid, "The amount paid");
        if (paid > totals.Total)
        {
            throw new AppValidationException("The amount paid cannot be more than the total. Record an advance on the supplier's page instead.");
        }

        PurchasePosting.NotFuture(request.PurchaseDate, Today, "purchase date");
        if (request.DueDate is { } due && due < request.PurchaseDate)
        {
            throw new AppValidationException("The due date cannot be before the purchase date.");
        }

        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingCreate, cancellationToken);
        if (paid > 0)
        {
            Demand(actor, Permissions.PurchasingSupplierPayment, "Recording a payment");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var supplier = await PurchasePosting.ActiveSupplierAsync(db, request.SupplierId, cancellationToken);
        var warehouse = await StockAdjustmentService.ActiveBranchWarehouseAsync(db, request.WarehouseId, cancellationToken);
        var variants = await CheckVariantsAsync(db, lines.Select(l => l.VariantId).ToList(), cancellationToken);
        await PurchasePosting.EnsureNotDuplicateAsync(db, supplier.Id, request.SupplierInvoiceNumber, supplier.Name, cancellationToken);
        var method = paid > 0 ? await PurchasePosting.PaymentMethodAsync(db, request.PaymentMethodId, request.PaymentReference, cancellationToken) : null;
        var now = Now;

        var receipt = Guard.Domain(() =>
        {
            var created = new GoodsReceipt(warehouse.BranchId, warehouse.Id, supplier.Id, null, request.PurchaseDate, request.SupplierInvoiceNumber?.Trim());
            foreach (var line in request.Lines!)
            {
                created.AddLine(line.VariantId, line.Quantity, line.UnitCost);
            }

            created.SetCharges(totals.Discount, totals.Freight, totals.Tax);
            return created;
        });
        db.GoodsReceipts.Add(receipt);
        await db.SaveChangesAsync(cancellationToken);
        var (receiptNumber, _) = await PurchasePosting.PostReceiptAsync(db, receipt, supplier.Name, warehouse.Name, actor.User.Id, now, cancellationToken);

        var invoice = Guard.Domain(() =>
        {
            var number = string.IsNullOrWhiteSpace(request.SupplierInvoiceNumber) ? receiptNumber : request.SupplierInvoiceNumber.Trim();
            var created = new PurchaseInvoice(warehouse.BranchId, supplier.Id, number, request.PurchaseDate,
                request.DueDate ?? request.PurchaseDate.AddDays(supplier.PaymentTermsDays));
            foreach (var line in request.Lines!)
            {
                created.AddLine(line.VariantId, line.Quantity, line.UnitCost);
            }

            created.SetCharges(totals.Discount, totals.Freight, totals.Tax);
            created.SetNotes(request.Notes);
            return created;
        });
        db.PurchaseInvoices.Add(invoice);
        await db.SaveChangesAsync(cancellationToken);
        var (invoiceNumber, _) = await PurchasePosting.PostBillAsync(db, invoice, [receipt], supplier, actor.User.Id, now, cancellationToken);

        string? paymentNumber = null;
        if (method is not null)
        {
            var payment = Guard.Domain(() => new SupplierPayment(warehouse.BranchId, supplier.Id, invoice.Id, method.Id, method.BankAccountId, paid,
                request.PurchaseDate, string.IsNullOrWhiteSpace(request.PaymentReference) ? null : request.PaymentReference.Trim(), request.IdempotencyKey));
            db.SupplierPayments.Add(payment);
            await db.SaveChangesAsync(cancellationToken);
            (paymentNumber, _) = await PurchasePosting.PostPaymentAsync(db, payment, supplier, method, invoiceNumber, Today, actor.User.Id, now, cancellationToken);
        }

        await UpdatePricesAsync(db, actor, request.Lines!, invoiceNumber, now, cancellationToken);
        var balance = await PurchasePosting.BalanceAsync(db, supplier.Id, cancellationToken);
        var pieces = lines.Sum(l => l.Quantity);
        AuditTrail.Record(db, now, actor.Session, AuditActions.PurchasePosted, nameof(PurchaseInvoice), invoice.Id.ToString(),
            $"{invoiceNumber} ({receiptNumber}): {PurchasePosting.Pieces(pieces)} from {supplier.Name} into {warehouse.Name}, bill {invoice.SupplierInvoiceNumber}, "
            + $"total {PurchasePosting.Rs(totals.Total)}, paid {PurchasePosting.Rs(paid)}" + (paymentNumber is null ? "." : $" ({paymentNumber})."));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} entered purchase {Number} ({Pieces} pieces)", actor.Session.Username, invoiceNumber, pieces);
        return new PurchaseResult(invoice.Id, invoiceNumber, receiptNumber, paymentNumber, pieces, totals.Total, paid, totals.Total - paid, balance,
            CreditWarning(supplier, balance));
    }

    /// <summary>The purchase cost (when the person may see it) and retail price of each size and colour of an article.</summary>
    public async Task<IReadOnlyDictionary<Guid, VariantPrices>> GetPricesAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingCreate);
        var canSeeCost = CanSeeCost || userContext.HasPermission(Permissions.DashboardPurchaseCosts);
        await using var db = dbFactory.CreateDbContext();
        var prices = await db.ProductVariants.AsNoTracking().Where(v => v.ProductId == productId)
            .Select(v => new { v.Id, v.CostPrice, v.SalePrice }).ToListAsync(cancellationToken);
        return prices.ToDictionary(p => p.Id, p => new VariantPrices(p.Id, canSeeCost ? p.CostPrice : null, p.SalePrice));
    }

    // ------------------------------------------------------------------ purchases (supplier bills)

    public async Task<IReadOnlyList<PurchaseListItem>> GetPurchasesAsync(PurchaseListFilter filter = PurchaseListFilter.All, Guid? supplierId = null,
        DateOnly? from = null, DateOnly? to = null, string? search = null, int take = 500, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        await using var db = dbFactory.CreateDbContext();
        var query = db.PurchaseInvoices.AsNoTracking().Where(i => i.Status == DocumentStatus.Posted);
        if (supplierId is { } id)
        {
            query = query.Where(i => i.SupplierId == id);
        }

        if (from is { } start)
        {
            query = query.Where(i => i.InvoiceDate >= start);
        }

        if (to is { } end)
        {
            query = query.Where(i => i.InvoiceDate <= end);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var key = PurchaseInvoice.NormalizeNumber(search);
            var upper = search.Trim().ToUpperInvariant();
            if (key.Length > 0)
            {
#pragma warning disable CA1862 // EF Core translates ToUpper() to SQL; string.Equals with a comparison type cannot be translated
                query = query.Where(i => i.NormalizedSupplierInvoiceNumber.Contains(key) || i.Number!.Contains(upper)
                    || db.Suppliers.Any(s => s.Id == i.SupplierId && s.Name.ToUpper().Contains(upper)));
#pragma warning restore CA1862
            }
        }

        var ids = await query.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.PostedAtUtc).Take(Math.Clamp(take, 1, MaxList)).Select(i => i.Id)
            .ToListAsync(cancellationToken);
        var items = await ListItemsAsync(db, ids, cancellationToken);
        var today = Today;
        return filter switch
        {
            PurchaseListFilter.Unpaid => [.. items.Where(i => i.Outstanding > 0)],
            PurchaseListFilter.Overdue => [.. items.Where(i => i.Outstanding > 0 && i.DueDate < today)],
            _ => items,
        };
    }

    /// <summary>A posted bill with everything its printed purchase invoice shows.</summary>
    public async Task<PurchaseDetails> GetPurchaseAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        var canSeeCost = CanSeeCost;
        await using var db = dbFactory.CreateDbContext();
        var invoice = await db.PurchaseInvoices.AsNoTracking().Include(i => i.Lines).SingleOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
            ?? throw new NotFoundException("The purchase no longer exists.");
        var summary = (await ListItemsAsync(db, [invoiceId], cancellationToken)).Single();
        var supplier = await db.Suppliers.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == invoice.SupplierId, cancellationToken);
        var receiptIds = await db.PurchaseInvoiceReceipts.AsNoTracking().Where(r => r.PurchaseInvoiceId == invoiceId).Select(r => r.GoodsReceiptId)
            .ToListAsync(cancellationToken);
        var receipts = await db.GoodsReceipts.AsNoTracking().Include(r => r.Lines).Where(r => receiptIds.Contains(r.Id)).ToListAsync(cancellationToken);
        var warehouseIds = receipts.Select(r => r.WarehouseId).Distinct().ToList();
        var warehouses = await db.Warehouses.AsNoTracking().Where(w => warehouseIds.Contains(w.Id)).Select(w => w.Name).ToListAsync(cancellationToken);
        var landed = receipts.SelectMany(r => r.Lines).GroupBy(l => (l.ProductVariantId, l.UnitCost))
            .ToDictionary(g => g.Key, g => Money.RoundUnitCost(g.Sum(l => l.LandedCost) / g.Sum(l => l.QuantityReceived)));
        var variants = await InventoryPoster.VariantInfoAsync(db, invoice.Lines.Select(l => l.ProductVariantId).Distinct().ToList(), cancellationToken);
        var lines = invoice.Lines.OrderBy(l => l.LineNumber).Select(l =>
        {
            var v = variants[l.ProductVariantId];
            return new PurchaseLineItem(v.ArticleNumber, v.ProductName, v.Label, v.Sku, l.Quantity, canSeeCost ? l.UnitCost : null, canSeeCost ? l.LineTotal : null,
                canSeeCost && landed.TryGetValue((l.ProductVariantId, l.UnitCost), out var each) ? each : null);
        }).ToList();
        var paymentIds = await db.SupplierPayments.AsNoTracking().Where(p => p.PurchaseInvoiceId == invoiceId && p.Status == DocumentStatus.Posted)
            .Select(p => p.Id).ToListAsync(cancellationToken);
        var payments = canSeeCost || userContext.HasPermission(Permissions.PurchasingSupplierPayment)
            ? await PaymentItemsAsync(db, paymentIds, cancellationToken)
            : [];
        var returnValues = await db.PurchaseReturns.AsNoTracking().Where(r => r.PurchaseInvoiceId == invoiceId && r.Status == DocumentStatus.Posted)
            .Select(r => r.TotalAmount).ToListAsync(cancellationToken);
        var enteredBy = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == invoice.PostedByUserId).Select(u => u.DisplayName)
            .SingleOrDefaultAsync(cancellationToken);
        return new PurchaseDetails(summary, supplier.Code, supplier.Phone, supplier.Address, supplier.TaxNumber, string.Join(", ", warehouses), lines,
            canSeeCost ? invoice.Subtotal : null, canSeeCost ? invoice.DiscountAmount : null, canSeeCost ? invoice.FreightAmount : null,
            canSeeCost ? invoice.TaxAmount : null, payments, canSeeCost ? returnValues.Sum() : null, invoice.Notes, enteredBy,
            invoice.PostedAtUtc ?? invoice.CreatedAtUtc);
    }

    // ------------------------------------------------------------------ purchase orders

    /// <summary>Prepares an order (a draft); with <paramref name="approve"/> (and the right to approve) it is approved at once.</summary>
    public async Task<(Guid Id, string? Number)> CreateOrderAsync(PurchaseOrderRequest request, bool approve = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lines = CheckLines(request.Lines?.Select(l => (l.VariantId, l.Quantity, (decimal?)l.UnitCost)).ToList() ?? []);
        if (request.ExpectedDate is { } expected && expected < request.OrderDate)
        {
            throw new AppValidationException("The expected delivery cannot be before the order date.");
        }

        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingCreate, cancellationToken);
        if (approve)
        {
            Demand(actor, Permissions.PurchasingApprove, "Approving an order");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var supplier = await PurchasePosting.ActiveSupplierAsync(db, request.SupplierId, cancellationToken);
        await CheckVariantsAsync(db, lines.Select(l => l.VariantId).ToList(), cancellationToken);
        var branch = await PurchasePosting.BranchAsync(db, cancellationToken);
        var order = Guard.Domain(() =>
        {
            var created = new PurchaseOrder(branch.Id, supplier.Id, request.OrderDate, request.ExpectedDate, request.Notes);
            foreach (var line in request.Lines!)
            {
                created.AddLine(line.VariantId, line.Quantity, line.UnitCost);
            }

            return created;
        });
        db.PurchaseOrders.Add(order);
        await db.SaveChangesAsync(cancellationToken);
        var now = Now;
        AuditTrail.Record(db, now, actor.Session, AuditActions.PurchaseOrderCreated, nameof(PurchaseOrder), order.Id.ToString(),
            $"Order to {supplier.Name}: {PurchasePosting.Pieces(lines.Sum(l => l.Quantity))}, {PurchasePosting.Rs(order.TotalAmount)}.");
        string? number = null;
        if (approve)
        {
            number = await ApproveAsync(db, order, supplier.Name, actor, now, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (order.Id, number);
    }

    public async Task<string> ApproveOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingApprove, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.PurchaseOrders.Include(o => o.Lines).SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken) ?? throw new NotFoundException("The order no longer exists.");
        if (order.Status != DocumentStatus.Draft)
        {
            throw new AppValidationException(order.Status == DocumentStatus.Posted ? $"This order was already approved ({order.Number})." : "This order was cancelled.");
        }

        var supplier = await PurchasePosting.ActiveSupplierAsync(db, order.SupplierId, cancellationToken);
        var number = await ApproveAsync(db, order, supplier.Name, actor, Now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return number;
    }

    /// <summary>Cancels an order that was not approved yet.</summary>
    public async Task CancelOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingCreate, cancellationToken);
        var order = await db.PurchaseOrders.SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken) ?? throw new NotFoundException("The order no longer exists.");
        if (order.Status != DocumentStatus.Draft)
        {
            throw new AppValidationException(order.Status == DocumentStatus.Posted
                ? "An approved order cannot be cancelled. Close it instead, so the rest is no longer expected."
                : "This order was already cancelled.");
        }

        Guard.Domain(order.Cancel);
        AuditTrail.Record(db, Now, actor.Session, AuditActions.PurchaseOrderCancelled, nameof(PurchaseOrder), order.Id.ToString(), "Draft order cancelled.");
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Closes an approved order: what has not arrived is no longer expected. The receipts already posted stay.</summary>
    public async Task CloseOrderAsync(Guid orderId, string? reason, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingApprove, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new NotFoundException("The order no longer exists.");
        var summary = (await OrderItemsAsync(db, [orderId], cancellationToken)).Single();
        if (summary.Stage is not (OrderStage.Approved or OrderStage.PartlyReceived))
        {
            throw new AppValidationException($"Only an approved order still waiting for goods can be closed (this one is: {summary.StageText.ToLowerInvariant()}).");
        }

        var now = Now;
        db.PurchaseOrderClosures.Add(Guard.Domain(() => new PurchaseOrderClosure(order.Id, now, actor.User.Id, reason)));
        AuditTrail.Record(db, now, actor.Session, AuditActions.PurchaseOrderClosed, nameof(PurchaseOrder), order.Id.ToString(),
            $"{order.Number} closed with {PurchasePosting.Pieces(summary.Ordered - summary.Received)} not received" + (string.IsNullOrWhiteSpace(reason) ? "." : $": {reason}"));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PurchaseOrderListItem>> GetOrdersAsync(bool openOnly = false, Guid? supplierId = null, int take = 300,
        CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        await using var db = dbFactory.CreateDbContext();
        var query = db.PurchaseOrders.AsNoTracking().Where(o => o.Status != DocumentStatus.Cancelled || !openOnly);
        if (supplierId is { } id)
        {
            query = query.Where(o => o.SupplierId == id);
        }

        var ids = await query.OrderByDescending(o => o.OrderDate).ThenByDescending(o => o.CreatedAtUtc).Take(Math.Clamp(take, 1, MaxList)).Select(o => o.Id)
            .ToListAsync(cancellationToken);
        var items = await OrderItemsAsync(db, ids, cancellationToken);
        return openOnly ? [.. items.Where(i => i.Stage is OrderStage.Draft or OrderStage.Approved or OrderStage.PartlyReceived)] : items;
    }

    public async Task<PurchaseOrderDetails> GetOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        var canSeeCost = CanSeeCost;
        await using var db = dbFactory.CreateDbContext();
        var order = await db.PurchaseOrders.AsNoTracking().Include(o => o.Lines).SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new NotFoundException("The order no longer exists.");
        var summary = (await OrderItemsAsync(db, [orderId], cancellationToken)).Single();
        var received = await ReceivedByLineAsync(db, orderId, cancellationToken);
        var variants = await InventoryPoster.VariantInfoAsync(db, order.Lines.Select(l => l.ProductVariantId).Distinct().ToList(), cancellationToken);
        var lines = order.Lines.OrderBy(l => l.LineNumber).Select(l =>
        {
            var v = variants[l.ProductVariantId];
            return new OrderLineItem(l.Id, l.ProductVariantId, v.ArticleNumber, v.ProductName, v.Label, l.QuantityOrdered, received.GetValueOrDefault(l.Id),
                canSeeCost ? l.UnitCost : null);
        }).ToList();
        var receiptIds = await db.GoodsReceipts.AsNoTracking().Where(r => r.PurchaseOrderId == orderId && r.Status == DocumentStatus.Posted).Select(r => r.Id)
            .ToListAsync(cancellationToken);
        var closure = await db.PurchaseOrderClosures.AsNoTracking().Where(c => c.PurchaseOrderId == orderId).Select(c => c.Reason).FirstOrDefaultAsync(cancellationToken);
        return new PurchaseOrderDetails(summary, lines, await ReceiptItemsAsync(db, receiptIds, canSeeCost, cancellationToken), closure);
    }

    /// <summary>
    /// Goods of an approved order arrive (all or part): the pieces go into stock at the order's prices plus their share
    /// of freight and tax, less their share of the discount. No more than is still expected can be received.
    /// </summary>
    public async Task<GoodsReceiptResult> ReceiveAsync(GoodsReceiptRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wanted = (request.Lines ?? []).Where(l => l.Quantity != 0).ToList();
        if (wanted.Count == 0)
        {
            throw new AppValidationException("Type how many pieces arrived for at least one line.");
        }

        if (wanted.Any(l => l.Quantity < 0) || wanted.GroupBy(l => l.OrderLineId).Any(g => g.Count() > 1))
        {
            throw new AppValidationException("Type the number of pieces that arrived (each line once, no minus sign).");
        }

        var discount = PurchasePosting.Amount(request.Discount, "The discount");
        var freight = PurchasePosting.Amount(request.Freight, "Freight");
        var tax = PurchasePosting.Amount(request.Tax, "Tax");
        PurchasePosting.NotFuture(request.ReceivedDate, Today, "receiving date");
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingReceiveGoods, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.PurchaseOrders.AsNoTracking().Include(o => o.Lines).SingleOrDefaultAsync(o => o.Id == request.PurchaseOrderId, cancellationToken)
            ?? throw new NotFoundException("The order no longer exists.");
        var stage = (await OrderItemsAsync(db, [order.Id], cancellationToken)).Single();
        if (!stage.CanReceive)
        {
            throw new AppValidationException($"Goods can be received only for an approved order still waiting for goods (this one is: {stage.StageText.ToLowerInvariant()}).");
        }

        if (request.ReceivedDate < order.OrderDate)
        {
            throw new AppValidationException("Goods cannot arrive before the order date.");
        }

        var supplier = await PurchasePosting.ActiveSupplierAsync(db, order.SupplierId, cancellationToken);
        var warehouse = await StockAdjustmentService.ActiveBranchWarehouseAsync(db, request.WarehouseId, cancellationToken);
        var received = await ReceivedByLineAsync(db, order.Id, cancellationToken);
        var orderLines = order.Lines.ToDictionary(l => l.Id);
        var variants = await CheckVariantsAsync(db, order.Lines.Select(l => l.ProductVariantId).Distinct().ToList(), cancellationToken);
        foreach (var line in wanted)
        {
            if (!orderLines.TryGetValue(line.OrderLineId, out var orderLine))
            {
                throw new AppValidationException("A line does not belong to this order. Open the order again.");
            }

            var remaining = orderLine.QuantityOrdered - received.GetValueOrDefault(orderLine.Id);
            if (line.Quantity > remaining)
            {
                var v = variants[orderLine.ProductVariantId];
                throw new AppValidationException(
                    $"{v.ArticleNumber} {v.Label}: only {PurchasePosting.Pieces(Math.Max(remaining, 0))} still expected on this order, not {line.Quantity}.");
            }
        }

        var receipt = Guard.Domain(() =>
        {
            var created = new GoodsReceipt(warehouse.BranchId, warehouse.Id, supplier.Id, order.Id, request.ReceivedDate, request.DeliveryNote);
            foreach (var line in wanted.OrderBy(l => orderLines[l.OrderLineId].LineNumber))
            {
                var orderLine = orderLines[line.OrderLineId];
                created.AddLine(orderLine.ProductVariantId, line.Quantity, orderLine.UnitCost, orderLine.Id);
            }

            created.SetCharges(discount, freight, tax);
            return created;
        });
        db.GoodsReceipts.Add(receipt);
        await db.SaveChangesAsync(cancellationToken);
        var now = Now;
        var (number, journal) = await PurchasePosting.PostReceiptAsync(db, receipt, supplier.Name, warehouse.Name, actor.User.Id, now, cancellationToken);
        var pieces = wanted.Sum(l => l.Quantity);
        var complete = order.Lines.All(l => received.GetValueOrDefault(l.Id) + wanted.Where(w => w.OrderLineId == l.Id).Sum(w => w.Quantity) >= l.QuantityOrdered);
        AuditTrail.Record(db, now, actor.Session, AuditActions.GoodsReceived, nameof(GoodsReceipt), receipt.Id.ToString(),
            $"{number}: {PurchasePosting.Pieces(pieces)} of order {order.Number} from {supplier.Name} into {warehouse.Name}"
            + (complete ? "; order complete." : "; more still expected."));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} received {Number} for order {Order}", actor.Session.Username, number, order.Number);
        return new GoodsReceiptResult(receipt.Id, number, pieces, receipt.LandedTotal, journal, complete);
    }

    /// <summary>Receipts of a supplier that no bill covers yet (to enter the supplier's bill).</summary>
    public async Task<IReadOnlyList<ReceiptItem>> GetUnbilledReceiptsAsync(Guid supplierId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        await using var db = dbFactory.CreateDbContext();
        var ids = await db.GoodsReceipts.AsNoTracking()
            .Where(r => r.SupplierId == supplierId && r.Status == DocumentStatus.Posted && !db.PurchaseInvoiceReceipts.Any(l => l.GoodsReceiptId == r.Id))
            .OrderBy(r => r.ReceivedDate).Select(r => r.Id).ToListAsync(cancellationToken);
        return await ReceiptItemsAsync(db, ids, CanSeeCost, cancellationToken);
    }

    /// <summary>
    /// Enters the supplier's bill for goods already received. The bill adds what is owed; the stock came in with the
    /// receipts. A receipt can be billed once only, and a bill number once per supplier.
    /// </summary>
    public async Task<PurchaseResult> EnterBillAsync(SupplierBillRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var receiptIds = (request.ReceiptIds ?? []).Distinct().ToList();
        if (receiptIds.Count == 0)
        {
            throw new AppValidationException("Choose the goods receipts this bill is for.");
        }

        if (string.IsNullOrWhiteSpace(request.SupplierInvoiceNumber))
        {
            throw new AppValidationException("Type the supplier's bill number.");
        }

        var discount = PurchasePosting.Amount(request.Discount, "The discount");
        var freight = PurchasePosting.Amount(request.Freight, "Freight");
        var tax = PurchasePosting.Amount(request.Tax, "Tax");
        var paid = PurchasePosting.Amount(request.AmountPaid, "The amount paid");
        PurchasePosting.NotFuture(request.InvoiceDate, Today, "bill date");
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingCreate, cancellationToken);
        if (paid > 0)
        {
            Demand(actor, Permissions.PurchasingSupplierPayment, "Recording a payment");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var supplier = await PurchasePosting.ActiveSupplierAsync(db, request.SupplierId, cancellationToken);
        var receipts = await db.GoodsReceipts.AsNoTracking().Include(r => r.Lines).Where(r => receiptIds.Contains(r.Id)).ToListAsync(cancellationToken);
        if (receipts.Count != receiptIds.Count || receipts.Any(r => r.SupplierId != supplier.Id || r.Status != DocumentStatus.Posted))
        {
            throw new AppValidationException("Choose goods receipts of this supplier.");
        }

        var billed = await db.PurchaseInvoiceReceipts.AsNoTracking().Where(l => receiptIds.Contains(l.GoodsReceiptId)).Select(l => l.GoodsReceiptId)
            .ToListAsync(cancellationToken);
        if (billed.Count > 0)
        {
            var numbers = string.Join(", ", receipts.Where(r => billed.Contains(r.Id)).Select(r => r.Number));
            throw new AppValidationException($"{numbers} already has a bill. A delivery can be billed only once.");
        }

        if (receipts.Max(r => r.ReceivedDate) > request.InvoiceDate.AddDays(365) || request.DueDate < request.InvoiceDate)
        {
            throw new AppValidationException("Check the bill date and the due date.");
        }

        await PurchasePosting.EnsureNotDuplicateAsync(db, supplier.Id, request.SupplierInvoiceNumber, supplier.Name, cancellationToken);
        var method = paid > 0 ? await PurchasePosting.PaymentMethodAsync(db, request.PaymentMethodId, request.PaymentReference, cancellationToken) : null;
        var grouped = receipts.SelectMany(r => r.Lines).GroupBy(l => (l.ProductVariantId, l.UnitCost))
            .Select(g => (g.Key.ProductVariantId, Quantity: g.Sum(l => l.QuantityReceived), g.Key.UnitCost)).ToList();
        var totals = PurchaseTotals.Of(grouped.Select(g => (g.Quantity, g.UnitCost)), discount, freight, tax);
        if (discount > totals.Subtotal)
        {
            throw new AppValidationException("The discount cannot be more than the value of the goods.");
        }

        if (paid > totals.Total)
        {
            throw new AppValidationException("The amount paid cannot be more than the bill. Record an advance on the supplier's page instead.");
        }

        var invoice = Guard.Domain(() =>
        {
            var created = new PurchaseInvoice(receipts[0].BranchId, supplier.Id, request.SupplierInvoiceNumber.Trim(), request.InvoiceDate,
                request.DueDate ?? request.InvoiceDate.AddDays(supplier.PaymentTermsDays));
            foreach (var line in grouped)
            {
                created.AddLine(line.ProductVariantId, line.Quantity, line.UnitCost);
            }

            created.SetCharges(discount, freight, tax);
            created.SetNotes(request.Notes);
            return created;
        });
        db.PurchaseInvoices.Add(invoice);
        await db.SaveChangesAsync(cancellationToken);
        var now = Now;
        var (number, _) = await PurchasePosting.PostBillAsync(db, invoice, receipts, supplier, actor.User.Id, now, cancellationToken);
        string? paymentNumber = null;
        if (method is not null)
        {
            var payment = Guard.Domain(() => new SupplierPayment(invoice.BranchId, supplier.Id, invoice.Id, method.Id, method.BankAccountId, paid, request.InvoiceDate,
                string.IsNullOrWhiteSpace(request.PaymentReference) ? null : request.PaymentReference.Trim(), request.IdempotencyKey));
            db.SupplierPayments.Add(payment);
            await db.SaveChangesAsync(cancellationToken);
            (paymentNumber, _) = await PurchasePosting.PostPaymentAsync(db, payment, supplier, method, number, Today, actor.User.Id, now, cancellationToken);
        }

        var balance = await PurchasePosting.BalanceAsync(db, supplier.Id, cancellationToken);
        var pieces = grouped.Sum(g => g.Quantity);
        var difference = totals.Total - receipts.Sum(r => r.LandedTotal);
        AuditTrail.Record(db, now, actor.Session, AuditActions.SupplierBillPosted, nameof(PurchaseInvoice), invoice.Id.ToString(),
            $"{number}: bill {invoice.SupplierInvoiceNumber} of {supplier.Name} for {string.Join(", ", receipts.Select(r => r.Number))}, total {PurchasePosting.Rs(totals.Total)}"
            + (difference == 0 ? string.Empty : $" ({PurchasePosting.Rs(Math.Abs(difference))} {(difference > 0 ? "more" : "less")} than received)")
            + (paymentNumber is null ? "." : $", paid {PurchasePosting.Rs(paid)} ({paymentNumber})."));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PurchaseResult(invoice.Id, number, null, paymentNumber, pieces, totals.Total, paid, totals.Total - paid, balance, CreditWarning(supplier, balance));
    }

    // ------------------------------------------------------------------ returns

    /// <summary>
    /// Sends pieces back to a supplier: they leave stock at average cost and the supplier's credit (the price paid, or
    /// the price typed) reduces what is owed. The difference goes to purchase price differences.
    /// </summary>
    public async Task<PurchaseReturnResult> ReturnAsync(PurchaseReturnRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lines = CheckLines(request.Lines?.Select(l => (l.VariantId, l.Quantity, l.UnitCost)).ToList() ?? []);
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new AppValidationException("Type why the goods go back (for example: damaged, wrong size, not ordered).");
        }

        PurchasePosting.NotFuture(request.ReturnDate, Today, "return date");
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.PurchasingSupplierReturn, cancellationToken);
        if (request.Lines!.Any(l => l.UnitCost is not null))
        {
            Demand(actor, Permissions.PurchasingViewSupplierCost, "Typing a return price");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var supplier = await PurchasePosting.ActiveSupplierAsync(db, request.SupplierId, cancellationToken);
        var warehouse = await StockAdjustmentService.ActiveBranchWarehouseAsync(db, request.WarehouseId, cancellationToken);
        var variantIds = lines.Select(l => l.VariantId).ToList();
        var variants = await InventoryPoster.VariantInfoAsync(db, variantIds, cancellationToken);
        if (variants.Count != variantIds.Count)
        {
            throw new AppValidationException("Some of the sizes or colours no longer exist. Search the article again.");
        }

        string? billNumber = null;
        if (request.PurchaseInvoiceId is { } invoiceId)
        {
            billNumber = await db.PurchaseInvoices.AsNoTracking().Where(i => i.Id == invoiceId && i.SupplierId == supplier.Id && i.Status == DocumentStatus.Posted)
                .Select(i => i.Number).SingleOrDefaultAsync(cancellationToken) ?? throw new AppValidationException("Choose a bill of this supplier.");
        }

        var lastCosts = await LastCostsAsync(db, supplier.Id, variantIds, cancellationToken);
        var purchaseReturn = Guard.Domain(() =>
        {
            var created = new PurchaseReturn(warehouse.BranchId, warehouse.Id, supplier.Id, request.PurchaseInvoiceId, request.ReturnDate, request.Reason.Trim());
            foreach (var line in request.Lines!)
            {
                var price = line.UnitCost ?? (lastCosts.TryGetValue(line.VariantId, out var last) ? last : variants[line.VariantId].CostPrice);
                created.AddLine(line.VariantId, line.Quantity, price);
            }

            return created;
        });
        db.PurchaseReturns.Add(purchaseReturn);
        await db.SaveChangesAsync(cancellationToken);
        var now = Now;
        var (number, journal) = await PurchasePosting.PostReturnAsync(db, purchaseReturn, supplier, warehouse.Name, actor.User.Id, now, cancellationToken);
        var balance = await PurchasePosting.BalanceAsync(db, supplier.Id, cancellationToken);
        var pieces = lines.Sum(l => l.Quantity);
        AuditTrail.Record(db, now, actor.Session, AuditActions.PurchaseReturnPosted, nameof(PurchaseReturn), purchaseReturn.Id.ToString(),
            $"{number}: {PurchasePosting.Pieces(pieces)} returned to {supplier.Name} from {warehouse.Name}" + (billNumber is null ? string.Empty : $" (bill {billNumber})")
            + $", credit {PurchasePosting.Rs(purchaseReturn.TotalAmount)}: {purchaseReturn.Reason}");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} returned {Pieces} pieces to a supplier ({Number})", actor.Session.Username, pieces, number);
        return new PurchaseReturnResult(purchaseReturn.Id, number, pieces, purchaseReturn.TotalAmount, purchaseReturn.StockValue, balance, journal);
    }

    public async Task<IReadOnlyList<PurchaseReturnItem>> GetReturnsAsync(Guid? supplierId = null, int take = 300, DateOnly? from = null, DateOnly? to = null,
        CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.PurchasingView);
        var canSeeCost = CanSeeCost;
        await using var db = dbFactory.CreateDbContext();
        var query = db.PurchaseReturns.AsNoTracking().Where(r => r.Status == DocumentStatus.Posted);
        if (supplierId is { } id)
        {
            query = query.Where(r => r.SupplierId == id);
        }

        if (from is { } start)
        {
            query = query.Where(r => r.ReturnDate >= start);
        }

        if (to is { } end)
        {
            query = query.Where(r => r.ReturnDate <= end);
        }

        var rows = await (
            from r in query
            join s in db.Suppliers.IgnoreQueryFilters() on r.SupplierId equals s.Id
            join w in db.Warehouses on r.WarehouseId equals w.Id
            orderby r.ReturnDate descending, r.PostedAtUtc descending
            select new { r.Id, r.Number, r.ReturnDate, r.SupplierId, Supplier = s.Name, Warehouse = w.Name, r.TotalAmount, r.Reason, r.PurchaseInvoiceId })
            .Take(Math.Clamp(take, 1, MaxList)).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.Id).ToList();
        var pieces = (await db.PurchaseReturnLines.AsNoTracking().Where(l => ids.Contains(l.PurchaseReturnId)).Select(l => new { l.PurchaseReturnId, l.Quantity })
            .ToListAsync(cancellationToken)).GroupBy(l => l.PurchaseReturnId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        var invoiceIds = rows.Where(r => r.PurchaseInvoiceId != null).Select(r => r.PurchaseInvoiceId!.Value).ToList();
        var bills = await db.PurchaseInvoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Number, cancellationToken);
        return [.. rows.Select(r => new PurchaseReturnItem(r.Id, r.Number, r.ReturnDate, r.SupplierId, r.Supplier, r.Warehouse, pieces.GetValueOrDefault(r.Id),
            canSeeCost ? r.TotalAmount : null, r.Reason, r.PurchaseInvoiceId is { } bill ? bills.GetValueOrDefault(bill) : null))];
    }

    // ------------------------------------------------------------------ helpers

    private static void Demand(Actor actor, string permission, string what)
    {
        if (!actor.Permissions.Contains(permission))
        {
            throw new PermissionDeniedException($"{what} needs the \"{Permissions.All[permission]}\" permission.") { Permission = permission };
        }
    }

    private static List<(Guid VariantId, int Quantity, decimal? UnitCost)> CheckLines(List<(Guid VariantId, int Quantity, decimal? UnitCost)> lines)
    {
        lines = [.. lines.Where(l => l.Quantity != 0)];
        if (lines.Count == 0)
        {
            throw new AppValidationException("Enter the number of pieces for at least one size.");
        }

        if (lines.Count > MaxLines)
        {
            throw new AppValidationException($"A purchase can have at most {MaxLines:N0} sizes and colours. Split it into several.");
        }

        if (lines.Any(l => l.Quantity < 0 || l.Quantity > StockService.MaxPairsPerLine))
        {
            throw new AppValidationException($"Type the number of pieces without a minus sign, at most {StockService.MaxPairsPerLine:N0} per size.");
        }

        if (lines.GroupBy(l => l.VariantId).Any(g => g.Count() > 1))
        {
            throw new AppValidationException("Each size and colour can appear only once.");
        }

        foreach (var cost in lines.Select(l => l.UnitCost).OfType<decimal>())
        {
            Guard.Domain(() => Check.UnitCost(cost, "The purchase price"));
            if (cost > Supplier.MaxAmount)
            {
                throw new AppValidationException("A purchase price is too large. Check the amount.");
            }
        }

        return lines;
    }

    private static async Task<Dictionary<Guid, VariantInfo>> CheckVariantsAsync(IAppDbContext db, IReadOnlyCollection<Guid> variantIds,
        CancellationToken cancellationToken)
    {
        var variants = await InventoryPoster.VariantInfoAsync(db, variantIds, cancellationToken);
        if (variants.Count != variantIds.Count)
        {
            throw new AppValidationException("Some of the sizes or colours no longer exist. Search the article again.");
        }

        if (variants.Values.FirstOrDefault(v => !v.ProductIsActive) is { } inactive)
        {
            throw new AppValidationException($"Article {inactive.ArticleNumber} is switched off. Switch it on before buying it.");
        }

        return variants;
    }

    private async Task<string> ApproveAsync(IAppDbContext db, PurchaseOrder order, string supplierName, Actor actor, DateTime now,
        CancellationToken cancellationToken)
    {
        var number = await StockService.NextNumberAsync(db, order.BranchId, DocumentType.PurchaseOrder, cancellationToken);
        Guard.Domain(() => order.Post(number, now, actor.User.Id));
        AuditTrail.Record(db, now, actor.Session, AuditActions.PurchaseOrderApproved, nameof(PurchaseOrder), order.Id.ToString(),
            $"{number}: order to {supplierName}, {PurchasePosting.Rs(order.TotalAmount)}.");
        logger.LogInformation("{User} approved purchase order {Number}", actor.Session.Username, number);
        return number;
    }

    /// <summary>New retail prices typed on the purchase, and the article's purchase cost (the supplier's latest price).</summary>
    private static async Task UpdatePricesAsync(IAppDbContext db, Actor actor, IReadOnlyList<PurchaseLineInput> lines, string invoiceNumber, DateTime now,
        CancellationToken cancellationToken)
    {
        var ids = lines.Select(l => l.VariantId).ToList();
        var variants = await db.ProductVariants.Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, cancellationToken);
        var productIds = variants.Values.Select(v => v.ProductId).Distinct().ToList();
        var minimums = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => (p.ArticleNumber, p.MinimumSalePrice), cancellationToken);
        var reason = $"Purchase {invoiceNumber}";
        foreach (var line in lines)
        {
            var variant = variants[line.VariantId];
            if (line.RetailPrice is { } price && price != variant.SalePrice)
            {
                Demand(actor, Permissions.InventoryChangePrices, "Changing a retail price");
                var (article, minimum) = minimums[variant.ProductId];
                if (minimum is { } floor && price < floor)
                {
                    throw new AppValidationException($"Article {article}: the price cannot be below its minimum selling price ({PurchasePosting.Rs(floor)}).");
                }

                var old = Guard.Domain(() => variant.ChangeSalePrice(price));
                db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.SalePrice, old, variant.SalePrice, now, actor.User.Id, reason));
            }

            var cost = Money.Round(line.UnitCost);
            if (cost != variant.CostPrice)
            {
                var old = Guard.Domain(() => variant.ChangeCostPrice(cost));
                db.PriceHistories.Add(new PriceHistory(variant.Id, PriceType.CostPrice, old, variant.CostPrice, now, actor.User.Id, reason));
            }
        }
    }

    private static string? CreditWarning(Supplier supplier, decimal balance) =>
        supplier.CreditLimit is { } limit && balance > limit
            ? $"{supplier.Name} is now owed {PurchasePosting.Rs(balance)}, above the credit limit of {PurchasePosting.Rs(limit)}."
            : null;

    /// <summary>The last price paid to the supplier for each size and colour.</summary>
    private static async Task<Dictionary<Guid, decimal>> LastCostsAsync(IAppDbContext db, Guid supplierId, IReadOnlyCollection<Guid> variantIds,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from l in db.PurchaseInvoiceLines.AsNoTracking()
            join i in db.PurchaseInvoices.AsNoTracking() on l.PurchaseInvoiceId equals i.Id
            where i.SupplierId == supplierId && i.Status == DocumentStatus.Posted && variantIds.Contains(l.ProductVariantId)
            select new { l.ProductVariantId, l.UnitCost, i.InvoiceDate, i.PostedAtUtc }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.ProductVariantId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.InvoiceDate).ThenByDescending(r => r.PostedAtUtc).First().UnitCost);
    }

    private async Task<List<PurchaseListItem>> ListItemsAsync(IAppDbContext db, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken)
    {
        var canSeeCost = CanSeeCost;
        var rows = await (
            from i in db.PurchaseInvoices.AsNoTracking()
            where invoiceIds.Contains(i.Id)
            join s in db.Suppliers.IgnoreQueryFilters() on i.SupplierId equals s.Id
            select new { i.Id, i.Number, i.InvoiceDate, i.SupplierId, Supplier = s.Name, i.SupplierInvoiceNumber, i.TotalAmount, i.DueDate, i.PostedAtUtc })
            .ToListAsync(cancellationToken);
        var pieces = (await db.PurchaseInvoiceLines.AsNoTracking().Where(l => invoiceIds.Contains(l.PurchaseInvoiceId)).Select(l => new { l.PurchaseInvoiceId, l.Quantity })
            .ToListAsync(cancellationToken)).GroupBy(l => l.PurchaseInvoiceId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        var receipts = (await (
                from link in db.PurchaseInvoiceReceipts.AsNoTracking()
                where invoiceIds.Contains(link.PurchaseInvoiceId)
                join r in db.GoodsReceipts.AsNoTracking() on link.GoodsReceiptId equals r.Id
                select new { link.PurchaseInvoiceId, r.Number }).ToListAsync(cancellationToken))
            .GroupBy(r => r.PurchaseInvoiceId).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(r => r.Number).Order(StringComparer.Ordinal)));
        Dictionary<Guid, decimal> open = [];
        if (canSeeCost)
        {
            var allocation = await SupplierService.AllocateAsync(db, rows.Select(r => r.SupplierId).Distinct().ToList(), cancellationToken);
            open = allocation.Values.SelectMany(a => a.Credits).Where(c => invoiceIds.Contains(c.DocumentId)).ToDictionary(c => c.DocumentId, c => c.Open);
        }

        return [.. rows.OrderByDescending(r => r.InvoiceDate).ThenByDescending(r => r.PostedAtUtc).Select(r => new PurchaseListItem(r.Id, r.Number, r.InvoiceDate,
            r.SupplierId, r.Supplier, r.SupplierInvoiceNumber, pieces.GetValueOrDefault(r.Id), canSeeCost ? r.TotalAmount : null,
            canSeeCost ? r.TotalAmount - open.GetValueOrDefault(r.Id) : null, r.DueDate, receipts.GetValueOrDefault(r.Id)))];
    }

    private static async Task<List<SupplierPaymentItem>> PaymentItemsAsync(IAppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = await (
            from p in db.SupplierPayments.AsNoTracking()
            where ids.Contains(p.Id)
            join s in db.Suppliers.IgnoreQueryFilters() on p.SupplierId equals s.Id
            join m in db.PaymentMethods.IgnoreQueryFilters() on p.PaymentMethodId equals m.Id
            select new { p.Id, p.Number, p.PaymentDate, p.SupplierId, Supplier = s.Name, p.Amount, Method = m.Name, p.Reference, p.Notes })
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.PaymentDate).Select(r => new SupplierPaymentItem(r.Id, r.Number, r.PaymentDate, r.SupplierId, r.Supplier, r.Amount, r.Method,
            r.Reference, null, r.Notes, null))];
    }

    private static async Task<Dictionary<Guid, int>> ReceivedByLineAsync(IAppDbContext db, Guid orderId, CancellationToken cancellationToken) =>
        (await (
            from l in db.GoodsReceiptLines.AsNoTracking()
            join r in db.GoodsReceipts.AsNoTracking() on l.GoodsReceiptId equals r.Id
            where r.PurchaseOrderId == orderId && r.Status == DocumentStatus.Posted && l.PurchaseOrderLineId != null
            select new { Line = l.PurchaseOrderLineId!.Value, l.QuantityReceived }).ToListAsync(cancellationToken))
        .GroupBy(r => r.Line).ToDictionary(g => g.Key, g => g.Sum(r => r.QuantityReceived));

    private async Task<List<PurchaseOrderListItem>> OrderItemsAsync(IAppDbContext db, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
    {
        var canSeeCost = CanSeeCost;
        var rows = await (
            from o in db.PurchaseOrders.AsNoTracking()
            where orderIds.Contains(o.Id)
            join s in db.Suppliers.IgnoreQueryFilters() on o.SupplierId equals s.Id
            select new { o.Id, o.Number, o.OrderDate, o.ExpectedDate, o.SupplierId, Supplier = s.Name, o.TotalAmount, o.Status, o.Notes, o.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        var ordered = (await db.PurchaseOrderLines.AsNoTracking().Where(l => orderIds.Contains(l.PurchaseOrderId)).Select(l => new { l.PurchaseOrderId, l.QuantityOrdered })
            .ToListAsync(cancellationToken)).GroupBy(l => l.PurchaseOrderId).ToDictionary(g => g.Key, g => g.Sum(l => l.QuantityOrdered));
        var received = (await (
                from l in db.GoodsReceiptLines.AsNoTracking()
                join r in db.GoodsReceipts.AsNoTracking() on l.GoodsReceiptId equals r.Id
                where r.PurchaseOrderId != null && orderIds.Contains(r.PurchaseOrderId.Value) && r.Status == DocumentStatus.Posted
                select new { Order = r.PurchaseOrderId!.Value, l.QuantityReceived }).ToListAsync(cancellationToken))
            .GroupBy(r => r.Order).ToDictionary(g => g.Key, g => g.Sum(r => r.QuantityReceived));
        var closed = (await db.PurchaseOrderClosures.AsNoTracking().Where(c => orderIds.Contains(c.PurchaseOrderId)).Select(c => c.PurchaseOrderId)
            .ToListAsync(cancellationToken)).ToHashSet();
        return [.. rows.OrderByDescending(r => r.OrderDate).ThenByDescending(r => r.CreatedAtUtc).Select(r =>
        {
            var total = ordered.GetValueOrDefault(r.Id);
            var got = received.GetValueOrDefault(r.Id);
            var stage = r.Status switch
            {
                DocumentStatus.Draft => OrderStage.Draft,
                DocumentStatus.Cancelled => OrderStage.Cancelled,
                _ when got >= total => OrderStage.Received,
                _ when closed.Contains(r.Id) => OrderStage.Closed,
                _ when got > 0 => OrderStage.PartlyReceived,
                _ => OrderStage.Approved,
            };
            return new PurchaseOrderListItem(r.Id, r.Number, r.OrderDate, r.ExpectedDate, r.SupplierId, r.Supplier, total, got, canSeeCost ? r.TotalAmount : null,
                stage, r.Notes);
        })];
    }

    private static async Task<List<ReceiptItem>> ReceiptItemsAsync(IAppDbContext db, IReadOnlyCollection<Guid> receiptIds, bool canSeeCost,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from r in db.GoodsReceipts.AsNoTracking()
            where receiptIds.Contains(r.Id)
            join w in db.Warehouses on r.WarehouseId equals w.Id
            select new { r.Id, r.Number, r.ReceivedDate, Warehouse = w.Name, r.LandedTotal, r.DiscountAmount, r.FreightAmount, r.TaxAmount, r.SupplierDeliveryNote })
            .ToListAsync(cancellationToken);
        var pieces = (await db.GoodsReceiptLines.AsNoTracking().Where(l => receiptIds.Contains(l.GoodsReceiptId)).Select(l => new { l.GoodsReceiptId, l.QuantityReceived })
            .ToListAsync(cancellationToken)).GroupBy(l => l.GoodsReceiptId).ToDictionary(g => g.Key, g => g.Sum(l => l.QuantityReceived));
        var bills = await (
            from link in db.PurchaseInvoiceReceipts.AsNoTracking()
            where receiptIds.Contains(link.GoodsReceiptId)
            join i in db.PurchaseInvoices.AsNoTracking() on link.PurchaseInvoiceId equals i.Id
            select new { link.GoodsReceiptId, i.Number }).ToDictionaryAsync(b => b.GoodsReceiptId, b => b.Number, cancellationToken);
        return [.. rows.OrderBy(r => r.ReceivedDate).ThenBy(r => r.Number, StringComparer.Ordinal).Select(r => new ReceiptItem(r.Id, r.Number, r.ReceivedDate,
            r.Warehouse, pieces.GetValueOrDefault(r.Id), canSeeCost ? r.LandedTotal : null, canSeeCost ? r.DiscountAmount : null,
            canSeeCost ? r.FreightAmount : null, canSeeCost ? r.TaxAmount : null, bills.GetValueOrDefault(r.Id), r.SupplierDeliveryNote))];
    }
}

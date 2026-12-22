using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Inventory;

public sealed record TransferLineInput(Guid VariantId, int Quantity);

public sealed record TransferRequest(Guid FromWarehouseId, Guid ToWarehouseId, IReadOnlyList<TransferLineInput> Lines, string? Notes = null);

/// <summary>Pieces that arrived for one line of a dispatched transfer.</summary>
public sealed record TransferReceiptLine(Guid LineId, int ReceivedQuantity);

public enum TransferListFilter
{
    /// <summary>Not yet completed or cancelled.</summary>
    Open = 0,

    /// <summary>On the way to, or to be received at, this branch.</summary>
    Incoming = 1,
    Completed = 2,
    All = 3,
}

public sealed record TransferListItem(Guid Id, string? Number, DateTime CreatedAtUtc, string From, string To, TransferStage Stage, bool IsBranchTransfer,
    int Lines, int Pieces, int? Received, string? CreatedBy, bool IsFromThisBranch, bool IsToThisBranch, string? Notes)
{
    public string StageText => StockTransfer.Describe(Stage);
    public int Missing => Received is { } r ? Pieces - r : 0;
}

public sealed record TransferLineItem(Guid LineId, Guid VariantId, string ArticleNumber, string ProductName, string Variant, string Sku, int Quantity, int? Received,
    int AvailableAtSource, decimal? UnitCost, decimal? Value);

public sealed record TransferDetails(TransferListItem Summary, IReadOnlyList<TransferLineItem> Lines, string? ApprovedBy, DateTime? ApprovedAtUtc,
    string? DispatchedBy, DateTime? DispatchedAtUtc, string? ReceivedBy, DateTime? ReceivedAtUtc, decimal? Value, decimal? ShortValue);

/// <summary>The operations of <see cref="StockTransferService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IStockTransferService
{
    Task<Guid> CreateAsync(TransferRequest request, CancellationToken cancellationToken = default);
    Task<string> ApproveAsync(Guid transferId, CancellationToken cancellationToken = default);
    Task DispatchAsync(Guid transferId, CancellationToken cancellationToken = default);
    Task<TransferStage> ReceiveAsync(Guid transferId, IReadOnlyList<TransferReceiptLine> received, CancellationToken cancellationToken = default);
    Task CompleteAsync(Guid transferId, CancellationToken cancellationToken = default);
    Task CancelAsync(Guid transferId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TransferListItem>> GetListAsync(TransferListFilter filter = TransferListFilter.Open, int take = 300,
            CancellationToken cancellationToken = default);
    Task<TransferDetails> GetDetailsAsync(Guid transferId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stock transfers between locations, also between branches: Draft → Approved → Dispatched → Received → Completed.
/// Approving reserves the pieces at the source; dispatching takes them out of the source and holds them as
/// in-transit stock of the destination (Goods in transit in the accounts); receiving puts what arrived into the
/// destination; completing writes off anything that never arrived (with a manager's approval).
/// </summary>
public sealed class StockTransferService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<StockTransferService> logger) : IStockTransferService
{
    public const int MaxLines = 2000;

    /// <summary>Prepares a transfer (a draft: nothing moves until it is approved and dispatched).</summary>
    public async Task<Guid> CreateAsync(TransferRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lines = (request.Lines ?? []).Where(l => l.Quantity != 0).ToList();
        if (lines.Count == 0)
        {
            throw new AppValidationException("Enter the number of pairs to send for at least one size.");
        }

        if (lines.Any(l => l.Quantity < 0))
        {
            throw new AppValidationException("Type the number of pairs to send without a minus sign.");
        }

        if (lines.Count > MaxLines || lines.Any(l => l.Quantity > StockService.MaxPairsPerLine))
        {
            throw new AppValidationException($"A transfer can have at most {MaxLines:N0} sizes and colours and {StockService.MaxPairsPerLine:N0} pairs per size.");
        }

        if (lines.GroupBy(l => l.VariantId).Any(g => g.Count() > 1))
        {
            throw new AppValidationException("Each size and colour can appear only once.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryTransferStock, cancellationToken);
        var from = await StockAdjustmentService.ActiveBranchWarehouseAsync(db, request.FromWarehouseId, cancellationToken);
        var to = await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == request.ToWarehouseId && w.IsActive, cancellationToken)
            ?? throw new AppValidationException("Choose where the stock goes.");
        if (from.Id == to.Id)
        {
            throw new AppValidationException("Choose two different locations for a transfer.");
        }

        var variants = await InventoryPoster.VariantInfoAsync(db, lines.Select(l => l.VariantId).ToList(), cancellationToken);
        if (variants.Count != lines.Count)
        {
            throw new AppValidationException("Some of the sizes or colours no longer exist. Search the article again.");
        }

        await EnsureAvailableAsync(db, from, lines.Select(l => (l.VariantId, l.Quantity)).ToList(), variants, cancellationToken);
        var transfer = new StockTransfer(from.BranchId, from.Id, to.BranchId, to.Id, DateOnly.FromDateTime(displayTimeZone.ToLocal(now)));
        Guard.Domain(() =>
        {
            transfer.SetNotes(request.Notes);
            foreach (var line in lines)
            {
                transfer.AddLine(line.VariantId, line.Quantity);
            }
        });
        db.StockTransfers.Add(transfer);
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockTransferCreated, nameof(StockTransfer), transfer.Id.ToString(),
            $"Prepared a transfer of {lines.Sum(l => l.Quantity)} piece(s) in {lines.Count} item(s) from {from.Name} to {to.Name}.");
        await db.SaveChangesAsync(cancellationToken);
        return transfer.Id;
    }

    /// <summary>Approves a draft: it gets its number and the pieces are reserved at the source so nobody sells them.</summary>
    public async Task<string> ApproveAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryApproveTransfer, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var transfer = await LoadAsync(db, transferId, sending: true, cancellationToken);
        var from = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == transfer.FromWarehouseId, cancellationToken);
        if (!from.IsActive)
        {
            throw new AppValidationException($"{from.Name} is switched off.");
        }

        var number = await StockService.NextNumberAsync(db, transfer.BranchId, DocumentType.StockTransfer, cancellationToken);
        Guard.Domain(() => transfer.Approve(number, actor.User.Id, now));
        await InventoryPoster.ReserveAsync(db, transfer.FromWarehouseId, [.. transfer.Lines.Select(l => (l.ProductVariantId, l.Quantity))],
            ReservationReason.StockTransfer, transfer.Id, cancellationToken);
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockTransferApproved, nameof(StockTransfer), transfer.Id.ToString(),
            $"{number}: approved; {transfer.Lines.Sum(l => l.Quantity)} piece(s) reserved at {from.Name}.");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return number;
    }

    /// <summary>The stock leaves the source: it is now in transit to the destination (Goods in transit in the accounts).</summary>
    public async Task DispatchAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryTransferStock, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var transfer = await LoadAsync(db, transferId, sending: true, cancellationToken);
        if (transfer.Stage != TransferStage.Approved)
        {
            throw new AppValidationException(transfer.Stage == TransferStage.Draft
                ? "The transfer must be approved before the stock is sent."
                : $"This transfer is {StockTransfer.Describe(transfer.Stage).ToLowerInvariant()} already.");
        }

        var from = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == transfer.FromWarehouseId, cancellationToken);
        var to = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == transfer.ToWarehouseId, cancellationToken);
        await InventoryPoster.ReleaseAsync(db, transfer.Id, now, cancellationToken);
        var type = transfer.IsBranchTransfer ? InventoryTransactionType.BranchTransferOut : InventoryTransactionType.TransferOut;
        var context = new StockPostingContext(DocumentType.StockTransfer, transfer.Id, transfer.Number, actor.User.Id, transfer.ApprovedByUserId, now,
            DateOnly.FromDateTime(displayTimeZone.ToLocal(now)));
        var reason = $"Sent to {to.Name}";
        var outs = await InventoryPoster.PostAsync(db, context,
            [.. transfer.Lines.Select(l => new StockChange(from.Id, l.ProductVariantId, StockState.Good, type, -l.Quantity)
            {
                LineId = l.Id,
                FromWarehouseId = from.Id,
                ToWarehouseId = to.Id,
                Reason = reason,
            })],
            cancellationToken);
        await InventoryPoster.PostAsync(db, context,
            [.. outs.Select(o => new StockChange(to.Id, o.Change.VariantId, StockState.InTransit, type, -o.Change.QuantityChange)
            {
                UnitCost = o.Value.UnitCost,
                Value = -o.Value.Value,
                LineId = o.Change.LineId,
                FromWarehouseId = from.Id,
                ToWarehouseId = to.Id,
                Reason = $"On the way from {from.Name}",
            })],
            cancellationToken);
        Guard.Domain(() =>
        {
            foreach (var posted in outs)
            {
                transfer.RecordDispatch(transfer.Lines.Single(l => l.Id == posted.Change.LineId), posted.Value.UnitCost, -posted.Value.Value);
            }

            transfer.Dispatch(actor.User.Id, now);
        });
        var value = -outs.Sum(o => o.Value.Value);
        var journal = await InventoryJournal.PostAsync(db, transfer.BranchId, context.BusinessDate, $"{transfer.Number}: stock sent from {from.Name} to {to.Name}",
            DocumentType.StockTransfer, transfer.Id, [new InventoryJournalLine(SystemAccounts.GoodsInTransit, SystemAccounts.Inventory, value)], now, actor.User.Id,
            cancellationToken);
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockTransferDispatched, nameof(StockTransfer), transfer.Id.ToString(),
            $"{transfer.Number}: {transfer.Lines.Sum(l => l.Quantity)} piece(s) sent from {from.Name} to {to.Name}" + (journal is null ? "." : $"; journal {journal}."));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} dispatched transfer {Number}", actor.Session.Username, transfer.Number);
    }

    /// <summary>
    /// The destination records what arrived. The pieces received enter its stock; when everything arrived the
    /// transfer is completed at once, otherwise it waits for a manager to complete it (writing off the rest).
    /// </summary>
    public async Task<TransferStage> ReceiveAsync(Guid transferId, IReadOnlyList<TransferReceiptLine> received, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(received);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryTransferStock, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var transfer = await LoadAsync(db, transferId, sending: false, cancellationToken);
        if (transfer.Stage != TransferStage.Dispatched)
        {
            throw new AppValidationException(transfer.Stage is TransferStage.Draft or TransferStage.Approved
                ? "The stock has not been sent yet."
                : $"This transfer is {StockTransfer.Describe(transfer.Stage).ToLowerInvariant()} already.");
        }

        var quantities = received.GroupBy(r => r.LineId).ToDictionary(g => g.Key, g => g.Last().ReceivedQuantity);
        if (quantities.Keys.Any(id => transfer.Lines.All(l => l.Id != id)))
        {
            throw new AppValidationException("The transfer changed. Open it again.");
        }

        var from = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == transfer.FromWarehouseId, cancellationToken);
        var to = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == transfer.ToWarehouseId, cancellationToken);
        var type = transfer.IsBranchTransfer ? InventoryTransactionType.BranchTransferIn : InventoryTransactionType.TransferIn;
        var businessDate = DateOnly.FromDateTime(displayTimeZone.ToLocal(now));
        var context = new StockPostingContext(DocumentType.StockTransfer, transfer.Id, transfer.Number, actor.User.Id, transfer.ApprovedByUserId, now, businessDate);
        var arrivals = new List<(StockTransferLine Line, int Quantity, decimal Value)>();
        foreach (var line in transfer.Lines)
        {
            // A line without an entry arrived in full.
            var quantity = quantities.TryGetValue(line.Id, out var q) ? q : line.Quantity;
            if (quantity < 0 || quantity > line.Quantity)
            {
                throw new AppValidationException($"Enter from 0 to {line.Quantity} pieces received for each line.");
            }

            var value = quantity == line.Quantity ? line.DispatchedValue : Math.Min(line.DispatchedValue, Money.Round(quantity * (line.DispatchedAtCost ?? 0)));
            arrivals.Add((line, quantity, value));
        }

        var moving = arrivals.Where(a => a.Quantity > 0).ToList();
        await InventoryPoster.PostAsync(db, context,
            [.. moving.Select(a => new StockChange(to.Id, a.Line.ProductVariantId, StockState.InTransit, type, -a.Quantity)
            {
                UnitCost = a.Line.DispatchedAtCost, Value = a.Value, LineId = a.Line.Id, FromWarehouseId = from.Id, ToWarehouseId = to.Id, Reason = $"Arrived from {from.Name}",
            })],
            cancellationToken);
        await InventoryPoster.PostAsync(db, context,
            [.. moving.Select(a => new StockChange(to.Id, a.Line.ProductVariantId, StockState.Good, type, a.Quantity)
            {
                UnitCost = a.Line.DispatchedAtCost, Value = a.Value, LineId = a.Line.Id, FromWarehouseId = from.Id, ToWarehouseId = to.Id, Reason = $"Received from {from.Name}",
            })],
            cancellationToken);
        Guard.Domain(() =>
        {
            foreach (var arrival in arrivals)
            {
                transfer.RecordReceipt(arrival.Line, arrival.Quantity, arrival.Value);
            }

            transfer.Receive(actor.User.Id, now);
        });
        await db.SaveChangesAsync(cancellationToken); // received quantities are saved while the document is a draft
        var journal = await InventoryJournal.PostAsync(db, transfer.ToBranchId, businessDate, $"{transfer.Number}: stock received at {to.Name} from {from.Name}",
            DocumentType.StockTransfer, transfer.Id, [new InventoryJournalLine(SystemAccounts.Inventory, SystemAccounts.GoodsInTransit, arrivals.Sum(a => a.Value))],
            now, actor.User.Id, cancellationToken);
        var pieces = arrivals.Sum(a => a.Quantity);
        var shortPieces = transfer.Lines.Sum(l => l.ShortQuantity);
        if (shortPieces == 0)
        {
            Guard.Domain(() => transfer.Complete(now, actor.User.Id));
        }

        AuditTrail.Record(db, now, actor.Session, AuditActions.StockTransferReceived, nameof(StockTransfer), transfer.Id.ToString(),
            $"{transfer.Number}: {pieces} piece(s) received at {to.Name}" + (shortPieces == 0 ? "; complete." : $"; {shortPieces} piece(s) did not arrive.")
            + (journal is null ? string.Empty : $" Journal {journal}."));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} received transfer {Number}: {Pieces} pieces, {Short} short", actor.Session.Username, transfer.Number, pieces, shortPieces);
        return transfer.Stage;
    }

    /// <summary>A manager completes a received transfer: the pieces that never arrived are written off as missing.</summary>
    public async Task CompleteAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryApproveTransfer, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var transfer = await LoadAsync(db, transferId, sending: null, cancellationToken);
        if (transfer.Stage != TransferStage.Received)
        {
            throw new AppValidationException($"Only a received transfer can be completed; this one is {StockTransfer.Describe(transfer.Stage).ToLowerInvariant()}.");
        }

        var from = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == transfer.FromWarehouseId, cancellationToken);
        var to = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == transfer.ToWarehouseId, cancellationToken);
        var businessDate = DateOnly.FromDateTime(displayTimeZone.ToLocal(now));
        var context = new StockPostingContext(DocumentType.StockTransfer, transfer.Id, transfer.Number, actor.User.Id, actor.User.Id, now, businessDate);
        var shortLines = transfer.Lines.Where(l => l.ShortQuantity > 0).ToList();
        await InventoryPoster.PostAsync(db, context,
            [.. shortLines.Select(l => new StockChange(to.Id, l.ProductVariantId, StockState.InTransit, InventoryTransactionType.Missing, -l.ShortQuantity)
            {
                UnitCost = l.DispatchedAtCost, Value = l.ShortValue, LineId = l.Id, FromWarehouseId = from.Id, Reason = $"Never arrived from {from.Name}",
            })],
            cancellationToken);
        var lost = shortLines.Sum(l => l.ShortValue);
        var journal = await InventoryJournal.PostAsync(db, transfer.ToBranchId, businessDate, $"{transfer.Number}: pieces that never arrived at {to.Name}",
            DocumentType.StockTransfer, transfer.Id, [new InventoryJournalLine(SystemAccounts.InventoryAdjustments, SystemAccounts.GoodsInTransit, lost)], now,
            actor.User.Id, cancellationToken);
        Guard.Domain(() => transfer.Complete(now, actor.User.Id));
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockTransferCompleted, nameof(StockTransfer), transfer.Id.ToString(),
            $"{transfer.Number}: completed; {shortLines.Sum(l => l.ShortQuantity)} piece(s) written off as missing" + (journal is null ? "." : $"; journal {journal}."));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Cancels a draft or approved transfer (before the stock left); reserved pieces become available again.</summary>
    public async Task CancelAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryTransferStock, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var transfer = await LoadAsync(db, transferId, sending: true, cancellationToken);
        await InventoryPoster.ReleaseAsync(db, transfer.Id, now, cancellationToken);
        Guard.Domain(transfer.CancelTransfer);
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockTransferCancelled, nameof(StockTransfer), transfer.Id.ToString(),
            $"{transfer.Number ?? "Draft transfer"} cancelled.");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TransferListItem>> GetListAsync(TransferListFilter filter = TransferListFilter.Open, int take = 300,
        CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var query = db.StockTransfers.AsNoTracking().Where(t => t.BranchId == branch.Id || (t.ToBranchId == branch.Id && t.Stage != TransferStage.Draft
            && t.Stage != TransferStage.Cancelled));
        query = filter switch
        {
            TransferListFilter.Open => query.Where(t => t.Stage != TransferStage.Completed && t.Stage != TransferStage.Cancelled),
            TransferListFilter.Incoming => query.Where(t => t.ToBranchId == branch.Id && (t.Stage == TransferStage.Dispatched || t.Stage == TransferStage.Received)),
            TransferListFilter.Completed => query.Where(t => t.Stage == TransferStage.Completed || t.Stage == TransferStage.Cancelled),
            _ => query,
        };
        return await ItemsAsync(db, query.OrderByDescending(t => t.CreatedAtUtc).Take(Math.Clamp(take, 1, 2000)), branch.Id, cancellationToken);
    }

    public async Task<TransferDetails> GetDetailsAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = userContext.HasPermission(Permissions.DashboardPurchaseCosts);
        await using var db = dbFactory.CreateDbContext();
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var transfer = await db.StockTransfers.AsNoTracking().Include(t => t.Lines).SingleOrDefaultAsync(t => t.Id == transferId, cancellationToken)
            ?? throw new NotFoundException("The transfer no longer exists.");
        if (transfer.BranchId != branch.Id && transfer.ToBranchId != branch.Id)
        {
            throw new NotFoundException("The transfer belongs to other branches.");
        }

        var summary = (await ItemsAsync(db, db.StockTransfers.AsNoTracking().Where(t => t.Id == transferId), branch.Id, cancellationToken)).Single();
        var variantIds = transfer.Lines.Select(l => l.ProductVariantId).ToList();
        var variants = await InventoryPoster.VariantInfoAsync(db, variantIds, cancellationToken);
        var available = await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == transfer.FromWarehouseId && variantIds.Contains(b.ProductVariantId))
            .ToDictionaryAsync(b => b.ProductVariantId, b => b.QuantityOnHand - b.QuantityReserved, cancellationToken);
        var dispatched = transfer.Stage is TransferStage.Dispatched or TransferStage.Received or TransferStage.Completed;
        var lines = transfer.Lines
            .OrderBy(l => variants.GetValueOrDefault(l.ProductVariantId)?.ArticleNumber).ThenBy(l => variants.GetValueOrDefault(l.ProductVariantId)?.Colour)
            .ThenBy(l => variants.GetValueOrDefault(l.ProductVariantId)?.SizeOrder)
            .Select(l =>
            {
                var v = variants.GetValueOrDefault(l.ProductVariantId);
                return new TransferLineItem(l.Id, l.ProductVariantId, v?.ArticleNumber ?? string.Empty, v?.ProductName ?? string.Empty, v?.Label ?? string.Empty,
                    v?.Sku ?? string.Empty, l.Quantity, l.ReceivedQuantity, available.GetValueOrDefault(l.ProductVariantId),
                    canSeeCost && dispatched ? l.DispatchedAtCost : null, canSeeCost && dispatched ? l.DispatchedValue : null);
            }).ToList();
        var userIds = new[] { transfer.ApprovedByUserId, transfer.DispatchedByUserId, transfer.ReceivedByUserId }.OfType<Guid>().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        string? Name(Guid? id) => id is { } x ? users.GetValueOrDefault(x) : null;
        return new TransferDetails(summary, lines, Name(transfer.ApprovedByUserId), transfer.ApprovedAtUtc, Name(transfer.DispatchedByUserId), transfer.DispatchedAtUtc,
            Name(transfer.ReceivedByUserId), transfer.ReceivedAtUtc, canSeeCost && dispatched ? transfer.Lines.Sum(l => l.DispatchedValue) : null,
            canSeeCost && transfer.Stage is TransferStage.Received or TransferStage.Completed ? transfer.Lines.Sum(l => l.ShortValue) : null);
    }

    private static async Task<List<TransferListItem>> ItemsAsync(IAppDbContext db, IQueryable<StockTransfer> query, Guid branchId, CancellationToken cancellationToken)
    {
        var rows = await query.Select(t => new
            {
                t.Id, t.Number, t.CreatedAtUtc, t.FromWarehouseId, t.ToWarehouseId, t.BranchId, t.ToBranchId, t.Stage, t.Notes,
                Lines = t.Lines.Count,
                Pieces = t.Lines.Sum(l => l.Quantity),
                Received = t.Lines.Sum(l => l.ReceivedQuantity ?? 0),
                CreatedBy = db.Users.Where(u => u.Id == t.CreatedByUserId).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var warehouseIds = rows.SelectMany(r => new[] { r.FromWarehouseId, r.ToWarehouseId }).Distinct().ToList();
        var names = await db.Warehouses.IgnoreQueryFilters().AsNoTracking().Where(w => warehouseIds.Contains(w.Id))
            .Select(w => new { w.Id, w.Name, w.BranchId, Branch = db.Branches.IgnoreQueryFilters().Where(b => b.Id == w.BranchId).Select(b => b.Name).FirstOrDefault() })
            .ToDictionaryAsync(w => w.Id, cancellationToken);
        string Name(Guid id) => names.TryGetValue(id, out var w) ? (w.BranchId == branchId ? w.Name : $"{w.Name} ({w.Branch})") : string.Empty;
        return [.. rows.Select(r => new TransferListItem(r.Id, r.Number, r.CreatedAtUtc, Name(r.FromWarehouseId), Name(r.ToWarehouseId), r.Stage,
            r.BranchId != r.ToBranchId, r.Lines, r.Pieces, r.Stage is TransferStage.Received or TransferStage.Completed ? r.Received : null, r.CreatedBy,
            r.BranchId == branchId, r.ToBranchId == branchId, r.Notes))];
    }

    /// <param name="sending">True: only the sending branch may do it; false: only the receiving branch; null: either.</param>
    private static async Task<StockTransfer> LoadAsync(IAppDbContext db, Guid transferId, bool? sending, CancellationToken cancellationToken)
    {
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var transfer = await db.StockTransfers.Include(t => t.Lines).SingleOrDefaultAsync(t => t.Id == transferId, cancellationToken)
            ?? throw new NotFoundException("The transfer no longer exists.");
        if (sending == true && transfer.BranchId != branch.Id)
        {
            throw new AppValidationException("Only the sending branch can do this. The stock is received at this branch when it arrives.");
        }

        if (sending == false && transfer.ToBranchId != branch.Id)
        {
            throw new AppValidationException("The stock is received by the branch it was sent to.");
        }

        if (sending is null && transfer.BranchId != branch.Id && transfer.ToBranchId != branch.Id)
        {
            throw new NotFoundException("The transfer belongs to other branches.");
        }

        return transfer;
    }

    private static async Task EnsureAvailableAsync(IAppDbContext db, Warehouse from, IReadOnlyList<(Guid VariantId, int Quantity)> items,
        IReadOnlyDictionary<Guid, VariantInfo> variants, CancellationToken cancellationToken)
    {
        var ids = items.Select(i => i.VariantId).ToList();
        var balances = await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == from.Id && ids.Contains(b.ProductVariantId))
            .ToDictionaryAsync(b => b.ProductVariantId, b => b.QuantityOnHand - b.QuantityReserved, cancellationToken);
        foreach (var (variantId, quantity) in items)
        {
            var have = balances.GetValueOrDefault(variantId);
            if (quantity > have)
            {
                throw new AppValidationException(InventoryPoster.NotEnoughMessage(variants[variantId], from.Name, StockState.Good, have, quantity));
            }
        }
    }
}

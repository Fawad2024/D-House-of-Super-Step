using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Inventory;

/// <summary>
/// One size and colour of an adjustment. For reasons that only add or only remove pairs, type the number of pairs
/// (positive); for "Correction" and "Other" type + to add and − to remove.
/// </summary>
public sealed record AdjustmentLineInput(Guid VariantId, int Quantity);

public sealed record AdjustmentRequest(Guid WarehouseId, AdjustmentReason Reason, IReadOnlyList<AdjustmentLineInput> Lines, string? Notes = null);

/// <summary>What happened: posted at once (with its number) or sent for approval.</summary>
public sealed record AdjustmentResult(Guid Id, string? Number, bool IsPosted, int Pieces, string? JournalNumber);

public enum AdjustmentListFilter
{
    All = 0,
    AwaitingApproval = 1,
    Posted = 2,
    Rejected = 3,
}

public sealed record AdjustmentListItem(Guid Id, string? Number, DateTime CreatedAtUtc, string Warehouse, AdjustmentReason Reason, string Status, int Lines,
    int PiecesChanged, string? RequestedBy, string? ApprovedBy, decimal? Value, bool IsAwaitingApproval, string? Notes)
{
    public string ReasonText => AdjustmentReasons.Describe(Reason);
}

public sealed record AdjustmentLineItem(string ArticleNumber, string ProductName, string Variant, string Sku, int QuantityChange, decimal? UnitCost, decimal? Value);

public sealed record AdjustmentDetails(AdjustmentListItem Summary, IReadOnlyList<AdjustmentLineItem> Lines, string? RejectionReason, string? JournalNumber);

/// <summary>The operations of <see cref="StockAdjustmentService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IStockAdjustmentService
{
    Task<AdjustmentResult> SubmitAsync(AdjustmentRequest request, CancellationToken cancellationToken = default);
    Task<AdjustmentResult> ApproveAsync(Guid adjustmentId, CancellationToken cancellationToken = default);
    Task RejectAsync(Guid adjustmentId, string? reason, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AdjustmentListItem>> GetListAsync(AdjustmentListFilter filter = AdjustmentListFilter.All, int take = 300,
            CancellationToken cancellationToken = default);
    Task<AdjustmentDetails> GetDetailsAsync(Guid adjustmentId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stock adjustments: damaged, missing, found, written-off, repaired and sample pairs and corrections. Someone with
/// "Adjust stock" prepares one; when they may also approve adjustments it is posted at once, otherwise it waits for a
/// manager, who approves (posts) or rejects it. Posting moves the stock, adds the ledger rows and posts the gain or
/// loss to the accounts, in one transaction.
/// </summary>
public sealed class StockAdjustmentService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<StockAdjustmentService> logger) : IStockAdjustmentService
{
    public const int MaxLines = 2000;

    public async Task<AdjustmentResult> SubmitAsync(AdjustmentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!AdjustmentReasons.Selectable.Contains(request.Reason))
        {
            throw new AppValidationException(request.Reason == AdjustmentReason.OpeningStock
                ? "Opening stock is entered on the article's stock page."
                : "Choose the reason for the adjustment.");
        }

        var direction = AdjustmentReasons.Direction(request.Reason);
        var lines = (request.Lines ?? []).Where(l => l.Quantity != 0).ToList();
        if (lines.Count == 0)
        {
            throw new AppValidationException("Enter the number of pairs for at least one size.");
        }

        if (lines.Count > MaxLines)
        {
            throw new AppValidationException($"An adjustment can have at most {MaxLines:N0} sizes and colours. Split it into several.");
        }

        if (lines.GroupBy(l => l.VariantId).Any(g => g.Count() > 1))
        {
            throw new AppValidationException("Each size and colour can appear only once.");
        }

        if (lines.Any(l => Math.Abs(l.Quantity) > StockService.MaxPairsPerLine))
        {
            throw new AppValidationException($"Enter at most {StockService.MaxPairsPerLine:N0} pairs per size.");
        }

        if (direction != AdjustmentDirection.Either && lines.Any(l => l.Quantity < 0))
        {
            throw new AppValidationException($"Type the number of pairs without a minus sign: \"{AdjustmentReasons.Describe(request.Reason)}\" already "
                + (direction == AdjustmentDirection.Add ? "adds them." : "removes them."));
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAdjustStock, cancellationToken);
        var canApprove = actor.Permissions.Contains(Permissions.InventoryApproveAdjustment);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var warehouse = await ActiveBranchWarehouseAsync(db, request.WarehouseId, cancellationToken);
        var variantIds = lines.Select(l => l.VariantId).ToList();
        var variants = await InventoryPoster.VariantInfoAsync(db, variantIds, cancellationToken);
        if (variants.Count != lines.Count)
        {
            throw new AppValidationException("Some of the sizes or colours no longer exist. Search the article again.");
        }

        var adding = lines.Where(l => direction == AdjustmentDirection.Add || l.Quantity > 0).Select(l => variants[l.VariantId]).ToList();
        if (adding.FirstOrDefault(v => !v.ProductIsActive) is { } inactive)
        {
            throw new AppValidationException($"Article {inactive.ArticleNumber} is switched off. Switch it on before adding stock.");
        }

        var businessDate = DateOnly.FromDateTime(displayTimeZone.ToLocal(now));
        var adjustment = new StockAdjustment(warehouse.BranchId, warehouse.Id, businessDate, request.Reason);
        Guard.Domain(() =>
        {
            adjustment.SetNotes(request.Notes);
            foreach (var line in lines)
            {
                var change = direction == AdjustmentDirection.Remove ? -line.Quantity : line.Quantity;
                adjustment.AddLine(line.VariantId, change, variants[line.VariantId].CostPrice);
            }

            if (!canApprove)
            {
                adjustment.RequestApproval(actor.User.Id, now);
            }
        });
        db.StockAdjustments.Add(adjustment);
        await db.SaveChangesAsync(cancellationToken); // lines are saved while the document is a draft

        var pieces = lines.Sum(l => Math.Abs(l.Quantity));
        if (!canApprove)
        {
            // Check now that the stock is there, so the person is told at once rather than when the manager approves.
            await EnsureStockAsync(db, adjustment, warehouse, variants, cancellationToken);
            AuditTrail.Record(db, now, actor.Session, AuditActions.StockAdjustmentRequested, nameof(StockAdjustment), adjustment.Id.ToString(),
                $"{AdjustmentReasons.Describe(adjustment.Reason)}: {pieces} piece(s) in {lines.Count} item(s) at {warehouse.Name}, sent for approval.");
            await StockService.SaveAsync(db, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("{User} sent a stock adjustment ({Reason}, {Pieces} pieces) for approval", actor.Session.Username, adjustment.Reason, pieces);
            return new AdjustmentResult(adjustment.Id, null, false, pieces, null);
        }

        var (number, journal) = await PostAsync(db, adjustment, warehouse, variants, actor.User.Id, actor.User.Id, now, cancellationToken);
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockAdjustmentPosted, nameof(StockAdjustment), adjustment.Id.ToString(),
            $"{number}: {AdjustmentReasons.Describe(adjustment.Reason)}, {pieces} piece(s) in {lines.Count} item(s) at {warehouse.Name}"
            + (journal is null ? "." : $"; journal {journal}."))
            .With(newValues: AuditValues.Of(("Number", number), ("Pieces changed", adjustment.Lines.Sum(l => l.QuantityChange)), ("Warehouse", warehouse.Name)),
                reason: AdjustmentReasons.Describe(adjustment.Reason));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} posted stock adjustment {Number} ({Reason}, {Pieces} pieces)", actor.Session.Username, number, adjustment.Reason, pieces);
        return new AdjustmentResult(adjustment.Id, number, true, pieces, journal);
    }

    /// <summary>A manager approves an adjustment waiting for approval: it is posted with the costs of this moment.</summary>
    public async Task<AdjustmentResult> ApproveAsync(Guid adjustmentId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryApproveAdjustment, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var adjustment = await PendingAsync(db, adjustmentId, cancellationToken);
        var warehouse = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == adjustment.WarehouseId, cancellationToken);
        var variants = await InventoryPoster.VariantInfoAsync(db, adjustment.Lines.Select(l => l.ProductVariantId).ToList(), cancellationToken);
        var (number, journal) = await PostAsync(db, adjustment, warehouse, variants, adjustment.RequestedByUserId, actor.User.Id, now, cancellationToken);
        var pieces = adjustment.Lines.Sum(l => Math.Abs(l.QuantityChange));
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockAdjustmentPosted, nameof(StockAdjustment), adjustment.Id.ToString(),
            $"{number}: approved {AdjustmentReasons.Describe(adjustment.Reason)}, {pieces} piece(s) in {adjustment.Lines.Count} item(s) at {warehouse.Name}"
            + (journal is null ? "." : $"; journal {journal}."))
            .With(newValues: AuditValues.Of(("Number", number), ("Pieces changed", adjustment.Lines.Sum(l => l.QuantityChange)), ("Warehouse", warehouse.Name)),
                reason: AdjustmentReasons.Describe(adjustment.Reason), approvedByUserId: actor.User.Id, approvedBy: $"{actor.User.DisplayName} ({actor.User.Username})");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} approved stock adjustment {Number}", actor.Session.Username, number);
        return new AdjustmentResult(adjustment.Id, number, true, pieces, journal);
    }

    /// <summary>A manager rejects an adjustment waiting for approval: it is cancelled and the stock never changes.</summary>
    public async Task RejectAsync(Guid adjustmentId, string? reason, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryApproveAdjustment, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var adjustment = await PendingAsync(db, adjustmentId, cancellationToken);
        Guard.Domain(() => adjustment.Reject(actor.User.Id, reason));
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockAdjustmentRejected, nameof(StockAdjustment), adjustment.Id.ToString(),
            $"Rejected {AdjustmentReasons.Describe(adjustment.Reason)} adjustment" + (string.IsNullOrWhiteSpace(reason) ? "." : $": {reason.Trim()}"));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AdjustmentListItem>> GetListAsync(AdjustmentListFilter filter = AdjustmentListFilter.All, int take = 300,
        CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = userContext.HasPermission(Permissions.DashboardPurchaseCosts);
        await using var db = dbFactory.CreateDbContext();
        var warehouses = (await StockService.BranchWarehousesAsync(db, cancellationToken)).ToDictionary(w => w.Id, w => w.Name);
        var ids = warehouses.Keys.ToList();
        var query = db.StockAdjustments.AsNoTracking().Where(a => ids.Contains(a.WarehouseId) && a.Reason != AdjustmentReason.OpeningStock);
        query = filter switch
        {
            AdjustmentListFilter.AwaitingApproval => query.Where(a => a.Status == DocumentStatus.Draft && a.ApprovalRequestedAtUtc != null),
            AdjustmentListFilter.Posted => query.Where(a => a.Status == DocumentStatus.Posted),
            AdjustmentListFilter.Rejected => query.Where(a => a.Status == DocumentStatus.Cancelled),
            _ => query.Where(a => a.Status != DocumentStatus.Draft || a.ApprovalRequestedAtUtc != null),
        };
        return await ItemsAsync(db, query.OrderByDescending(a => a.Status == DocumentStatus.Draft).ThenByDescending(a => a.CreatedAtUtc).Take(Math.Clamp(take, 1, 2000)),
            warehouses, canSeeCost, cancellationToken);
    }

    private static async Task<List<AdjustmentListItem>> ItemsAsync(IAppDbContext db, IQueryable<StockAdjustment> query, IReadOnlyDictionary<Guid, string> warehouses,
        bool canSeeCost, CancellationToken cancellationToken)
    {
        var rows = await query
            .Select(a => new
            {
                a.Id, a.Number, a.CreatedAtUtc, a.WarehouseId, a.Reason, a.Status, a.ApprovalRequestedAtUtc, a.Notes,
                Lines = a.Lines.Count,
                Pieces = a.Lines.Sum(l => l.QuantityChange),
                RequestedBy = db.Users.Where(u => u.Id == (a.RequestedByUserId ?? a.PostedByUserId)).Select(u => u.DisplayName).FirstOrDefault(),
                ApprovedBy = db.Users.Where(u => u.Id == (a.Status == DocumentStatus.Cancelled ? a.RejectedByUserId : a.ApprovedByUserId)).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var adjustmentIds = rows.Select(r => r.Id).ToList();
        var values = canSeeCost
            ? (await db.InventoryTransactions.AsNoTracking().Where(t => t.SourceDocumentType == DocumentType.StockAdjustment && adjustmentIds.Contains(t.SourceDocumentId))
                .Select(t => new { t.SourceDocumentId, t.ValueChange }).ToListAsync(cancellationToken))
                .GroupBy(t => t.SourceDocumentId).ToDictionary(g => g.Key, g => g.Sum(t => t.ValueChange))
            : [];
        return [.. rows.Select(r => new AdjustmentListItem(r.Id, r.Number, r.CreatedAtUtc, warehouses.GetValueOrDefault(r.WarehouseId) ?? string.Empty, r.Reason,
            StatusText(r.Status, r.ApprovalRequestedAtUtc), r.Lines, r.Pieces, r.RequestedBy, r.ApprovedBy,
            canSeeCost && r.Status == DocumentStatus.Posted ? values.GetValueOrDefault(r.Id) : null,
            r.Status == DocumentStatus.Draft && r.ApprovalRequestedAtUtc != null, r.Notes))];
    }

    public async Task<AdjustmentDetails> GetDetailsAsync(Guid adjustmentId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = userContext.HasPermission(Permissions.DashboardPurchaseCosts);
        await using var db = dbFactory.CreateDbContext();
        var adjustment = await db.StockAdjustments.AsNoTracking().Include(a => a.Lines).SingleOrDefaultAsync(a => a.Id == adjustmentId, cancellationToken)
            ?? throw new NotFoundException("The adjustment no longer exists.");
        var warehouses = (await StockService.BranchWarehousesAsync(db, cancellationToken)).ToDictionary(w => w.Id, w => w.Name);
        if (!warehouses.ContainsKey(adjustment.WarehouseId))
        {
            throw new NotFoundException("The adjustment belongs to another branch.");
        }

        var summary = (await ItemsAsync(db, db.StockAdjustments.AsNoTracking().Where(a => a.Id == adjustmentId), warehouses, canSeeCost, cancellationToken)).Single();
        var variants = await InventoryPoster.VariantInfoAsync(db, adjustment.Lines.Select(l => l.ProductVariantId).ToList(), cancellationToken);
        var posted = adjustment.Status == DocumentStatus.Posted;
        var values = posted
            ? (await db.InventoryTransactions.AsNoTracking().Where(t => t.SourceDocumentType == DocumentType.StockAdjustment && t.SourceDocumentId == adjustmentId)
                .Select(t => new { t.SourceLineId, t.ValueChange, t.State }).ToListAsync(cancellationToken))
                .Where(t => !AdjustmentReasons.MovesBetweenStates(adjustment.Reason) || t.State == AdjustmentReasons.SourceState(adjustment.Reason))
                .GroupBy(t => t.SourceLineId).ToDictionary(g => g.Key ?? Guid.Empty, g => g.Sum(t => t.ValueChange))
            : [];
        var journal = await db.JournalEntries.AsNoTracking().Where(j => j.SourceDocumentType == DocumentType.StockAdjustment && j.SourceDocumentId == adjustmentId)
            .Select(j => j.Number).FirstOrDefaultAsync(cancellationToken);
        var lines = adjustment.Lines.OrderBy(l => variants.GetValueOrDefault(l.ProductVariantId)?.ArticleNumber)
            .ThenBy(l => variants.GetValueOrDefault(l.ProductVariantId)?.Colour).ThenBy(l => variants.GetValueOrDefault(l.ProductVariantId)?.SizeOrder)
            .Select(l =>
            {
                var v = variants.GetValueOrDefault(l.ProductVariantId);
                return new AdjustmentLineItem(v?.ArticleNumber ?? string.Empty, v?.ProductName ?? string.Empty, v?.Label ?? string.Empty, v?.Sku ?? string.Empty,
                    l.QuantityChange, canSeeCost && posted ? l.UnitCost : null, canSeeCost && posted ? values.GetValueOrDefault(l.Id) : null);
            }).ToList();
        return new AdjustmentDetails(summary, lines, adjustment.RejectionReason, journal);
    }

    public static string StatusText(DocumentStatus status, DateTime? requestedAtUtc) => status switch
    {
        DocumentStatus.Posted => "Posted",
        DocumentStatus.Cancelled => "Rejected",
        _ => requestedAtUtc is null ? "Draft" : "Waiting for approval",
    };

    /// <summary>
    /// Posts a draft adjustment: the ledger rows and balances (pieces moved between good and damaged stock keep their
    /// value; everything else is a gain or a loss), the line costs, the journal entry and the document's number.
    /// </summary>
    internal static async Task<(string Number, string? Journal)> PostAsync(IAppDbContext db, StockAdjustment adjustment, Warehouse warehouse,
        IReadOnlyDictionary<Guid, VariantInfo> variants, Guid? enteredBy, Guid approvedBy, DateTime now, CancellationToken cancellationToken)
    {
        var number = await StockService.NextNumberAsync(db, adjustment.BranchId, DocumentType.StockAdjustment, cancellationToken);
        var context = new StockPostingContext(DocumentType.StockAdjustment, adjustment.Id, number, enteredBy ?? approvedBy, approvedBy, now, adjustment.AdjustmentDate);
        var reason = adjustment.Reason;
        var reasonText = AdjustmentReasons.Describe(reason) + (string.IsNullOrWhiteSpace(adjustment.Notes) ? string.Empty : $": {adjustment.Notes}");
        if (reasonText.Length > InventoryTransaction.ReasonMaxLength)
        {
            reasonText = reasonText[..(InventoryTransaction.ReasonMaxLength - 1)] + "…";
        }

        var source = AdjustmentReasons.SourceState(reason);
        var type = reason switch
        {
            AdjustmentReason.Damaged => InventoryTransactionType.Damaged,
            AdjustmentReason.Repaired => InventoryTransactionType.DamagedRepaired,
            AdjustmentReason.DamagedWriteOff => InventoryTransactionType.DamagedWriteOff,
            AdjustmentReason.Lost => InventoryTransactionType.Missing,
            _ => InventoryTransactionType.AdjustmentOut,
        };

        decimal loss = 0;
        if (AdjustmentReasons.MovesBetweenStates(reason))
        {
            // Pieces leave one kind of stock and enter the other with exactly the same value.
            var target = source == StockState.Good ? StockState.Damaged : StockState.Good;
            var outs = await InventoryPoster.PostAsync(db, context,
                [.. adjustment.Lines.Select(l => new StockChange(warehouse.Id, l.ProductVariantId, source, type, -Math.Abs(l.QuantityChange)) { LineId = l.Id, Reason = reasonText })],
                cancellationToken);
            await InventoryPoster.PostAsync(db, context,
                [.. outs.Select(o => new StockChange(warehouse.Id, o.Change.VariantId, target, type, -o.Change.QuantityChange)
                {
                    UnitCost = o.Value.UnitCost,
                    Value = -o.Value.Value,
                    LineId = o.Change.LineId,
                    Reason = reasonText,
                })],
                cancellationToken);
            foreach (var posted in outs)
            {
                adjustment.SetLineCost(adjustment.Lines.Single(l => l.Id == posted.Change.LineId), posted.Value.UnitCost);
            }
        }
        else
        {
            var changes = adjustment.Lines.Select(l => new StockChange(warehouse.Id, l.ProductVariantId, source,
                l.QuantityChange > 0 && reason is not AdjustmentReason.Lost ? (reason == AdjustmentReason.OpeningStock ? InventoryTransactionType.Opening : InventoryTransactionType.AdjustmentIn) : type,
                l.QuantityChange)
            {
                LineId = l.Id,
                Reason = reasonText,
            }).ToList();
            var posted = await InventoryPoster.PostAsync(db, context, changes, cancellationToken);
            foreach (var p in posted)
            {
                adjustment.SetLineCost(adjustment.Lines.Single(l => l.Id == p.Change.LineId), p.Value.UnitCost);
            }

            loss = posted.Sum(p => p.Value.Value);
        }

        await db.SaveChangesAsync(cancellationToken); // line costs are saved while the document is still a draft
        var journal = await InventoryJournal.PostAsync(db, adjustment.BranchId, adjustment.AdjustmentDate,
            $"{number}: stock adjustment ({AdjustmentReasons.Describe(reason)}) at {warehouse.Name}", DocumentType.StockAdjustment, adjustment.Id,
            [new InventoryJournalLine(SystemAccounts.Inventory, SystemAccounts.InventoryAdjustments, loss)], now, approvedBy, cancellationToken);
        Guard.Domain(() =>
        {
            adjustment.RecordApproval(approvedBy, null);
            adjustment.Post(number, now, approvedBy);
        });
        return (number, journal);
    }

    /// <summary>Checks that the pieces an adjustment takes out are there now (without changing anything).</summary>
    private static async Task EnsureStockAsync(IAppDbContext db, StockAdjustment adjustment, Warehouse warehouse, IReadOnlyDictionary<Guid, VariantInfo> variants,
        CancellationToken cancellationToken)
    {
        var state = AdjustmentReasons.SourceState(adjustment.Reason);
        var moving = AdjustmentReasons.MovesBetweenStates(adjustment.Reason);
        var takes = adjustment.Lines.Where(l => moving || l.QuantityChange < 0).ToList();
        var ids = takes.Select(l => l.ProductVariantId).ToList();
        var balances = await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == warehouse.Id && ids.Contains(b.ProductVariantId))
            .ToDictionaryAsync(b => b.ProductVariantId, cancellationToken);
        foreach (var line in takes)
        {
            var have = balances.GetValueOrDefault(line.ProductVariantId)?.Removable(state) ?? 0;
            var wanted = Math.Abs(line.QuantityChange);
            if (wanted > have)
            {
                throw new AppValidationException(InventoryPoster.NotEnoughMessage(variants[line.ProductVariantId], warehouse.Name, state, have, wanted));
            }
        }
    }

    private static async Task<StockAdjustment> PendingAsync(IAppDbContext db, Guid adjustmentId, CancellationToken cancellationToken)
    {
        var adjustment = await db.StockAdjustments.Include(a => a.Lines).SingleOrDefaultAsync(a => a.Id == adjustmentId, cancellationToken)
            ?? throw new NotFoundException("The adjustment no longer exists.");
        if (!adjustment.IsAwaitingApproval)
        {
            throw new AppValidationException(adjustment.Status switch
            {
                DocumentStatus.Posted => $"This adjustment was already approved ({adjustment.Number}).",
                DocumentStatus.Cancelled => "This adjustment was already rejected.",
                _ => "This adjustment is not waiting for approval.",
            });
        }

        await ActiveBranchWarehouseAsync(db, adjustment.WarehouseId, cancellationToken);
        return adjustment;
    }

    /// <summary>An active location of this computer's branch.</summary>
    internal static async Task<Warehouse> ActiveBranchWarehouseAsync(IAppDbContext db, Guid warehouseId, CancellationToken cancellationToken)
    {
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var warehouse = await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == warehouseId, cancellationToken);
        if (warehouse is null || warehouse.BranchId != branch.Id)
        {
            throw new AppValidationException("Choose a stock location of this branch.");
        }

        return warehouse.IsActive ? warehouse : throw new AppValidationException($"{warehouse.Name} is switched off. Switch it on to change its stock.");
    }
}

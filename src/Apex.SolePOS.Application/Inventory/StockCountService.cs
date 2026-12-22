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

public enum CountScopeKind
{
    All = 0,
    Category = 1,
    Brand = 2,
    Article = 3,
}

/// <summary>What to count: a whole location, or one category, brand or article in it.</summary>
public sealed record CountRequest(Guid WarehouseId, CountScopeKind Kind = CountScopeKind.All, Guid? ScopeId = null, bool IncludeItemsWithoutStock = false);

public sealed record CountListItem(Guid Id, string? Number, DateTime StartedAtUtc, Guid WarehouseId, string Warehouse, string Scope, string Status, int Lines,
    int Counted, int Differences, string? StartedBy, bool IsSubmitted, bool IsOpen);

public sealed record CountLineItem(Guid VariantId, string ArticleNumber, string ProductName, string Variant, string Sku, int Expected, int? Counted,
    decimal? UnitCost, decimal? ValueChange)
{
    public int? Difference => Counted - Expected;

    /// <summary>The value of a difference: posted, or estimated at <see cref="UnitCost"/> (today's average) before posting.</summary>
    public decimal? ValueOf(int? counted) => ValueChange ?? (counted - Expected is { } difference && UnitCost is { } cost ? Money.Round(difference * cost) : null);
}

public sealed record CountSheet(CountListItem Summary, IReadOnlyList<CountLineItem> Lines, decimal? ValueChange, string? ApprovedBy, string? JournalNumber);

/// <summary>Pieces counted for one item (null: not counted yet).</summary>
public sealed record CountEntry(Guid VariantId, int? Counted);

/// <summary>The item a scanned or typed code belongs to; <see cref="Added"/> when it was not on the sheet before.</summary>
public sealed record CountItemFound(CountLineItem Line, bool Added);

/// <summary>The operations of <see cref="StockCountService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IStockCountService
{
    Task<Guid> StartAsync(CountRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CountListItem>> GetListAsync(bool openOnly = false, int take = 200, CancellationToken cancellationToken = default);
    Task<CountSheet> GetSheetAsync(Guid countId, CancellationToken cancellationToken = default);
    Task SaveCountsAsync(Guid countId, IReadOnlyList<CountEntry> entries, CancellationToken cancellationToken = default);
    Task<CountItemFound> FindOrAddAsync(Guid countId, string code, CancellationToken cancellationToken = default);
    Task<CountItemFound> AddItemAsync(Guid countId, Guid variantId, CancellationToken cancellationToken = default);
    Task SubmitAsync(Guid countId, IReadOnlyList<CountEntry> entries, CancellationToken cancellationToken = default);
    Task ReopenAsync(Guid countId, CancellationToken cancellationToken = default);
    Task<string> ApproveAsync(Guid countId, IReadOnlyList<CountEntry>? entries = null, CancellationToken cancellationToken = default);
    Task CancelAsync(Guid countId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Physical stock counts. A sheet is made for a location (or a category, brand or article in it) with the good stock
/// the system expects; staff type or scan what they count; a manager approves and the differences are posted as
/// count corrections (stock, ledger and accounts) in one transaction. The difference is counted − expected when the
/// item was put on the sheet, so sales made while counting are not undone.
/// </summary>
public sealed class StockCountService(
    IAppDbContextFactory dbFactory,
    TimeProvider timeProvider,
    DisplayTimeZone displayTimeZone,
    IUserContext userContext,
    ILogger<StockCountService> logger) : IStockCountService
{
    public const int MaxLines = 20_000;

    public async Task<Guid> StartAsync(CountRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAdjustStock, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var warehouse = await StockAdjustmentService.ActiveBranchWarehouseAsync(db, request.WarehouseId, cancellationToken);
        if (await db.StockCounts.AnyAsync(c => c.WarehouseId == warehouse.Id && c.Status == DocumentStatus.Draft, cancellationToken))
        {
            throw new AppValidationException($"A count of {warehouse.Name} is already open. Finish or cancel it before starting another.");
        }

        var organizationId = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Organization.Id;
        var products = db.Products.AsNoTracking().Where(p => p.OrganizationId == organizationId && p.IsActive);
        string scope;
        switch (request.Kind)
        {
            case CountScopeKind.Category:
                var category = await db.Categories.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.ScopeId, cancellationToken)
                    ?? throw new AppValidationException("Choose the category to count.");
                products = products.Where(p => p.CategoryId == category.Id);
                scope = $"Category: {category.Name}";
                break;
            case CountScopeKind.Brand:
                var brand = await db.Brands.AsNoTracking().SingleOrDefaultAsync(b => b.Id == request.ScopeId, cancellationToken)
                    ?? throw new AppValidationException("Choose the brand to count.");
                products = products.Where(p => p.BrandId == brand.Id);
                scope = $"Brand: {brand.Name}";
                break;
            case CountScopeKind.Article:
                var article = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.ScopeId, cancellationToken)
                    ?? throw new AppValidationException("Choose the article to count.");
                products = db.Products.AsNoTracking().Where(p => p.Id == article.Id);
                scope = $"Article: {article.ArticleNumber}";
                break;
            default:
                scope = "All items";
                break;
        }

        var productIds = products.Select(p => p.Id);
        var variants = await db.ProductVariants.AsNoTracking().Where(v => productIds.Contains(v.ProductId))
            .Select(v => new
            {
                v.Id, v.IsActive,
                OnHand = db.InventoryBalances.Where(b => b.WarehouseId == warehouse.Id && b.ProductVariantId == v.Id).Select(b => (int?)b.QuantityOnHand).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var lines = variants.Where(v => (v.OnHand ?? 0) != 0 || (request.IncludeItemsWithoutStock && v.IsActive)).ToList();
        if (lines.Count == 0)
        {
            throw new AppValidationException(request.IncludeItemsWithoutStock
                ? "There are no items to count in this selection."
                : "Nothing is in stock in this selection. Tick \"Include items without stock\" to count them anyway.");
        }

        if (lines.Count > MaxLines)
        {
            throw new AppValidationException($"The sheet would have {lines.Count:N0} items; count at most {MaxLines:N0} at a time (choose a category or brand).");
        }

        var info = await InventoryPoster.VariantInfoAsync(db, lines.Select(l => l.Id).ToList(), cancellationToken);
        var count = Guard.Domain(() => new StockCount(warehouse.BranchId, warehouse.Id, DateOnly.FromDateTime(displayTimeZone.ToLocal(now)), scope));
        Guard.Domain(() =>
        {
            foreach (var line in lines.OrderBy(l => info[l.Id].ArticleNumber.Length).ThenBy(l => info[l.Id].ArticleNumber, StringComparer.Ordinal)
                         .ThenBy(l => info[l.Id].Colour, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => info[l.Id].SizeOrder))
            {
                count.AddItem(line.Id, line.OnHand ?? 0);
            }
        });
        db.StockCounts.Add(count);
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockCountStarted, nameof(StockCount), count.Id.ToString(),
            $"Started a stock count of {warehouse.Name} ({scope}) with {count.Lines.Count} item(s).");
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} started a stock count of {Warehouse} ({Scope}), {Lines} items", actor.Session.Username, warehouse.Name, scope, count.Lines.Count);
        return count.Id;
    }

    public async Task<IReadOnlyList<CountListItem>> GetListAsync(bool openOnly = false, int take = 200, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        var warehouses = (await StockService.BranchWarehousesAsync(db, cancellationToken)).ToDictionary(w => w.Id, w => w.Name);
        var ids = warehouses.Keys.ToList();
        var query = db.StockCounts.AsNoTracking().Where(c => ids.Contains(c.WarehouseId) && (!openOnly || c.Status == DocumentStatus.Draft));
        return await ItemsAsync(db, query.OrderByDescending(c => c.Status == DocumentStatus.Draft).ThenByDescending(c => c.CreatedAtUtc).Take(Math.Clamp(take, 1, 1000)),
            warehouses, cancellationToken);
    }

    public async Task<CountSheet> GetSheetAsync(Guid countId, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        var canSeeCost = userContext.HasPermission(Permissions.DashboardPurchaseCosts);
        await using var db = dbFactory.CreateDbContext();
        var warehouses = (await StockService.BranchWarehousesAsync(db, cancellationToken)).ToDictionary(w => w.Id, w => w.Name);
        var count = await db.StockCounts.AsNoTracking().Include(c => c.Lines).SingleOrDefaultAsync(c => c.Id == countId, cancellationToken)
            ?? throw new NotFoundException("The count no longer exists.");
        if (!warehouses.ContainsKey(count.WarehouseId))
        {
            throw new NotFoundException("The count belongs to another branch.");
        }

        var summary = (await ItemsAsync(db, db.StockCounts.AsNoTracking().Where(c => c.Id == countId), warehouses, cancellationToken)).Single();
        var info = await InventoryPoster.VariantInfoAsync(db, count.Lines.Select(l => l.ProductVariantId).ToList(), cancellationToken);
        var posted = count.Status == DocumentStatus.Posted;
        // Before posting, people who may see costs see each line at today's average cost (the posting fixes the cost).
        var averages = canSeeCost && !posted
            ? await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == count.WarehouseId)
                .Select(b => new { b.ProductVariantId, b.AverageUnitCost }).ToDictionaryAsync(b => b.ProductVariantId, b => b.AverageUnitCost, cancellationToken)
            : [];
        var lines = count.Lines.OrderBy(l => l.LineNumber)
            .Select(l => posted
                ? Item(l, info.GetValueOrDefault(l.ProductVariantId), canSeeCost)
                : Item(l, info.GetValueOrDefault(l.ProductVariantId), false) with { UnitCost = averages.TryGetValue(l.ProductVariantId, out var average) ? average : null })
            .ToList();
        var approvedBy = count.ApprovedByUserId is { } approver
            ? await db.Users.AsNoTracking().Where(u => u.Id == approver).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken)
            : null;
        var journal = await db.JournalEntries.AsNoTracking().Where(j => j.SourceDocumentType == DocumentType.StockCount && j.SourceDocumentId == countId)
            .Select(j => j.Number).FirstOrDefaultAsync(cancellationToken);
        return new CountSheet(summary, lines, canSeeCost && posted ? count.Lines.Sum(l => l.ValueChange) : null, approvedBy, journal);
    }

    /// <summary>Saves the quantities counted so far (the sheet stays open).</summary>
    public async Task SaveCountsAsync(Guid countId, IReadOnlyList<CountEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        await using var db = dbFactory.CreateDbContext();
        await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAdjustStock, cancellationToken);
        var count = await OpenAsync(db, countId, cancellationToken);
        Record(count, entries);
        await StockService.SaveAsync(db, cancellationToken);
    }

    /// <summary>
    /// Finds the item of a scanned barcode or typed item code (SKU) and puts it on the sheet when it is not there
    /// yet (expected: the good stock now). The screen then adds one to its count.
    /// </summary>
    public async Task<CountItemFound> FindOrAddAsync(Guid countId, string code, CancellationToken cancellationToken = default)
    {
        var text = (code ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            throw new AppValidationException("Scan a barcode or type an item code.");
        }

        await using var db = dbFactory.CreateDbContext();
        await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAdjustStock, cancellationToken);
        var upper = text.ToUpperInvariant();
        var variantId = await db.ProductBarcodes.AsNoTracking().Where(b => b.Value == text).Select(b => (Guid?)b.ProductVariantId).FirstOrDefaultAsync(cancellationToken)
            ?? await db.ProductVariants.AsNoTracking().Where(v => v.Sku == upper).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(cancellationToken)
            ?? throw new AppValidationException($"No size and colour has the barcode or item code \"{text}\". Search the article instead.");
        return await AddAsync(db, countId, variantId, cancellationToken);
    }

    /// <summary>Puts a size and colour found while searching on the sheet (when not there yet).</summary>
    public async Task<CountItemFound> AddItemAsync(Guid countId, Guid variantId, CancellationToken cancellationToken = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAdjustStock, cancellationToken);
        return await AddAsync(db, countId, variantId, cancellationToken);
    }

    /// <summary>Counting is finished: saves the last quantities and sends the sheet for approval.</summary>
    public async Task SubmitAsync(Guid countId, IReadOnlyList<CountEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAdjustStock, cancellationToken);
        var count = await OpenAsync(db, countId, cancellationToken);
        Record(count, entries);
        Guard.Domain(() => count.Submit(actor.User.Id, now));
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockCountSubmitted, nameof(StockCount), count.Id.ToString(),
            $"Stock count ({count.Scope}) sent for approval: {count.Lines.Count(l => l.Difference != 0)} difference(s).");
        await StockService.SaveAsync(db, cancellationToken);
    }

    /// <summary>A manager sends a submitted sheet back for recounting.</summary>
    public async Task ReopenAsync(Guid countId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryApproveCount, cancellationToken);
        var count = await LoadAsync(db, countId, cancellationToken);
        Guard.Domain(count.Reopen);
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockCountReopened, nameof(StockCount), count.Id.ToString(), $"Stock count ({count.Scope}) sent back for recounting.");
        await StockService.SaveAsync(db, cancellationToken);
    }

    /// <summary>
    /// A manager approves the count: every difference is posted as a count correction, valued at the average cost,
    /// with its journal entry, and the sheet gets its number. A manager who counted can approve without sending it
    /// for approval first (the latest quantities in <paramref name="entries"/> are saved).
    /// </summary>
    public async Task<string> ApproveAsync(Guid countId, IReadOnlyList<CountEntry>? entries = null, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryApproveCount, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var count = await LoadAsync(db, countId, cancellationToken);
        if (!count.IsSubmitted)
        {
            if (entries is not null)
            {
                Record(count, entries);
            }

            Guard.Domain(() => count.Submit(actor.User.Id, now));
        }

        await db.SaveChangesAsync(cancellationToken); // counted quantities are saved while the sheet is a draft
        var warehouse = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == count.WarehouseId, cancellationToken);
        var number = await StockService.NextNumberAsync(db, count.BranchId, DocumentType.StockCount, cancellationToken);
        var businessDate = DateOnly.FromDateTime(displayTimeZone.ToLocal(now));
        var context = new StockPostingContext(DocumentType.StockCount, count.Id, number, count.SubmittedByUserId ?? actor.User.Id, actor.User.Id, now, businessDate);
        var differences = count.Lines.Where(l => l.Difference is not (null or 0)).ToList();
        var posted = await InventoryPoster.PostAsync(db, context,
            [.. differences.Select(l => new StockChange(warehouse.Id, l.ProductVariantId, StockState.Good, InventoryTransactionType.CountCorrection, l.Difference!.Value)
            {
                LineId = l.Id,
                Reason = $"Counted {l.CountedQuantity}, expected {l.ExpectedQuantity}",
            })],
            cancellationToken);
        Guard.Domain(() =>
        {
            foreach (var p in posted)
            {
                count.SetLineResult(count.Lines.Single(l => l.Id == p.Change.LineId), p.Value.UnitCost, p.Value.Value);
            }
        });
        await db.SaveChangesAsync(cancellationToken); // line results are saved while the sheet is a draft
        var value = posted.Sum(p => p.Value.Value);
        var journal = await InventoryJournal.PostAsync(db, count.BranchId, businessDate, $"{number}: stock count correction at {warehouse.Name} ({count.Scope})",
            DocumentType.StockCount, count.Id, [new InventoryJournalLine(SystemAccounts.Inventory, SystemAccounts.InventoryAdjustments, value)], now, actor.User.Id,
            cancellationToken);
        Guard.Domain(() =>
        {
            count.RecordApproval(actor.User.Id);
            count.Post(number, now, actor.User.Id);
        });
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockCountPosted, nameof(StockCount), count.Id.ToString(),
            $"{number}: stock count of {warehouse.Name} ({count.Scope}) posted; {differences.Count} difference(s), net {differences.Sum(l => l.Difference!.Value):+#;-#;0} piece(s)"
            + (journal is null ? "." : $"; journal {journal}."));
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("{User} posted stock count {Number}: {Differences} differences", actor.Session.Username, number, differences.Count);
        return number;
    }

    /// <summary>Abandons an open count; nothing changes in the stock.</summary>
    public async Task CancelAsync(Guid countId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryAdjustStock, cancellationToken);
        var count = await LoadAsync(db, countId, cancellationToken);
        Guard.Domain(count.Cancel);
        AuditTrail.Record(db, now, actor.Session, AuditActions.StockCountCancelled, nameof(StockCount), count.Id.ToString(), $"Stock count ({count.Scope}) cancelled.");
        await StockService.SaveAsync(db, cancellationToken);
    }

    private static void Record(StockCount count, IReadOnlyList<CountEntry> entries)
    {
        var onSheet = count.Lines.Select(l => l.ProductVariantId).ToHashSet();
        if (entries.Any(e => !onSheet.Contains(e.VariantId)))
        {
            throw new AppValidationException("Some items are not on the count sheet any more. Open the count again.");
        }

        if (entries.Any(e => e.Counted is < 0 or > StockService.MaxPairsPerLine))
        {
            throw new AppValidationException($"Enter counted quantities from 0 to {StockService.MaxPairsPerLine:N0}.");
        }

        Guard.Domain(() =>
        {
            foreach (var entry in entries)
            {
                count.RecordCount(entry.VariantId, entry.Counted);
            }
        });
    }

    private static async Task<CountItemFound> AddAsync(IAppDbContext db, Guid countId, Guid variantId, CancellationToken cancellationToken)
    {
        var count = await OpenAsync(db, countId, cancellationToken);
        var info = await InventoryPoster.VariantInfoAsync(db, [variantId], cancellationToken);
        var variant = info.GetValueOrDefault(variantId) ?? throw new AppValidationException("The size or colour no longer exists.");
        var line = count.Lines.FirstOrDefault(l => l.ProductVariantId == variantId);
        if (line is not null)
        {
            return new CountItemFound(Item(line, variant, false), false);
        }

        var onHand = await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == count.WarehouseId && b.ProductVariantId == variantId)
            .Select(b => b.QuantityOnHand).FirstOrDefaultAsync(cancellationToken);
        line = Guard.Domain(() => count.AddItem(variantId, onHand));
        await StockService.SaveAsync(db, cancellationToken);
        return new CountItemFound(Item(line, variant, false), true);
    }

    private static CountLineItem Item(StockCountLine line, VariantInfo? variant, bool withCost) =>
        new(line.ProductVariantId, variant?.ArticleNumber ?? string.Empty, variant?.ProductName ?? string.Empty, variant?.Label ?? string.Empty,
            variant?.Sku ?? string.Empty, line.ExpectedQuantity, line.CountedQuantity, withCost ? line.UnitCost : null, withCost ? line.ValueChange : null);

    private static async Task<List<CountListItem>> ItemsAsync(IAppDbContext db, IQueryable<StockCount> query, IReadOnlyDictionary<Guid, string> warehouses,
        CancellationToken cancellationToken)
    {
        var rows = await query.Select(c => new
            {
                c.Id, c.Number, c.CreatedAtUtc, c.WarehouseId, c.Scope, c.Status, c.SubmittedAtUtc,
                Lines = c.Lines.Count,
                Counted = c.Lines.Count(l => l.CountedQuantity != null),
                Differences = c.Lines.Count(l => l.CountedQuantity != null && l.CountedQuantity != l.ExpectedQuantity),
                StartedBy = db.Users.Where(u => u.Id == c.CreatedByUserId).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new CountListItem(r.Id, r.Number, r.CreatedAtUtc, r.WarehouseId, warehouses.GetValueOrDefault(r.WarehouseId) ?? string.Empty, r.Scope,
            r.Status switch
            {
                DocumentStatus.Posted => "Posted",
                DocumentStatus.Cancelled => "Cancelled",
                _ => r.SubmittedAtUtc is null ? "Counting" : "Waiting for approval",
            },
            r.Lines, r.Counted, r.Differences, r.StartedBy, r.Status == DocumentStatus.Draft && r.SubmittedAtUtc != null, r.Status == DocumentStatus.Draft))];
    }

    private static async Task<StockCount> LoadAsync(IAppDbContext db, Guid countId, CancellationToken cancellationToken)
    {
        var count = await db.StockCounts.Include(c => c.Lines).SingleOrDefaultAsync(c => c.Id == countId, cancellationToken)
            ?? throw new NotFoundException("The count no longer exists.");
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        if (count.BranchId != branch.Id)
        {
            throw new AppValidationException("This count belongs to another branch.");
        }

        return count.Status switch
        {
            DocumentStatus.Posted => throw new AppValidationException($"This count was already posted ({count.Number})."),
            DocumentStatus.Cancelled => throw new AppValidationException("This count was cancelled."),
            _ => count,
        };
    }

    private static async Task<StockCount> OpenAsync(IAppDbContext db, Guid countId, CancellationToken cancellationToken)
    {
        var count = await LoadAsync(db, countId, cancellationToken);
        return count.IsSubmitted
            ? throw new AppValidationException("The count was sent for approval. Ask a manager to send it back to change it.")
            : count;
    }
}

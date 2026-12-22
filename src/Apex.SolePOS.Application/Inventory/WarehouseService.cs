using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Application.Inventory;

/// <summary>A stock location with what it holds, for the locations list.</summary>
public sealed record WarehouseItem(Guid Id, string Name, Guid BranchId, string Branch, bool IsDefault, bool IsActive, bool IsThisBranch, int Pieces,
    int InTransit);

/// <summary>The operations of <see cref="WarehouseService"/>; in network mode the desktop reaches them through the API.</summary>
public interface IWarehouseService
{
    Task<IReadOnlyList<WarehouseItem>> GetAllAsync(bool includeInactive = false, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WarehouseOption>> GetTransferTargetsAsync(CancellationToken cancellationToken = default);
    Task<WarehouseItem> CreateAsync(string name, CancellationToken cancellationToken = default);
    Task RenameAsync(Guid warehouseId, string name, CancellationToken cancellationToken = default);
    Task SetActiveAsync(Guid warehouseId, bool active, CancellationToken cancellationToken = default);
    Task SetDefaultAsync(Guid warehouseId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stock locations (the shop floor, a store room, a godown). Every branch has one main location; stock balances,
/// adjustments, counts and transfers are per location.
/// </summary>
public sealed class WarehouseService(IAppDbContextFactory dbFactory, TimeProvider timeProvider, IUserContext userContext, ILogger<WarehouseService> logger) : IWarehouseService
{
    /// <summary>Every location of every branch: this branch's first, the main one first.</summary>
    public async Task<IReadOnlyList<WarehouseItem>> GetAllAsync(bool includeInactive = false, CancellationToken cancellationToken = default)
    {
        userContext.Demand(Permissions.InventoryViewStock);
        await using var db = dbFactory.CreateDbContext();
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var rows = await db.Warehouses.AsNoTracking().Where(w => includeInactive || w.IsActive)
            .Select(w => new
            {
                w.Id, w.Name, w.BranchId, w.IsDefault, w.IsActive,
                Branch = db.Branches.IgnoreQueryFilters().Where(b => b.Id == w.BranchId).Select(b => b.Name).FirstOrDefault(),
                Pieces = db.InventoryBalances.Where(b => b.WarehouseId == w.Id).Sum(b => b.QuantityOnHand + b.QuantityDamaged),
                InTransit = db.InventoryBalances.Where(b => b.WarehouseId == w.Id).Sum(b => b.QuantityInTransit),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.OrderByDescending(r => r.BranchId == branch.Id).ThenBy(r => r.Branch).ThenByDescending(r => r.IsDefault).ThenBy(r => r.Name)
            .Select(r => new WarehouseItem(r.Id, r.Name, r.BranchId, r.Branch ?? string.Empty, r.IsDefault, r.IsActive, r.BranchId == branch.Id, r.Pieces,
                r.InTransit))];
    }

    /// <summary>Active locations for a transfer: this branch's, then other branches' (named with their branch).</summary>
    public async Task<IReadOnlyList<WarehouseOption>> GetTransferTargetsAsync(CancellationToken cancellationToken = default)
    {
        var all = await GetAllAsync(includeInactive: false, cancellationToken);
        return [.. all.Select(w => new WarehouseOption(w.Id, w.Name, w.IsDefault) { BranchId = w.BranchId, BranchName = w.IsThisBranch ? null : w.Branch })];
    }

    public async Task<WarehouseItem> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageLocations, cancellationToken);
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var warehouse = Guard.Domain(() => new Warehouse(branch.Id, name, isDefault: false));
        await EnsureUniqueAsync(db, branch.Id, warehouse.NormalizedName, null, cancellationToken);
        db.Warehouses.Add(warehouse);
        AuditTrail.Record(db, now, actor.Session, AuditActions.WarehouseCreated, nameof(Warehouse), warehouse.Id.ToString(), $"Added stock location {warehouse.Name}.");
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("{User} added stock location {Warehouse}", actor.Session.Username, warehouse.Name);
        return new WarehouseItem(warehouse.Id, warehouse.Name, branch.Id, branch.Name, false, true, true, 0, 0);
    }

    public async Task RenameAsync(Guid warehouseId, string name, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageLocations, cancellationToken);
        var warehouse = await LoadAsync(db, warehouseId, cancellationToken);
        var old = warehouse.Name;
        Guard.Domain(() => warehouse.Rename(name));
        if (warehouse.Name == old)
        {
            return;
        }

        await EnsureUniqueAsync(db, warehouse.BranchId, warehouse.NormalizedName, warehouse.Id, cancellationToken);
        AuditTrail.Record(db, now, actor.Session, AuditActions.WarehouseUpdated, nameof(Warehouse), warehouse.Id.ToString(), $"Renamed stock location {old} to {warehouse.Name}.");
        await StockService.SaveAsync(db, cancellationToken);
    }

    /// <summary>
    /// Switches a location on or off. A location can only be switched off when it holds no stock (good, damaged,
    /// reserved or on the way) and no count or transfer is open for it.
    /// </summary>
    public async Task SetActiveAsync(Guid warehouseId, bool active, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageLocations, cancellationToken);
        var warehouse = await LoadAsync(db, warehouseId, cancellationToken);
        if (warehouse.IsActive == active)
        {
            return;
        }

        if (!active)
        {
            if (await db.InventoryBalances.AnyAsync(b => b.WarehouseId == warehouseId &&
                    (b.QuantityOnHand != 0 || b.QuantityDamaged != 0 || b.QuantityInTransit != 0 || b.QuantityReserved != 0), cancellationToken))
            {
                throw new AppValidationException($"{warehouse.Name} still holds stock. Move it with a transfer (or adjust it) before switching the location off.");
            }

            if (await db.StockTransfers.AnyAsync(t => t.Status == DocumentStatus.Draft && (t.FromWarehouseId == warehouseId || t.ToWarehouseId == warehouseId), cancellationToken)
                || await db.StockCounts.AnyAsync(c => c.Status == DocumentStatus.Draft && c.WarehouseId == warehouseId, cancellationToken)
                || await db.StockAdjustments.AnyAsync(a => a.Status == DocumentStatus.Draft && a.WarehouseId == warehouseId, cancellationToken))
            {
                throw new AppValidationException($"{warehouse.Name} has an open transfer, count or adjustment. Finish or cancel it first.");
            }
        }

        Guard.Domain(() => warehouse.SetActive(active));
        AuditTrail.Record(db, now, actor.Session, AuditActions.WarehouseUpdated, nameof(Warehouse), warehouse.Id.ToString(),
            $"{(active ? "Switched on" : "Switched off")} stock location {warehouse.Name}.");
        await StockService.SaveAsync(db, cancellationToken);
    }

    /// <summary>Makes a location the branch's main one (used when none is chosen).</summary>
    public async Task SetDefaultAsync(Guid warehouseId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = dbFactory.CreateDbContext();
        var actor = await AccessControl.DemandCurrentAsync(db, userContext, Permissions.InventoryManageLocations, cancellationToken);
        var warehouse = await LoadAsync(db, warehouseId, cancellationToken);
        if (warehouse.IsDefault)
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The old main location is cleared first: the database allows one main location per branch.
        foreach (var old in await db.Warehouses.Where(w => w.BranchId == warehouse.BranchId && w.IsDefault).ToListAsync(cancellationToken))
        {
            old.SetDefault(false);
        }

        await StockService.SaveAsync(db, cancellationToken);
        Guard.Domain(() => warehouse.SetDefault(true));
        AuditTrail.Record(db, now, actor.Session, AuditActions.WarehouseUpdated, nameof(Warehouse), warehouse.Id.ToString(), $"Made {warehouse.Name} the main stock location.");
        await StockService.SaveAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<Warehouse> LoadAsync(IAppDbContext db, Guid warehouseId, CancellationToken cancellationToken)
    {
        var branch = (await BranchContext.GetAsync(db, tracking: false, cancellationToken)).Branch;
        var warehouse = await db.Warehouses.SingleOrDefaultAsync(w => w.Id == warehouseId, cancellationToken)
            ?? throw new NotFoundException("The stock location no longer exists.");
        return warehouse.BranchId == branch.Id ? warehouse : throw new AppValidationException("Locations of another branch are managed at that branch.");
    }

    private static async Task EnsureUniqueAsync(IAppDbContext db, Guid branchId, string normalizedName, Guid? exceptId, CancellationToken cancellationToken)
    {
        if (await db.Warehouses.IgnoreQueryFilters().AnyAsync(w => w.BranchId == branchId && w.NormalizedName == normalizedName && w.Id != exceptId, cancellationToken))
        {
            throw new AppValidationException("A stock location with this name already exists in this branch.");
        }
    }
}

using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Inventory;

/// <summary>Which stock a quantity belongs to. Each state has its own balance and its own ledger rows.</summary>
public enum StockState
{
    /// <summary>Saleable pieces in the warehouse (including pieces reserved for a held sale or an approved transfer).</summary>
    Good = 0,

    /// <summary>Damaged pieces kept in the warehouse until they are repaired, written off or returned to the supplier.</summary>
    Damaged = 1,

    /// <summary>Pieces dispatched by a transfer and on the way to this warehouse (not yet received).</summary>
    InTransit = 2,
}

/// <summary>The result of one balance change: the cost per piece used and the change in stock value.</summary>
public readonly record struct StockValueChange(decimal UnitCost, decimal Value);

/// <summary>
/// Current stock of one variant in one warehouse: a fast summary of the <see cref="InventoryTransaction"/> ledger,
/// updated in the same database transaction as the ledger rows. It can always be rebuilt from the ledger. The
/// row's <c>Version</c> makes two simultaneous postings for the same item conflict instead of losing a change.
/// <para>
/// Costing is moving weighted average on <em>value</em>: <see cref="StockValue"/> holds the exact value of the pieces
/// owned (good and damaged), every receipt adds its value, every issue takes quantity × average cost, and the last
/// piece out takes whatever value is left. So the ledger's values always add up to the balance's value to the paisa.
/// </para>
/// </summary>
public sealed class InventoryBalance : AuditableEntity
{
    private InventoryBalance()
    {
    }

    public InventoryBalance(Guid warehouseId, Guid productVariantId)
    {
        WarehouseId = Check.Id(warehouseId, "warehouse");
        ProductVariantId = Check.Id(productVariantId, "product variant");
    }

    public Guid WarehouseId { get; private set; }
    public Guid ProductVariantId { get; private set; }

    /// <summary>Good pieces in the warehouse, including reserved ones.</summary>
    public int QuantityOnHand { get; private set; }

    /// <summary>Good pieces set aside for held sales or approved transfers (not available to sell).</summary>
    public int QuantityReserved { get; private set; }

    /// <summary>Damaged pieces kept in the warehouse (not for sale).</summary>
    public int QuantityDamaged { get; private set; }

    /// <summary>Pieces dispatched to this warehouse and not yet received.</summary>
    public int QuantityInTransit { get; private set; }

    /// <summary>Weighted average cost per piece (4 decimal places).</summary>
    public decimal AverageUnitCost { get; private set; }

    /// <summary>Value of the good and damaged pieces at cost (2 decimal places).</summary>
    public decimal StockValue { get; private set; }

    public DateTime? LastMovementAtUtc { get; private set; }

    /// <summary>When pieces last came in (purchase, opening stock, transfer, return): used for stock ageing.</summary>
    public DateTime? LastReceivedAtUtc { get; private set; }

    public int QuantityAvailable => QuantityOnHand - QuantityReserved;

    /// <summary>Good and damaged pieces: what the shop owns in this warehouse.</summary>
    public int QuantityOwned => QuantityOnHand + QuantityDamaged;

    public int Quantity(StockState state) => state switch
    {
        StockState.Good => QuantityOnHand,
        StockState.Damaged => QuantityDamaged,
        StockState.InTransit => QuantityInTransit,
        _ => throw new DomainException("Unknown stock state."),
    };

    /// <summary>
    /// How many pieces of <paramref name="state"/> can be taken out: good stock less what is reserved, or all of the
    /// damaged or in-transit pieces.
    /// </summary>
    public int Removable(StockState state) => state == StockState.Good ? QuantityAvailable : Quantity(state);

    /// <summary>
    /// Adds pieces. Good and damaged pieces are valued at <paramref name="unitCost"/> (or exactly
    /// <paramref name="value"/> when given) and the average cost is recalculated; in-transit pieces do not change
    /// the warehouse's value (the transfer carries it).
    /// </summary>
    public StockValueChange Receive(StockState state, int quantity, decimal unitCost, DateTime occurredAtUtc, decimal? value = null)
    {
        Check.PositiveQuantity(quantity, "Quantity");
        Check.UnitCost(unitCost, "Unit cost");
        var added = value is { } exact ? Check.Amount(exact, "Value") : Money.Round(quantity * unitCost);
        if (state == StockState.InTransit)
        {
            QuantityInTransit = checked(QuantityInTransit + quantity);
            LastMovementAtUtc = occurredAtUtc;
            return new StockValueChange(unitCost, added);
        }

        SetQuantity(state, checked(Quantity(state) + quantity));
        StockValue += added;
        if (QuantityOwned > 0)
        {
            AverageUnitCost = Math.Max(0, Money.RoundUnitCost(StockValue / QuantityOwned));
        }

        LastMovementAtUtc = occurredAtUtc;
        LastReceivedAtUtc = occurredAtUtc;
        return new StockValueChange(unitCost, added);
    }

    /// <summary>
    /// Takes pieces out at the average cost (in-transit pieces at <paramref name="unitCost"/> or exactly
    /// <paramref name="value"/>). Refuses to take more than <see cref="Removable"/> unless
    /// <paramref name="allowNegative"/> (only ever allowed for good stock). The last piece out takes the remaining value.
    /// Returns the cost per piece and the (negative) change of value.
    /// </summary>
    public StockValueChange Issue(StockState state, int quantity, DateTime occurredAtUtc, bool allowNegative = false, decimal? unitCost = null,
        decimal? value = null)
    {
        Check.PositiveQuantity(quantity, "Quantity");
        if (quantity > Removable(state) && !(allowNegative && state == StockState.Good))
        {
            throw new DomainException(Removable(state) <= 0
                ? "There is no stock left to take out."
                : $"Only {Removable(state)} can be taken out.");
        }

        if (state == StockState.InTransit)
        {
            var cost = Check.UnitCost(unitCost ?? 0, "Unit cost");
            var transit = value is { } exact ? Check.Amount(exact, "Value") : Money.Round(quantity * cost);
            QuantityInTransit -= quantity;
            LastMovementAtUtc = occurredAtUtc;
            return new StockValueChange(cost, -transit);
        }

        SetQuantity(state, Quantity(state) - quantity);
        var removed = QuantityOwned == 0 ? StockValue : Money.Round(quantity * AverageUnitCost);
        StockValue -= removed;
        LastMovementAtUtc = occurredAtUtc;
        return new StockValueChange(AverageUnitCost, -removed);
    }

    public void Reserve(int quantity)
    {
        Check.PositiveQuantity(quantity, "Quantity");
        if (quantity > QuantityAvailable)
        {
            throw new DomainException(QuantityAvailable <= 0 ? "There is no stock available to reserve." : $"Only {QuantityAvailable} available to reserve.");
        }

        QuantityReserved = checked(QuantityReserved + quantity);
    }

    public void Release(int quantity)
    {
        Check.PositiveQuantity(quantity, "Quantity");
        QuantityReserved = quantity > QuantityReserved ? throw new DomainException("More pieces released than reserved.") : QuantityReserved - quantity;
    }

    private void SetQuantity(StockState state, int quantity)
    {
        switch (state)
        {
            case StockState.Good:
                QuantityOnHand = quantity;
                break;
            case StockState.Damaged:
                QuantityDamaged = quantity;
                break;
            default:
                QuantityInTransit = quantity;
                break;
        }
    }
}

/// <summary>Why stock moved. Stored by name: existing names must never be renamed.</summary>
public enum InventoryTransactionType
{
    Opening = 0,
    GoodsReceipt = 1,
    Sale = 2,
    SaleReturn = 3,
    PurchaseReturn = 4,
    AdjustmentIn = 5,
    AdjustmentOut = 6,
    TransferOut = 7,
    TransferIn = 8,
    CountCorrection = 9,

    /// <summary>Good pieces found damaged (moved to the damaged stock of the same warehouse).</summary>
    Damaged = 10,

    /// <summary>Damaged pieces thrown away or given up.</summary>
    DamagedWriteOff = 11,

    /// <summary>Damaged pieces repaired and back in saleable stock.</summary>
    DamagedRepaired = 12,

    /// <summary>Pieces that cannot be found (lost or stolen), also pieces that never arrived from a transfer.</summary>
    Missing = 13,
    BranchTransferOut = 14,
    BranchTransferIn = 15,
}

/// <summary>
/// One stock movement (append-only ledger). Every change of stock is a row here with the document that caused it;
/// a mistake is corrected by a new document, never by editing a row. A document line can post only once per
/// warehouse, type and stock state (unique index), so a repeated posting is refused.
/// </summary>
public sealed class InventoryTransaction : Entity, IAppendOnly
{
    public const int ReasonMaxLength = 200;
    public const int ColourMaxLength = 100;
    public const int SizeMaxLength = 20;

    private InventoryTransaction()
    {
    }

    public InventoryTransaction(InventoryMovement movement, int balanceAfter, StockValueChange value)
    {
        ArgumentNullException.ThrowIfNull(movement);
        BranchId = Check.Id(movement.BranchId, "branch");
        WarehouseId = Check.Id(movement.WarehouseId, "warehouse");
        ProductId = Check.Id(movement.ProductId, "article");
        ProductVariantId = Check.Id(movement.ProductVariantId, "product variant");
        Colour = Check.Optional(movement.Colour, ColourMaxLength, "Colour");
        Size = Check.Optional(movement.Size, SizeMaxLength, "Size");
        State = Check.Defined(movement.State, "stock state");
        Type = Check.Defined(movement.Type, "movement type");
        QuantityChange = Check.NonZeroQuantity(movement.QuantityChange, "Quantity change");
        UnitCost = Check.UnitCost(value.UnitCost, "Unit cost");
        ValueChange = Check.SignedAmount(value.Value, "Value");
        BalanceAfter = balanceAfter;
        OccurredAtUtc = movement.OccurredAtUtc;
        BusinessDate = movement.BusinessDate;
        FromWarehouseId = Check.OptionalId(movement.FromWarehouseId);
        ToWarehouseId = Check.OptionalId(movement.ToWarehouseId);
        SourceDocumentType = Check.Defined(movement.SourceDocumentType, "document type");
        SourceDocumentId = Check.Id(movement.SourceDocumentId, "source document");
        SourceLineId = Check.OptionalId(movement.SourceLineId);
        SourceDocumentNumber = Check.Optional(movement.SourceDocumentNumber, PostableDocument.NumberMaxLength, "Document number");
        UserId = movement.UserId;
        ApprovedByUserId = Check.OptionalId(movement.ApprovedByUserId);
        Reason = Check.Optional(movement.Reason, ReasonMaxLength, "Reason");
    }

    public Guid BranchId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid ProductVariantId { get; private set; }

    /// <summary>The colour's name when the movement was posted (kept even if the colour is renamed later).</summary>
    public string? Colour { get; private set; }

    /// <summary>The size label when the movement was posted.</summary>
    public string? Size { get; private set; }
    public StockState State { get; private set; }
    public InventoryTransactionType Type { get; private set; }

    /// <summary>Pieces in (+) or out (−) of <see cref="State"/> stock in <see cref="WarehouseId"/>.</summary>
    public int QuantityChange { get; private set; }
    public decimal UnitCost { get; private set; }

    /// <summary>Change of the stock value (signed, 2 decimal places); the ledger's values add up to the balances' values.</summary>
    public decimal ValueChange { get; private set; }

    /// <summary>Pieces of <see cref="State"/> stock in the warehouse after this movement.</summary>
    public int BalanceAfter { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    /// <summary>The shop's business date (Pakistan time) of the movement.</summary>
    public DateOnly BusinessDate { get; private set; }

    /// <summary>Where the pieces came from (a warehouse), when they came from one.</summary>
    public Guid? FromWarehouseId { get; private set; }

    /// <summary>Where the pieces went (a warehouse), when they went to one.</summary>
    public Guid? ToWarehouseId { get; private set; }
    public DocumentType SourceDocumentType { get; private set; }
    public Guid SourceDocumentId { get; private set; }
    public Guid? SourceLineId { get; private set; }
    public string? SourceDocumentNumber { get; private set; }

    /// <summary>Who posted the movement.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>Who approved it (the poster when they may approve, otherwise the manager).</summary>
    public Guid? ApprovedByUserId { get; private set; }
    public string? Reason { get; private set; }
}

/// <summary>Everything needed to post one ledger row (except the balance and value, which the balance computes).</summary>
public sealed record InventoryMovement(
    Guid BranchId,
    Guid WarehouseId,
    Guid ProductId,
    Guid ProductVariantId,
    string? Colour,
    string? Size,
    StockState State,
    InventoryTransactionType Type,
    int QuantityChange,
    DateTime OccurredAtUtc,
    DateOnly BusinessDate,
    DocumentType SourceDocumentType,
    Guid SourceDocumentId,
    Guid? SourceLineId,
    string? SourceDocumentNumber,
    Guid? UserId)
{
    public Guid? FromWarehouseId { get; init; }
    public Guid? ToWarehouseId { get; init; }
    public Guid? ApprovedByUserId { get; init; }
    public string? Reason { get; init; }
}

public enum ReservationReason
{
    HeldSale = 0,
    StockTransfer = 1,
    CustomerOrder = 2,
}

/// <summary>Pieces set aside for a held sale or a transfer until it is completed, released or expires.</summary>
public sealed class InventoryReservation : AuditableEntity
{
    private InventoryReservation()
    {
    }

    public InventoryReservation(Guid warehouseId, Guid productVariantId, int quantity, ReservationReason reason, Guid? sourceId, DateTime? expiresAtUtc)
    {
        WarehouseId = Check.Id(warehouseId, "warehouse");
        ProductVariantId = Check.Id(productVariantId, "product variant");
        Quantity = Check.PositiveQuantity(quantity, "Quantity");
        Reason = Check.Defined(reason, "reason");
        SourceId = Check.OptionalId(sourceId);
        ExpiresAtUtc = expiresAtUtc;
    }

    public Guid WarehouseId { get; private set; }
    public Guid ProductVariantId { get; private set; }
    public int Quantity { get; private set; }
    public ReservationReason Reason { get; private set; }

    /// <summary>The held sale or transfer the pieces are reserved for.</summary>
    public Guid? SourceId { get; private set; }
    public DateTime? ExpiresAtUtc { get; private set; }
    public DateTime? ReleasedAtUtc { get; private set; }

    public void Release(DateTime nowUtc) => ReleasedAtUtc ??= nowUtc;
}

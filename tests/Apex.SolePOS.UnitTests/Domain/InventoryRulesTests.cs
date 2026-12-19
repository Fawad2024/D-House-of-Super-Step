using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Inventory;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>Moving weighted-average costing, damaged and in-transit stock, document stages and the alert rules.</summary>
public sealed class InventoryRulesTests
{
    private static readonly Guid Branch = Guid.CreateVersion7();
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly DateTime Now = new(2026, 12, 14, 5, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_average_cost_follows_the_value_and_the_last_piece_takes_what_is_left()
    {
        var balance = new InventoryBalance(Guid.CreateVersion7(), Guid.CreateVersion7());
        balance.Receive(StockState.Good, 3, 1_000m, Now);
        balance.Receive(StockState.Good, 1, 1_001m, Now);
        Assert.Equal(1_000.25m, balance.AverageUnitCost);
        Assert.Equal(4_001m, balance.StockValue);

        // Rounding never leaves value behind: three issues at the average, then the last piece takes the rest.
        var issued = Enumerable.Range(0, 4).Select(_ => balance.Issue(StockState.Good, 1, Now).Value).ToList();
        Assert.Equal(-4_001m, issued.Sum());
        Assert.Equal((0, 0m), (balance.QuantityOnHand, balance.StockValue));
        Assert.Throws<DomainException>(() => balance.Issue(StockState.Good, 1, Now));
    }

    [Fact]
    public void Damaged_pieces_keep_their_value_and_cannot_be_sold_or_reserved()
    {
        var balance = new InventoryBalance(Guid.CreateVersion7(), Guid.CreateVersion7());
        balance.Receive(StockState.Good, 5, 2_000m, Now);
        var moved = balance.Issue(StockState.Good, 2, Now);
        balance.Receive(StockState.Damaged, 2, moved.UnitCost, Now, -moved.Value);
        Assert.Equal((3, 2, 10_000m, 2_000m), (balance.QuantityOnHand, balance.QuantityDamaged, balance.StockValue, balance.AverageUnitCost));
        Assert.Equal(3, balance.QuantityAvailable);
        Assert.Equal(2, balance.Removable(StockState.Damaged));
        Assert.Throws<DomainException>(() => balance.Reserve(4));
        Assert.Throws<DomainException>(() => balance.Issue(StockState.Damaged, 3, Now));
        Assert.Throws<DomainException>(() => balance.Issue(StockState.Damaged, 3, Now, allowNegative: true)); // only good stock may go negative
    }

    [Fact]
    public void In_transit_pieces_do_not_change_the_locations_value()
    {
        var balance = new InventoryBalance(Guid.CreateVersion7(), Guid.CreateVersion7());
        balance.Receive(StockState.Good, 1, 900m, Now);
        var change = balance.Receive(StockState.InTransit, 4, 1_000m, Now, 4_000m);
        Assert.Equal(4_000m, change.Value);
        Assert.Equal((4, 900m, 900m), (balance.QuantityInTransit, balance.StockValue, balance.AverageUnitCost));
        var arrived = balance.Issue(StockState.InTransit, 3, Now, unitCost: 1_000m, value: 3_000m);
        Assert.Equal(-3_000m, arrived.Value);
        balance.Receive(StockState.Good, 3, 1_000m, Now, 3_000m);
        Assert.Equal((4, 1, 3_900m, 975m), (balance.QuantityOnHand, balance.QuantityInTransit, balance.StockValue, balance.AverageUnitCost));
    }

    [Fact]
    public void Adjustment_reasons_decide_the_direction_and_kind_of_stock()
    {
        Assert.Equal(AdjustmentDirection.Remove, AdjustmentReasons.Direction(AdjustmentReason.Lost));
        Assert.Equal(AdjustmentDirection.Add, AdjustmentReasons.Direction(AdjustmentReason.Found));
        Assert.Equal(AdjustmentDirection.Either, AdjustmentReasons.Direction(AdjustmentReason.Correction));
        Assert.Equal(StockState.Damaged, AdjustmentReasons.SourceState(AdjustmentReason.DamagedWriteOff));
        Assert.True(AdjustmentReasons.MovesBetweenStates(AdjustmentReason.Repaired));
        Assert.DoesNotContain(AdjustmentReason.OpeningStock, AdjustmentReasons.Selectable);
        Assert.Equal("Missing", AdjustmentReasons.Describe(AdjustmentReason.Lost));

        var adjustment = new StockAdjustment(Branch, Guid.CreateVersion7(), Today, AdjustmentReason.Lost);
        var variant = Guid.CreateVersion7();
        adjustment.AddLine(variant, -2, 100m);
        Assert.Throws<DomainException>(() => adjustment.AddLine(variant, -1, 100m)); // each size once
        adjustment.RequestApproval(Guid.CreateVersion7(), Now);
        Assert.True(adjustment.IsAwaitingApproval);
        Assert.Throws<DomainException>(() => adjustment.AddLine(Guid.CreateVersion7(), -1, 100m));
        adjustment.Reject(Guid.CreateVersion7(), "Found it");
        Assert.Equal(DocumentStatus.Cancelled, adjustment.Status);

        var wrongSign = new StockAdjustment(Branch, Guid.CreateVersion7(), Today, AdjustmentReason.Found);
        wrongSign.AddLine(Guid.CreateVersion7(), -1, 100m);
        Assert.Throws<DomainException>(() => wrongSign.Post("ADJ-1", Now, null));
    }

    [Fact]
    public void A_transfer_goes_through_its_stages_in_order()
    {
        var transfer = new StockTransfer(Branch, Guid.CreateVersion7(), Branch, Guid.CreateVersion7(), Today);
        Assert.Throws<DomainException>(() => new StockTransfer(Branch, transfer.FromWarehouseId, Branch, transfer.FromWarehouseId, Today));
        var line = transfer.AddLine(Guid.CreateVersion7(), 5);
        Assert.Throws<DomainException>(() => transfer.Dispatch(Guid.CreateVersion7(), Now)); // not approved
        transfer.Approve("TRF-000001", Guid.CreateVersion7(), Now);
        Assert.Equal((TransferStage.Approved, DocumentStatus.Draft, "TRF-000001"), (transfer.Stage, transfer.Status, transfer.Number));
        Assert.Throws<DomainException>(() => transfer.AddLine(Guid.CreateVersion7(), 1));
        transfer.RecordDispatch(line, 100m, 500m);
        transfer.Dispatch(Guid.CreateVersion7(), Now);
        Assert.Throws<DomainException>(() => transfer.CancelTransfer()); // the stock has left
        Assert.Throws<DomainException>(() => transfer.RecordReceipt(line, 6, 600m));
        transfer.RecordReceipt(line, 4, 400m);
        transfer.Receive(Guid.CreateVersion7(), Now);
        Assert.Equal((1, 100m), (line.ShortQuantity, line.ShortValue));
        transfer.Complete(Now, Guid.CreateVersion7());
        Assert.Equal((TransferStage.Completed, DocumentStatus.Posted, "TRF-000001"), (transfer.Stage, transfer.Status, transfer.Number));
        Assert.False(transfer.IsBranchTransfer);
        Assert.True(new StockTransfer(Branch, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Today).IsBranchTransfer);
    }

    [Fact]
    public void A_count_sheet_needs_every_item_counted_and_can_be_sent_back()
    {
        var count = new StockCount(Branch, Guid.CreateVersion7(), Today, "All items");
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        count.AddItem(a, 4);
        count.AddItem(b, 0);
        count.RecordCount(a, 3);
        Assert.Throws<DomainException>(() => count.Submit(Guid.CreateVersion7(), Now));
        count.RecordCount(b, 1);
        count.Submit(Guid.CreateVersion7(), Now);
        Assert.True(count.IsSubmitted);
        Assert.Throws<DomainException>(() => count.RecordCount(a, 4));
        count.Reopen();
        count.RecordCount(a, 4);
        Assert.Equal([0, 1], count.Lines.Select(l => l.Difference ?? 99));
    }

    [Fact]
    public void Alerts_are_worked_out_from_stock_and_sales()
    {
        var product = Guid.CreateVersion7();
        StockRow Row(string colour, string size, int order, int onHand, DateTime? received, int lowAt = 2) =>
            new(Guid.CreateVersion7(), "Shop", Guid.CreateVersion7(), product, "1056", "Heel", "Heels", null, colour, size, order, null, StockUnit.Pair, 4_500m,
                lowAt, 10, true, onHand, 0, 0, 0, 2_500m, onHand * 2_500m, received);

        var old = Now.AddDays(-100);
        var rows = new List<StockRow>
        {
            Row("Black", "36", 1, 12, old),
            Row("Black", "37", 2, 1, Now),
            Row("Black", "38", 3, 0, old),
        };
        var sales = new Dictionary<Guid, VariantSales> { [rows[1].VariantId] = new(Now.AddDays(-1), 9) };
        var alerts = StockAlertService.Build(rows, sales, StockAlertSettings.Default, Now, canSeeCost: false);

        Assert.Contains(alerts, a => a.Kind == StockAlertKind.DeadStock && a.VariantId == rows[0].VariantId && a.DaysWithoutSale == 100 && a.Value is null);
        Assert.Contains(alerts, a => a.Kind == StockAlertKind.LowStock && a.VariantId == rows[1].VariantId);
        Assert.Contains(alerts, a => a.Kind == StockAlertKind.OutOfStock && a.VariantId == rows[2].VariantId);
        Assert.Contains(alerts, a => a.Kind == StockAlertKind.Overstock && a.VariantId == rows[0].VariantId && a.Quantity == 12 && a.Limit == 10);
        Assert.Contains(alerts, a => a.Kind == StockAlertKind.MissingSizes && a.Message == "Missing size 38.");
        Assert.Equal(9, alerts.Single(a => a.Kind == StockAlertKind.Reorder && a.VariantId == rows[1].VariantId).Suggested); // up to the maximum of 10
        var withoutMaximum = StockAlertService.Build([rows[1] with { MaximumStockLevel = null }, rows[2] with { MaximumStockLevel = null }], sales,
            StockAlertSettings.Default, Now, canSeeCost: false);
        Assert.Equal(8, withoutMaximum.Single(a => a.Kind == StockAlertKind.Reorder && a.VariantId == rows[1].VariantId).Suggested); // sold 9, has 1
        Assert.Equal(4, withoutMaximum.Single(a => a.Kind == StockAlertKind.Reorder && a.VariantId == rows[2].VariantId).Suggested); // twice the low level
        Assert.DoesNotContain(alerts, a => a.Kind is StockAlertKind.SlowMoving or StockAlertKind.DeadStock && a.VariantId == rows[1].VariantId);
    }

    [Fact]
    public void Units_are_named_in_pairs_or_pieces()
    {
        Assert.Equal("1 pair", StockUnits.Format(1, StockUnit.Pair));
        Assert.Equal("3 pairs", StockUnits.Format(3, StockUnit.Pair));
        Assert.Equal("2 pieces", StockUnits.Format(2, StockUnit.Piece));
    }
}

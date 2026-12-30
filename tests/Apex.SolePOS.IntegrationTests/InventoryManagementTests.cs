using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Inventory management end to end: adjustments with approval, moving-average costing through the posting engine,
/// transfers with in-transit stock, physical counts, alerts, reports, concurrency and the reconciliation of the
/// stock ledger with the balances and the accounts.
/// </summary>
public sealed class InventoryManagementTests
{
    private const string StaffPassword = ProductCatalogTests.StaffPassword;

    internal sealed record Shop(TestHost Host, Guid Heel, Dictionary<string, Guid> Variants, Guid Warehouse);

    /// <summary>Signed in as the administrator, with article 1056 (Black and Beige, 36–38, cost 2,500).</summary>
    internal static async Task<Shop> ShopAsync(TestHost host)
    {
        await host.SetUpAndSignInAsAdminAsync();
        var heel = await ProductCatalogTests.CreateHeelAsync(host);
        var variants = (await host.Get<ProductService>().GetDetailsAsync(heel)).Variants.ToDictionary(v => v.Sku, v => v.Id);
        var warehouse = Assert.Single(await host.Get<StockService>().GetWarehousesAsync()).Id;
        return new Shop(host, heel, variants, warehouse);
    }

    internal static Task<OpeningStockResult> OpeningAsync(Shop shop, string sku, int quantity, Guid? warehouse = null) =>
        shop.Host.Get<StockService>().PostOpeningStockAsync(new OpeningStockRequest(shop.Heel, warehouse ?? shop.Warehouse, [new OpeningStockLine(shop.Variants[sku], quantity)]));

    internal static async Task<InventoryBalance> BalanceAsync(Shop shop, string sku, Guid? warehouse = null)
    {
        await using var db = shop.Host.CreateDbContext();
        return await db.InventoryBalances.AsNoTracking().SingleOrDefaultAsync(b => b.ProductVariantId == shop.Variants[sku] && b.WarehouseId == (warehouse ?? shop.Warehouse))
            ?? new InventoryBalance(warehouse ?? shop.Warehouse, shop.Variants[sku]);
    }

    private static async Task<decimal> AccountBalanceAsync(TestHost host, string code)
    {
        await using var db = host.CreateDbContext();
        var account = await db.Accounts.SingleAsync(a => a.Code == code);
        var lines = await db.JournalEntryLines.Where(l => l.AccountId == account.Id).Select(l => new { l.Debit, l.Credit }).ToListAsync();
        return lines.Sum(l => l.Debit - l.Credit);
    }

    private static async Task AssertReconciledAsync(TestHost host)
    {
        var result = await host.Get<StockReportService>().ReconcileAsync();
        Assert.True(result.IsBalanced, string.Join("; ", result.Issues.Select(i => $"{i.Check} {i.Item} {i.Location}: {i.Expected} vs {i.Actual}")));
    }

    [Fact]
    public async Task Adjustments_move_stock_and_value_and_post_gains_and_losses_to_the_accounts()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var adjustments = host.Get<StockAdjustmentService>();
        var opening = await OpeningAsync(shop, "1056-BLK-36", 10);
        Assert.Equal(25_000m, await AccountBalanceAsync(host, SystemAccounts.Inventory));
        Assert.Equal(-25_000m, await AccountBalanceAsync(host, SystemAccounts.OpeningBalanceEquity));

        // Damaged: good → damaged, same value, no journal.
        var damaged = await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Damaged, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 2)], "Scuffed heel"));
        Assert.True(damaged.IsPosted);
        Assert.Equal("ADJ-000002", damaged.Number);
        Assert.Null(damaged.JournalNumber);
        var balance = await BalanceAsync(shop, "1056-BLK-36");
        Assert.Equal((8, 2, 25_000m, 2_500m), (balance.QuantityOnHand, balance.QuantityDamaged, balance.StockValue, balance.AverageUnitCost));

        // Missing: a loss to the accounts at the average cost.
        var missing = await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Lost, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)]));
        Assert.NotNull(missing.JournalNumber);
        Assert.Equal(2_500m, await AccountBalanceAsync(host, SystemAccounts.InventoryAdjustments));

        // Found, written off, repaired and a correction.
        await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Found, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)]));
        await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.DamagedWriteOff, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)]));
        await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Repaired, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)]));
        await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Correction,
            [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], -2), new AdjustmentLineInput(shop.Variants["1056-BLK-37"], 3)]));
        balance = await BalanceAsync(shop, "1056-BLK-36");
        Assert.Equal((7, 0, 17_500m), (balance.QuantityOnHand, balance.QuantityDamaged, balance.StockValue));
        Assert.Equal(3, (await BalanceAsync(shop, "1056-BLK-37")).QuantityOnHand);

        // More than is there, a minus sign where the reason decides the direction, and opening stock are refused.
        var tooMany = await Assert.ThrowsAsync<AppValidationException>(() =>
            adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Lost, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 8)])));
        Assert.Contains("7", tooMany.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Lost, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], -1)])));
        await Assert.ThrowsAsync<AppValidationException>(() =>
            adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.OpeningStock, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)])));
        await Assert.ThrowsAsync<AppValidationException>(() =>
            adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Damaged, [new AdjustmentLineInput(shop.Variants["1056-BEI-36"], 1)])));

        // Every movement is in the ledger with type, state, reason, user and approver.
        await using (var db = host.CreateDbContext())
        {
            var rows = await db.InventoryTransactions.Where(t => t.ProductVariantId == shop.Variants["1056-BLK-36"]).ToListAsync();
            Assert.Contains(rows, r => r.Type == InventoryTransactionType.Damaged && r.State == StockState.Damaged && r.QuantityChange == 2 && r.Reason == "Damaged: Scuffed heel");
            Assert.Contains(rows, r => r.Type == InventoryTransactionType.Missing && r.QuantityChange == -1 && r.ValueChange == -2_500m);
            Assert.Contains(rows, r => r.Type == InventoryTransactionType.DamagedWriteOff && r.State == StockState.Damaged);
            Assert.All(rows, r => Assert.NotNull(r.ApprovedByUserId));
            Assert.All(rows, r => Assert.Equal("Black", r.Colour));
            Assert.All(rows, r => Assert.Equal("36", r.Size));
            Assert.All(rows, r => Assert.Equal(shop.Heel, r.ProductId));
            Assert.Equal(balance.StockValue, rows.Where(r => r.State != StockState.InTransit).Sum(r => r.ValueChange));
        }

        var list = await adjustments.GetListAsync();
        Assert.Equal(6, list.Count); // opening stock is not listed with adjustments
        var details = await adjustments.GetDetailsAsync(list.Single(a => a.Reason == AdjustmentReason.Correction).Id);
        Assert.Equal([-2, 3], details.Lines.Select(l => l.QuantityChange).Order());
        Assert.Equal(-5_000m + 7_500m, details.Summary.Value);
        Assert.Equal("ADJ-000001", opening.DocumentNumber);
        await AssertReconciledAsync(host);
    }

    [Fact]
    public async Task Adjustments_by_staff_who_cannot_approve_wait_for_a_manager_who_approves_or_rejects()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        await OpeningAsync(shop, "1056-BLK-36", 5);
        var roles = host.Get<RoleManagementService>();
        var clerkRole = await roles.CreateRoleAsync("Stock clerk", "Counts and enters stock");
        await roles.SetPermissionsAsync(clerkRole, [Permissions.InventoryViewStock, Permissions.InventoryAdjustStock]);
        var clerk = await host.CreateAndSignInAsync("clerk", clerkRole, StaffPassword);
        var adjustments = host.Get<StockAdjustmentService>();

        var request = await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Lost, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 2)], "Not on shelf"));
        Assert.False(request.IsPosted);
        Assert.Null(request.Number);
        Assert.Equal(5, (await BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand);
        var waiting = Assert.Single(await adjustments.GetListAsync(AdjustmentListFilter.AwaitingApproval));
        Assert.Equal("Waiting for approval", waiting.Status);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => adjustments.ApproveAsync(request.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => adjustments.RejectAsync(request.Id, "No"));

        // Asking for more than is there is refused at once, not when the manager approves.
        await Assert.ThrowsAsync<AppValidationException>(() =>
            adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Lost, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 6)])));
        var second = await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Damaged, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)]));

        await ProductCatalogTests.SignInAgainAsync(host, TestHost.AdminUsername, TestHost.AdminPassword);
        var approved = await adjustments.ApproveAsync(request.Id);
        Assert.True(approved.IsPosted);
        Assert.Equal("ADJ-000002", approved.Number);
        Assert.Equal(3, (await BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand);
        await using (var db = host.CreateDbContext())
        {
            var row = await db.InventoryTransactions.SingleAsync(t => t.Type == InventoryTransactionType.Missing);
            Assert.Equal(clerk.UserId, row.UserId);
            Assert.NotEqual(clerk.UserId, row.ApprovedByUserId);
            Assert.Equal("ADJ-000002", row.SourceDocumentNumber);
        }

        var again = await Assert.ThrowsAsync<AppValidationException>(() => adjustments.ApproveAsync(request.Id));
        Assert.Contains("ADJ-000002", again.Message, StringComparison.Ordinal);

        await adjustments.RejectAsync(second.Id, "Not damaged, just dusty");
        Assert.Equal((3, 0), ((await BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand, (await BalanceAsync(shop, "1056-BLK-36")).QuantityDamaged));
        var rejected = Assert.Single(await adjustments.GetListAsync(AdjustmentListFilter.Rejected));
        Assert.Equal("Rejected", rejected.Status);
        Assert.Equal("Not damaged, just dusty", (await adjustments.GetDetailsAsync(rejected.Id)).RejectionReason);
        await Assert.ThrowsAsync<AppValidationException>(() => adjustments.ApproveAsync(second.Id));
        await AssertReconciledAsync(host);
    }

    [Fact]
    public async Task The_engine_costs_receipts_sales_and_returns_at_the_moving_weighted_average()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var variant = shop.Variants["1056-BEI-38"];
        var user = host.Session.CurrentUser!.UserId;
        var now = host.Clock.Now.UtcDateTime;
        var date = DateOnly.FromDateTime(now);

        async Task<IReadOnlyList<PostedStockChange>> PostAsync(DocumentType type, InventoryTransactionType movement, int quantity, decimal? cost = null, bool allowNegative = false)
        {
            await using var db = host.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var context = new StockPostingContext(type, Guid.CreateVersion7(), $"T-{Guid.CreateVersion7():N}"[..12], user, user, now, date);
            var posted = await InventoryPoster.PostAsync(db, context,
                [new StockChange(shop.Warehouse, variant, StockState.Good, movement, quantity) { UnitCost = cost, LineId = Guid.CreateVersion7(), AllowNegative = allowNegative }],
                CancellationToken.None);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return posted;
        }

        await PostAsync(DocumentType.GoodsReceipt, InventoryTransactionType.GoodsReceipt, 10, 1_000m);
        await PostAsync(DocumentType.GoodsReceipt, InventoryTransactionType.GoodsReceipt, 10, 1_300m);
        var balance = await BalanceAsync(shop, "1056-BEI-38");
        Assert.Equal((20, 1_150m, 23_000m), (balance.QuantityOnHand, balance.AverageUnitCost, balance.StockValue));

        // The sale line keeps the cost of the moment it was sold; a return comes back at that original cost.
        var sale = Assert.Single(await PostAsync(DocumentType.Sale, InventoryTransactionType.Sale, -3));
        Assert.Equal((1_150m, -3_450m), (sale.Value.UnitCost, sale.Value.Value));
        Assert.Equal(1_150m, sale.Transaction.UnitCost);
        await PostAsync(DocumentType.GoodsReceipt, InventoryTransactionType.GoodsReceipt, 3, 1_500m);
        balance = await BalanceAsync(shop, "1056-BEI-38");
        Assert.Equal((20, 1_202.5m), (balance.QuantityOnHand, balance.AverageUnitCost));
        var saleReturn = Assert.Single(await PostAsync(DocumentType.SaleReturn, InventoryTransactionType.SaleReturn, 1, sale.Value.UnitCost));
        Assert.Equal(1_150m, saleReturn.Value.UnitCost);

        // A supplier return leaves at the average; nobody can sell more than there is unless the engine is told to.
        await PostAsync(DocumentType.PurchaseReturn, InventoryTransactionType.PurchaseReturn, -2);
        var refused = await Assert.ThrowsAsync<AppValidationException>(() => PostAsync(DocumentType.Sale, InventoryTransactionType.Sale, -20));
        Assert.Contains("19", refused.Message, StringComparison.Ordinal);
        await PostAsync(DocumentType.Sale, InventoryTransactionType.Sale, -19);
        balance = await BalanceAsync(shop, "1056-BEI-38");
        Assert.Equal((0, 0m), (balance.QuantityOnHand, balance.StockValue)); // the last piece takes the remaining value
        await PostAsync(DocumentType.Sale, InventoryTransactionType.Sale, -1, allowNegative: true);
        Assert.Equal(-1, (await BalanceAsync(shop, "1056-BEI-38")).QuantityOnHand);

        await using var check = host.CreateDbContext();
        var ledger = await check.InventoryTransactions.Where(t => t.ProductVariantId == variant).ToListAsync();
        Assert.Equal((await BalanceAsync(shop, "1056-BEI-38")).StockValue, ledger.Sum(t => t.ValueChange));
        Assert.Equal(-1, ledger.Sum(t => t.QuantityChange));
    }

    [Fact]
    public async Task Transfers_reserve_then_hold_stock_in_transit_and_write_off_what_never_arrived()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var godown = (await host.Get<WarehouseService>().CreateAsync("Godown")).Id;
        await OpeningAsync(shop, "1056-BLK-36", 10);
        var transfers = host.Get<StockTransferService>();
        var black36 = shop.Variants["1056-BLK-36"];

        var id = await transfers.CreateAsync(new TransferRequest(shop.Warehouse, godown, [new TransferLineInput(black36, 6)], "For the weekend"));
        Assert.Equal(TransferStage.Draft, (await transfers.GetDetailsAsync(id)).Summary.Stage);
        Assert.Equal(10, (await BalanceAsync(shop, "1056-BLK-36")).QuantityAvailable);
        await Assert.ThrowsAsync<AppValidationException>(() => transfers.DispatchAsync(id));

        var number = await transfers.ApproveAsync(id);
        Assert.Equal("TRF-000001", number);
        var source = await BalanceAsync(shop, "1056-BLK-36");
        Assert.Equal((10, 6, 4), (source.QuantityOnHand, source.QuantityReserved, source.QuantityAvailable));
        await Assert.ThrowsAsync<AppValidationException>(() => transfers.CreateAsync(new TransferRequest(shop.Warehouse, godown, [new TransferLineInput(black36, 5)])));

        await transfers.DispatchAsync(id);
        source = await BalanceAsync(shop, "1056-BLK-36");
        var target = await BalanceAsync(shop, "1056-BLK-36", godown);
        Assert.Equal((4, 0, 10_000m), (source.QuantityOnHand, source.QuantityReserved, source.StockValue));
        Assert.Equal((0, 6, 0m), (target.QuantityOnHand, target.QuantityInTransit, target.StockValue));
        Assert.Equal(15_000m, await AccountBalanceAsync(host, SystemAccounts.GoodsInTransit));
        Assert.Equal(10_000m, await AccountBalanceAsync(host, SystemAccounts.Inventory));
        await AssertReconciledAsync(host);

        // Five of six arrive: they are in stock; one waits for a manager to complete the transfer.
        var line = Assert.Single((await transfers.GetDetailsAsync(id)).Lines);
        Assert.Equal(TransferStage.Received, await transfers.ReceiveAsync(id, [new TransferReceiptLine(line.LineId, 5)]));
        target = await BalanceAsync(shop, "1056-BLK-36", godown);
        Assert.Equal((5, 1, 12_500m, 2_500m), (target.QuantityOnHand, target.QuantityInTransit, target.StockValue, target.AverageUnitCost));
        Assert.Equal(2_500m, await AccountBalanceAsync(host, SystemAccounts.GoodsInTransit));
        await AssertReconciledAsync(host);

        await transfers.CompleteAsync(id);
        var completed = await transfers.GetDetailsAsync(id);
        Assert.Equal(TransferStage.Completed, completed.Summary.Stage);
        Assert.Equal(1, completed.Summary.Missing);
        Assert.Equal(2_500m, completed.ShortValue);
        Assert.Equal(0, (await BalanceAsync(shop, "1056-BLK-36", godown)).QuantityInTransit);
        Assert.Equal(0m, await AccountBalanceAsync(host, SystemAccounts.GoodsInTransit));
        Assert.Equal(2_500m, await AccountBalanceAsync(host, SystemAccounts.InventoryAdjustments));
        await Assert.ThrowsAsync<AppValidationException>(() => transfers.CompleteAsync(id));
        await Assert.ThrowsAsync<AppValidationException>(() => transfers.CancelAsync(id));
        await using (var db = host.CreateDbContext())
        {
            var transfer = await db.StockTransfers.SingleAsync(t => t.Id == id);
            Assert.Equal(DocumentStatus.Posted, transfer.Status);
            var types = await db.InventoryTransactions.Where(t => t.SourceDocumentId == id).Select(t => new { t.Type, t.State, t.QuantityChange, t.WarehouseId }).ToListAsync();
            Assert.Contains(types, t => t.Type == InventoryTransactionType.TransferOut && t.State == StockState.Good && t.QuantityChange == -6 && t.WarehouseId == shop.Warehouse);
            Assert.Contains(types, t => t.Type == InventoryTransactionType.TransferOut && t.State == StockState.InTransit && t.QuantityChange == 6 && t.WarehouseId == godown);
            Assert.Contains(types, t => t.Type == InventoryTransactionType.TransferIn && t.State == StockState.Good && t.QuantityChange == 5);
            Assert.Contains(types, t => t.Type == InventoryTransactionType.Missing && t.State == StockState.InTransit && t.QuantityChange == -1);
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"StockTransfers\" SET \"Notes\" = 'x'"));
        }

        // A transfer cancelled before it left gives its reserved pieces back.
        var cancelled = await transfers.CreateAsync(new TransferRequest(shop.Warehouse, godown, [new TransferLineInput(black36, 4)]));
        await transfers.ApproveAsync(cancelled);
        Assert.Equal(0, (await BalanceAsync(shop, "1056-BLK-36")).QuantityAvailable);
        await transfers.CancelAsync(cancelled);
        Assert.Equal(4, (await BalanceAsync(shop, "1056-BLK-36")).QuantityAvailable);
        Assert.Equal(TransferStage.Cancelled, (await transfers.GetDetailsAsync(cancelled)).Summary.Stage);

        // A transfer received in full completes at once.
        var full = await transfers.CreateAsync(new TransferRequest(godown, shop.Warehouse, [new TransferLineInput(black36, 2)]));
        await transfers.ApproveAsync(full);
        await transfers.DispatchAsync(full);
        Assert.Equal(TransferStage.Completed, await transfers.ReceiveAsync(full, []));
        Assert.Equal(6, (await BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand);
        await AssertReconciledAsync(host);
        Assert.Equal(2, (await transfers.GetListAsync(TransferListFilter.Completed)).Count(t => t.Stage == TransferStage.Completed));
    }

    [Fact]
    public async Task Transfers_need_the_approve_transfer_permission_to_be_approved_and_completed()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var godown = (await host.Get<WarehouseService>().CreateAsync("Godown")).Id;
        await OpeningAsync(shop, "1056-BLK-36", 3);
        var roles = host.Get<RoleManagementService>();
        var porter = await roles.CreateRoleAsync("Porter", "Moves stock");
        await roles.SetPermissionsAsync(porter, [Permissions.InventoryViewStock, Permissions.InventoryTransferStock]);
        await host.CreateAndSignInAsync("porter", porter, StaffPassword);
        var transfers = host.Get<StockTransferService>();
        var id = await transfers.CreateAsync(new TransferRequest(shop.Warehouse, godown, [new TransferLineInput(shop.Variants["1056-BLK-36"], 2)]));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => transfers.ApproveAsync(id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<WarehouseService>().CreateAsync("Second godown"));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<StockAdjustmentService>().SubmitAsync(
            new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Found, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)])));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<StockCountService>().StartAsync(new CountRequest(shop.Warehouse)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<StockReportService>().ReconcileAsync());
        Assert.Equal(TransferStage.Draft, (await transfers.GetDetailsAsync(id)).Summary.Stage);

        // Cost columns are hidden from people who may not see purchase costs.
        var report = await host.Get<StockReportService>().RunAsync(new StockReportQuery(StockReportKind.ArticleStock));
        Assert.DoesNotContain(report.Columns, c => c.Kind is ReportColumnKind.UnitCost || c.Name == "Stock value");
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<StockReportService>().RunAsync(new StockReportQuery(StockReportKind.Valuation)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Get<StockReportService>().ExportAsync(new StockReportQuery(StockReportKind.ArticleStock), new MemoryStream()));
    }

    [Fact]
    public async Task Branch_transfers_leave_one_branch_and_are_received_by_the_other()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        await OpeningAsync(shop, "1056-BEI-37", 4);
        Guid mainBranch;
        Guid otherBranch;
        Guid otherWarehouse;
        await using (var db = host.CreateDbContext())
        {
            var main = await db.Branches.SingleAsync();
            mainBranch = main.Id;
            var branch = new Domain.Organizations.Branch(main.OrganizationId, "JIN",
                new Domain.Settings.BusinessDetails("D House of Super Steps", "Jinnah Road", "Jinnah Road, Quetta", InvoicePrefix: "JR-"), isDefault: false);
            var warehouse = new Warehouse(branch.Id, "Jinnah Road Shop", isDefault: true);
            db.Branches.Add(branch);
            db.Warehouses.Add(warehouse);
            await db.SaveChangesAsync();
            (otherBranch, otherWarehouse) = (branch.Id, warehouse.Id);
        }

        var transfers = host.Get<StockTransferService>();
        var targets = await host.Get<WarehouseService>().GetTransferTargetsAsync();
        Assert.Contains(targets, t => t.Id == otherWarehouse && t.BranchName == "Jinnah Road");
        var id = await transfers.CreateAsync(new TransferRequest(shop.Warehouse, otherWarehouse, [new TransferLineInput(shop.Variants["1056-BEI-37"], 3)]));
        await transfers.ApproveAsync(id);
        await transfers.DispatchAsync(id);
        await Assert.ThrowsAsync<AppValidationException>(() => transfers.ReceiveAsync(id, [])); // received by the other branch

        // This computer now works for the other branch.
        await using (var db = host.CreateDbContext())
        {
            var branchText = otherBranch.ToString().ToUpperInvariant();
            await db.Database.ExecuteSqlAsync($"UPDATE \"Terminals\" SET \"BranchId\" = {branchText}");
        }

        var incoming = Assert.Single(await transfers.GetListAsync(TransferListFilter.Incoming));
        Assert.True(incoming.IsBranchTransfer);
        Assert.Equal(TransferStage.Completed, await transfers.ReceiveAsync(id, []));
        Assert.Equal(3, (await BalanceAsync(shop, "1056-BEI-37", otherWarehouse)).QuantityOnHand);
        await using (var db = host.CreateDbContext())
        {
            var rows = await db.InventoryTransactions.Where(t => t.SourceDocumentId == id).ToListAsync();
            Assert.Contains(rows, r => r.Type == InventoryTransactionType.BranchTransferOut && r.State == StockState.Good && r.BranchId == mainBranch);
            Assert.Contains(rows, r => r.Type == InventoryTransactionType.BranchTransferIn && r.BranchId == otherBranch);
            var journals = await db.JournalEntries.Where(j => j.SourceDocumentId == id).ToListAsync();
            Assert.Equal(2, journals.Count);
            Assert.Contains(journals, j => j.BranchId == otherBranch);
        }

        await AssertReconciledAsync(host);
    }

    [Fact]
    public async Task A_stock_count_compares_counted_with_expected_and_posts_only_the_differences()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        await OpeningAsync(shop, "1056-BLK-36", 5);
        await OpeningAsync(shop, "1056-BLK-37", 2);
        await OpeningAsync(shop, "1056-BEI-38", 1);
        var counts = host.Get<StockCountService>();

        var id = await counts.StartAsync(new CountRequest(shop.Warehouse));
        await Assert.ThrowsAsync<AppValidationException>(() => counts.StartAsync(new CountRequest(shop.Warehouse))); // one open count per location
        var sheet = await counts.GetSheetAsync(id);
        Assert.Equal(3, sheet.Lines.Count); // only what is in stock
        Assert.Equal([5, 2, 1], sheet.Lines.Select(l => l.Expected).Order().Reverse());

        // Scanning adds the item when it is not on the sheet; typing counts saves them.
        var found = await counts.FindOrAddAsync(id, "1056-bei-36");
        Assert.True(found.Added);
        Assert.Equal(0, found.Line.Expected);
        Assert.False((await counts.FindOrAddAsync(id, "1056-BLK-36")).Added);
        await Assert.ThrowsAsync<AppValidationException>(() => counts.FindOrAddAsync(id, "NOPE"));
        await counts.SaveCountsAsync(id, [new CountEntry(shop.Variants["1056-BLK-36"], 4), new CountEntry(shop.Variants["1056-BEI-36"], 1)]);
        sheet = await counts.GetSheetAsync(id);
        Assert.Equal(2, sheet.Summary.Counted);
        Assert.Equal(2, sheet.Summary.Differences);
        var blk36 = sheet.Lines.Single(l => l.VariantId == shop.Variants["1056-BLK-36"]);
        Assert.Null(blk36.ValueChange); // not posted yet: estimated at today's average cost
        Assert.Equal(-2_500m, blk36.ValueOf(blk36.Counted));

        // A sale while counting does not get undone: the difference is against what was expected on the sheet.
        await host.Get<StockAdjustmentService>().SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Sample, [new AdjustmentLineInput(shop.Variants["1056-BLK-37"], 1)]));
        await counts.SubmitAsync(id, [new CountEntry(shop.Variants["1056-BLK-37"], 2), new CountEntry(shop.Variants["1056-BEI-38"], 1)]);
        await Assert.ThrowsAsync<AppValidationException>(() => counts.SaveCountsAsync(id, []));
        await counts.ReopenAsync(id);
        await counts.SaveCountsAsync(id, [new CountEntry(shop.Variants["1056-BLK-37"], 1)]);
        var number = await counts.ApproveAsync(id, []);
        Assert.Equal("CNT-000001", number);

        Assert.Equal(4, (await BalanceAsync(shop, "1056-BLK-36")).QuantityOnHand);
        Assert.Equal(0, (await BalanceAsync(shop, "1056-BLK-37")).QuantityOnHand); // 2 − 1 sample − 1 short in the count
        Assert.Equal(1, (await BalanceAsync(shop, "1056-BEI-36")).QuantityOnHand);
        var posted = await counts.GetSheetAsync(id);
        Assert.Equal("Posted", posted.Summary.Status);
        Assert.Equal(-2_500m - 2_500m + 2_500m, posted.ValueChange);
        Assert.NotNull(posted.JournalNumber);
        await Assert.ThrowsAsync<AppValidationException>(() => counts.ApproveAsync(id));
        await using (var db = host.CreateDbContext())
        {
            Assert.Equal(3, await db.InventoryTransactions.CountAsync(t => t.Type == InventoryTransactionType.CountCorrection));
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"StockCountLines\" SET \"CountedQuantity\" = 9"));
        }

        await AssertReconciledAsync(host);

        // Only people who may approve counts post them.
        var roles = host.Get<RoleManagementService>();
        var counter = await roles.CreateRoleAsync("Counter", "Counts stock");
        await roles.SetPermissionsAsync(counter, [Permissions.InventoryViewStock, Permissions.InventoryAdjustStock]);
        await host.CreateAndSignInAsync("counter", counter, StaffPassword);
        var next = await counts.StartAsync(new CountRequest(shop.Warehouse, CountScopeKind.Article, shop.Heel, IncludeItemsWithoutStock: true));
        var lines = (await counts.GetSheetAsync(next)).Lines;
        Assert.Equal(6, lines.Count);
        await Assert.ThrowsAsync<AppValidationException>(() => counts.SubmitAsync(next, [])); // every item must be counted (0 for none)
        await counts.SubmitAsync(next, [.. lines.Select(l => new CountEntry(l.VariantId, l.Expected))]);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => counts.ApproveAsync(next));
    }

    [Fact]
    public async Task Alerts_find_low_out_slow_dead_over_missing_sizes_and_suggest_reorders()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        await using (var db = host.CreateDbContext())
        {
            var product = await db.Products.SingleAsync(p => p.Id == shop.Heel);
            product.SetReorderLevel(2);
            product.SetMaximumStockLevel(20);
            await db.SaveChangesAsync();
        }

        await OpeningAsync(shop, "1056-BLK-36", 30);
        await OpeningAsync(shop, "1056-BLK-37", 2);
        await OpeningAsync(shop, "1056-BEI-36", 1);
        await host.Get<StockAdjustmentService>().SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Sample, [new AdjustmentLineInput(shop.Variants["1056-BEI-36"], 1)]));
        var alerts = host.Get<StockAlertService>();

        var now = await alerts.GetAlertsAsync();
        Assert.Contains(now.Items, a => a.Kind == StockAlertKind.LowStock && a.VariantId == shop.Variants["1056-BLK-37"]);
        Assert.Contains(now.Items, a => a.Kind == StockAlertKind.OutOfStock && a.VariantId == shop.Variants["1056-BEI-36"]);
        Assert.Contains(now.Items, a => a.Kind == StockAlertKind.Overstock && a.VariantId == shop.Variants["1056-BLK-36"] && a.Quantity == 30 && a.Limit == 20);
        var broken = now.Items.Single(a => a.Kind == StockAlertKind.MissingSizes && a.Item == "Black");
        Assert.Contains("38", broken.Message, StringComparison.Ordinal);
        var reorder = now.Items.Single(a => a.Kind == StockAlertKind.Reorder && a.VariantId == shop.Variants["1056-BEI-36"]);
        Assert.Equal(20, reorder.Suggested); // up to the maximum stock level
        Assert.DoesNotContain(now.Items, a => a.Kind is StockAlertKind.SlowMoving or StockAlertKind.DeadStock);

        host.Clock.Advance(TimeSpan.FromDays(50));
        Assert.Contains((await alerts.GetAlertsAsync()).Items, a => a.Kind == StockAlertKind.SlowMoving && a.VariantId == shop.Variants["1056-BLK-36"]);
        host.Clock.Advance(TimeSpan.FromDays(50));
        var later = await alerts.GetAlertsAsync();
        var dead = later.Items.Single(a => a.Kind == StockAlertKind.DeadStock && a.VariantId == shop.Variants["1056-BLK-36"]);
        Assert.Equal(100, dead.DaysWithoutSale);
        Assert.Equal(75_000m, dead.Value);

        var deadReport = await host.Get<StockReportService>().RunAsync(new StockReportQuery(StockReportKind.DeadStock));
        Assert.Equal(2, deadReport.Rows.Count);
        var reorderReport = await host.Get<StockReportService>().RunAsync(new StockReportQuery(StockReportKind.Reorder));
        Assert.Contains(reorderReport.Rows, r => (string?)r[0] == "1056" && (int?)r[6] == 20);
    }

    [Fact]
    public async Task Reports_add_up_and_can_be_saved_to_excel()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var godown = (await host.Get<WarehouseService>().CreateAsync("Godown")).Id;
        await OpeningAsync(shop, "1056-BLK-36", 5);
        await OpeningAsync(shop, "1056-BEI-37", 3, godown);
        await host.Get<StockAdjustmentService>().SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Damaged, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)]));
        var reports = host.Get<StockReportService>();

        var article = await reports.RunAsync(new StockReportQuery(StockReportKind.ArticleStock));
        var row = Assert.Single(article.Rows);
        Assert.Equal("1056", row[0]);
        Assert.Equal([7, 0, 1, 0, 8], row[4..9].Cast<int>());
        Assert.Equal(20_000m, row[11]);

        var sizes = await reports.RunAsync(new StockReportQuery(StockReportKind.SizeStock));
        Assert.Equal(["36", "37"], sizes.Rows.Select(r => (string?)r[0]));
        var colours = await reports.RunAsync(new StockReportQuery(StockReportKind.ColourStock, godown));
        Assert.Equal("Beige", Assert.Single(colours.Rows)[0]);
        var locations = await reports.RunAsync(new StockReportQuery(StockReportKind.WarehouseStock));
        Assert.Equal(2, locations.Rows.Count);
        Assert.Equal(8, locations.Totals![6]);
        var valuation = await reports.RunAsync(new StockReportQuery(StockReportKind.Valuation));
        Assert.Equal(20_000m, valuation.Totals![7]);
        var damaged = await reports.RunAsync(new StockReportQuery(StockReportKind.DamagedStock));
        Assert.Equal(2_500m, Assert.Single(damaged.Rows)[5]);
        var ageing = await reports.RunAsync(new StockReportQuery(StockReportKind.Ageing));
        Assert.All(ageing.Rows, r => Assert.Equal("0–30 days", r[6]));
        var movements = await reports.RunAsync(new StockReportQuery(StockReportKind.Movements, Search: "1056"));
        Assert.Equal(4, movements.Rows.Count);
        var reconciliation = await reports.RunAsync(new StockReportQuery(StockReportKind.Reconciliation));
        Assert.Contains("Everything agrees", reconciliation.Note, StringComparison.Ordinal);

        using var stream = new MemoryStream();
        await reports.ExportAsync(new StockReportQuery(StockReportKind.ArticleStock), stream);
        stream.Position = 0;
        using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
        var sheet = workbook.Worksheet(1);
        Assert.Equal("Article-wise stock", sheet.Cell(1, 1).GetString());
        Assert.Equal("Article", sheet.Cell(4, 1).GetString());
        Assert.Equal("1056", sheet.Cell(5, 1).GetString());
        Assert.Equal(20_000m, sheet.Cell(5, 12).GetValue<decimal>());
    }

    [Fact]
    public async Task Concurrent_postings_never_lose_stock_or_take_more_than_is_there()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        await OpeningAsync(shop, "1056-BLK-38", 10);
        var adjustments = host.Get<StockAdjustmentService>();

        // Twenty people each try to take one pair out of ten at the same moment: exactly ten succeed.
        var attempts = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            try
            {
                await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Sample, [new AdjustmentLineInput(shop.Variants["1056-BLK-38"], 1)]));
                return true;
            }
            catch (AppValidationException)
            {
                return false;
            }
        })).ToList();
        var results = await Task.WhenAll(attempts);
        Assert.Equal(10, results.Count(r => r));
        var balance = await BalanceAsync(shop, "1056-BLK-38");
        Assert.Equal((0, 0m), (balance.QuantityOnHand, balance.StockValue));

        // Adds and removes at the same time keep the ledger and the balance equal.
        var mixed = Enumerable.Range(0, 16).Select(i => Task.Run(async () =>
        {
            try
            {
                await adjustments.SubmitAsync(new AdjustmentRequest(shop.Warehouse, i % 2 == 0 ? AdjustmentReason.Found : AdjustmentReason.Lost,
                    [new AdjustmentLineInput(shop.Variants["1056-BLK-38"], 1)]));
            }
            catch (AppValidationException)
            {
                // Nothing left to take out at that moment.
            }
        }));
        await Task.WhenAll(mixed);
        await using (var db = host.CreateDbContext())
        {
            var numbers = await db.StockAdjustments.Where(a => a.Number != null).Select(a => a.Number).ToListAsync();
            Assert.Equal(numbers.Count, numbers.Distinct().Count());
            var ledger = await db.InventoryTransactions.Where(t => t.ProductVariantId == shop.Variants["1056-BLK-38"]).ToListAsync();
            balance = await BalanceAsync(shop, "1056-BLK-38");
            Assert.Equal(balance.QuantityOnHand, ledger.Sum(t => t.QuantityChange));
            Assert.Equal(balance.StockValue, ledger.Sum(t => t.ValueChange));
            Assert.True(balance.QuantityOnHand >= 0);
        }

        await AssertReconciledAsync(host);
    }

    [Fact]
    public async Task A_balance_changed_by_another_computer_is_detected_not_overwritten()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        await OpeningAsync(shop, "1056-BLK-36", 4);
        var user = host.Session.CurrentUser!.UserId;
        var now = host.Clock.Now.UtcDateTime;

        await using var first = host.CreateDbContext();
        await using var second = host.CreateDbContext();
        var a = await first.InventoryBalances.SingleAsync(b => b.ProductVariantId == shop.Variants["1056-BLK-36"]);
        var b = await second.InventoryBalances.SingleAsync(x => x.ProductVariantId == shop.Variants["1056-BLK-36"]);
        a.Issue(StockState.Good, 1, now);
        await first.SaveChangesAsync();
        b.Issue(StockState.Good, 1, now);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        Assert.NotEqual(Guid.Empty, user);
    }

    [Fact]
    public async Task Stock_locations_can_be_added_renamed_made_main_and_switched_off_only_when_empty()
    {
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        var locations = host.Get<WarehouseService>();
        var godown = await locations.CreateAsync("Godown");
        await Assert.ThrowsAsync<AppValidationException>(() => locations.CreateAsync("godown"));
        await locations.RenameAsync(godown.Id, "Back Store");
        await OpeningAsync(shop, "1056-BLK-36", 1, godown.Id);
        await Assert.ThrowsAsync<AppValidationException>(() => locations.SetActiveAsync(godown.Id, false));
        await Assert.ThrowsAsync<AppValidationException>(() => locations.SetActiveAsync(shop.Warehouse, false));

        await locations.SetDefaultAsync(godown.Id);
        var all = await locations.GetAllAsync();
        Assert.Equal("Back Store", all.Single(w => w.IsDefault).Name);
        Assert.Equal(1, all.Single(w => w.Id == godown.Id).Pieces);
        await locations.SetActiveAsync(shop.Warehouse, false);
        Assert.DoesNotContain(await locations.GetAllAsync(), w => w.Id == shop.Warehouse);
        await Assert.ThrowsAsync<AppValidationException>(() =>
            host.Get<StockAdjustmentService>().SubmitAsync(new AdjustmentRequest(shop.Warehouse, AdjustmentReason.Found, [new AdjustmentLineInput(shop.Variants["1056-BLK-36"], 1)])));
        await using var db = host.CreateDbContext();
        Assert.Equal(4, await db.AuditLogs.CountAsync(l => l.Action == Domain.Auditing.AuditActions.WarehouseCreated || l.Action == Domain.Auditing.AuditActions.WarehouseUpdated));
    }

    [Fact]
    public async Task A_database_with_stock_from_the_previous_version_upgrades_and_still_reconciles()
    {
        PostgreSqlTestDatabase.SkipSqliteOnly();
        await using var host = await TestHost.CreateAsync();
        var shop = await ShopAsync(host);
        await OpeningAsync(shop, "1056-BLK-36", 5);
        await OpeningAsync(shop, "1056-BEI-38", 3);

        // Back to the schema of the previous version (Prompt 06), with its ledger rows, then upgraded again as a shop's
        // database would be: the new ledger columns must be filled in before SQLite rebuilds the tables.
        await using (var db = host.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261214022743_ArticleProductsTriggers");

            // The previous version made no accounts entries for opening stock: take them out again (the delete triggers
            // are put back exactly as they were).
            await db.Database.OpenConnectionAsync();
            var triggers = new List<string>();
            foreach (var name in new[] { "TR_JournalEntries_Locked_NoDelete", "TR_JournalEntryLines_ParentLocked_NoDelete" })
            {
                await using var read = db.Database.GetDbConnection().CreateCommand();
                read.CommandText = $"SELECT sql FROM sqlite_master WHERE type = 'trigger' AND name = '{name}';";
                if (await read.ExecuteScalarAsync() is string sql)
                {
                    triggers.Add(sql); // going back rebuilds the journal, which SQLite does without its triggers
                }
            }

            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS "TR_JournalEntries_Locked_NoDelete";
                DROP TRIGGER IF EXISTS "TR_JournalEntryLines_ParentLocked_NoDelete";
                DELETE FROM "JournalEntryLines" WHERE "JournalEntryId" IN (SELECT "Id" FROM "JournalEntries" WHERE "SourceDocumentType" = 'StockAdjustment');
                DELETE FROM "JournalEntries" WHERE "SourceDocumentType" = 'StockAdjustment';
                """);
            foreach (var sql in triggers)
            {
                await db.Database.ExecuteSqlRawAsync(sql);
            }
        }

        await host.Get<Application.Abstractions.IDatabaseInitializer>().InitializeAsync();
        await host.Get<Application.Abstractions.IDatabaseInitializer>().InitializeAsync(); // a second start adds nothing

        await using var upgraded = host.CreateDbContext();
        Assert.Empty(await upgraded.Database.GetPendingMigrationsAsync());
        var branch = (await upgraded.Warehouses.SingleAsync(w => w.Id == shop.Warehouse)).BranchId;
        var ledger = await upgraded.InventoryTransactions.ToListAsync();
        Assert.Equal(2, ledger.Count);
        Assert.All(ledger, t =>
        {
            Assert.Equal(branch, t.BranchId);
            Assert.Equal(shop.Heel, t.ProductId);
            Assert.NotNull(t.Colour);
            Assert.Equal(StockState.Good, t.State);
            Assert.Equal(Money.Round(t.QuantityChange * t.UnitCost), t.ValueChange);
        });
        Assert.Equal(12_500m, (await upgraded.InventoryBalances.SingleAsync(b => b.ProductVariantId == shop.Variants["1056-BLK-36"])).StockValue);
        Assert.True((await host.Get<StockReportService>().ReconcileAsync()).IsBalanced); // the opening stock got its accounts entries
        Assert.Equal(2, await upgraded.JournalEntries.CountAsync(j => j.SourceDocumentType == DocumentType.StockAdjustment));
        Assert.Equal(2, await upgraded.AuditLogs.CountAsync(a => a.Action == AuditActions.OpeningStockAccountsPosted));

        // The ledger is protected again and nothing points nowhere.
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => upgraded.Database.ExecuteSqlRawAsync("UPDATE \"InventoryTransactions\" SET \"QuantityChange\" = 1;"));
        await upgraded.Database.OpenConnectionAsync();
        await using var command = upgraded.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pragma_foreign_key_check;";
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);

        // Stock can be posted on the upgraded database.
        await OpeningAsync(shop, "1056-BLK-36", 1);
    }
}

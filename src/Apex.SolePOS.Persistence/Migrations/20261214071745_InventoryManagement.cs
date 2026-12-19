using Apex.SolePOS.Persistence.Integrity;
﻿using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InventoryManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite rebuilds StockAdjustments, StockTransfers, StockCounts and their line tables at the end of this
            // migration; the rename that finishes a rebuild fails on a trigger that mentions a table being rebuilt, so
            // the line triggers are dropped first. The append-only and locked-row triggers are dropped too, so that the
            // new columns of existing rows can be filled in (below, before the rebuild checks their foreign keys).
            // InventoryManagementTriggers creates all the triggers again.
            migrationBuilder.DropTrigger("InventoryTransactions", IntegrityRules.NoUpdate("InventoryTransactions"));
            migrationBuilder.DropTrigger("InventoryTransactions", IntegrityRules.NoDelete("InventoryTransactions"));
            foreach (var document in new[] { "StockAdjustments", "StockTransfers", "StockCounts" })
            {
                migrationBuilder.DropTrigger(document, IntegrityRules.LockedNoUpdate(document));
                migrationBuilder.DropTrigger(document, IntegrityRules.LockedNoDelete(document));
            }

            foreach (var lines in new[] { "StockAdjustmentLines", "StockTransferLines", "StockCountLines" })
            {
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoInsert(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoUpdate(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoDelete(lines));
            }

            migrationBuilder.DropIndex(
                name: "IX_SupplierPayments_Number",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_Number",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_StockCounts_Number",
                table: "StockCounts");

            migrationBuilder.DropIndex(
                name: "IX_StockCounts_WarehouseId",
                table: "StockCounts");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_Number",
                table: "StockAdjustments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockAdjustments_Reason",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_Sales_Number",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_Number",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseReturns_Number",
                table: "PurchaseReturns");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_Number",
                table: "PurchaseOrders");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseInvoices_Number",
                table: "PurchaseInvoices");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_Number",
                table: "JournalEntries");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_SourceLine",
                table: "InventoryTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryTransactions_Type",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceipts_Number",
                table: "GoodsReceipts");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_Number",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Exchanges_Number",
                table: "Exchanges");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_Number",
                table: "CustomerPayments");

            migrationBuilder.RenameColumn(
                name: "Notes",
                table: "InventoryTransactions",
                newName: "Reason");

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAtUtc",
                table: "StockTransfers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "StockTransfers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DispatchedAtUtc",
                table: "StockTransfers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DispatchedByUserId",
                table: "StockTransfers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReceivedAtUtc",
                table: "StockTransfers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReceivedByUserId",
                table: "StockTransfers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Stage",
                table: "StockTransfers",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "Draft");

            migrationBuilder.AddColumn<Guid>(
                name: "ToBranchId",
                table: "StockTransfers",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<long>(
                name: "DispatchedAtCost",
                table: "StockTransferLines",
                type: "INTEGER",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "DispatchedValue",
                table: "StockTransferLines",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "ReceivedQuantity",
                table: "StockTransferLines",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ReceivedValue",
                table: "StockTransferLines",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "StockCounts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Scope",
                table: "StockCounts",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "All items");

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAtUtc",
                table: "StockCounts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SubmittedByUserId",
                table: "StockCounts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitCost",
                table: "StockCountLines",
                type: "INTEGER",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "ValueChange",
                table: "StockCountLines",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovalRequestedAtUtc",
                table: "StockAdjustments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RejectedByUserId",
                table: "StockAdjustments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                table: "StockAdjustments",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RequestedByUserId",
                table: "StockAdjustments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaximumStockLevel",
                table: "Products",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Unit",
                table: "Products",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "Pair");

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "InventoryTransactions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                table: "InventoryTransactions",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "Colour",
                table: "InventoryTransactions",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FromWarehouseId",
                table: "InventoryTransactions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProductId",
                table: "InventoryTransactions",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "Size",
                table: "InventoryTransactions",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "State",
                table: "InventoryTransactions",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "Good");

            migrationBuilder.AddColumn<Guid>(
                name: "ToWarehouseId",
                table: "InventoryTransactions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ValueChange",
                table: "InventoryTransactions",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastReceivedAtUtc",
                table: "InventoryBalances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QuantityDamaged",
                table: "InventoryBalances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "QuantityInTransit",
                table: "InventoryBalances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "StockValue",
                table: "InventoryBalances",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_BranchId_Number",
                table: "SupplierPayments",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_Number",
                table: "SupplierPayments",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_ApprovedByUserId",
                table: "StockTransfers",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_BranchId_Number",
                table: "StockTransfers",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_DispatchedByUserId",
                table: "StockTransfers",
                column: "DispatchedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_Number",
                table: "StockTransfers",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_ReceivedByUserId",
                table: "StockTransfers",
                column: "ReceivedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_Stage",
                table: "StockTransfers",
                column: "Stage");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_ToBranchId_Stage",
                table: "StockTransfers",
                columns: new[] { "ToBranchId", "Stage" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockTransfers_Stage",
                table: "StockTransfers",
                sql: "\"Stage\" IN ('Draft', 'Approved', 'Dispatched', 'Received', 'Completed', 'Cancelled')");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransferLines_StockTransferId_ProductVariantId",
                table: "StockTransferLines",
                columns: new[] { "StockTransferId", "ProductVariantId" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockTransferLines_DispatchedAtCost_NotNegative",
                table: "StockTransferLines",
                sql: "\"DispatchedAtCost\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockTransferLines_DispatchedValue_NotNegative",
                table: "StockTransferLines",
                sql: "\"DispatchedValue\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockTransferLines_ReceivedQuantity",
                table: "StockTransferLines",
                sql: "\"ReceivedQuantity\" IS NULL OR (\"ReceivedQuantity\" >= 0 AND \"ReceivedQuantity\" <= \"Quantity\")");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockTransferLines_ReceivedValue_NotNegative",
                table: "StockTransferLines",
                sql: "\"ReceivedValue\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_StockCounts_ApprovedByUserId",
                table: "StockCounts",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockCounts_BranchId_Number",
                table: "StockCounts",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockCounts_Number",
                table: "StockCounts",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_StockCounts_SubmittedByUserId",
                table: "StockCounts",
                column: "SubmittedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockCounts_WarehouseId_Status",
                table: "StockCounts",
                columns: new[] { "WarehouseId", "Status" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockCountLines_UnitCost_NotNegative",
                table: "StockCountLines",
                sql: "\"UnitCost\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_ApprovalRequestedAtUtc",
                table: "StockAdjustments",
                column: "ApprovalRequestedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_BranchId_Number",
                table: "StockAdjustments",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_Number",
                table: "StockAdjustments",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_RejectedByUserId",
                table: "StockAdjustments",
                column: "RejectedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_RequestedByUserId",
                table: "StockAdjustments",
                column: "RequestedByUserId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockAdjustments_Reason",
                table: "StockAdjustments",
                sql: "\"Reason\" IN ('Damaged', 'Lost', 'Found', 'Correction', 'OpeningStock', 'Sample', 'DamagedWriteOff', 'Repaired', 'Other')");

            migrationBuilder.CreateIndex(
                name: "IX_Sales_BranchId_Number",
                table: "Sales",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sales_Number",
                table: "Sales",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_BranchId_Number",
                table: "SaleReturns",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_Number",
                table: "SaleReturns",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseReturns_BranchId_Number",
                table: "PurchaseReturns",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseReturns_Number",
                table: "PurchaseReturns",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_BranchId_Number",
                table: "PurchaseOrders",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_Number",
                table: "PurchaseOrders",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_BranchId_Number",
                table: "PurchaseInvoices",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_Number",
                table: "PurchaseInvoices",
                column: "Number");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_MaximumStockLevel",
                table: "Products",
                sql: "\"MaximumStockLevel\" IS NULL OR \"MaximumStockLevel\" >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_Unit",
                table: "Products",
                sql: "\"Unit\" IN ('Pair', 'Piece')");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_BranchId_Number",
                table: "JournalEntries",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_Number",
                table: "JournalEntries",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_ApprovedByUserId",
                table: "InventoryTransactions",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_BranchId",
                table: "InventoryTransactions",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_FromWarehouseId",
                table: "InventoryTransactions",
                column: "FromWarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_ProductId_OccurredAtUtc",
                table: "InventoryTransactions",
                columns: new[] { "ProductId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_SourceLine",
                table: "InventoryTransactions",
                columns: new[] { "SourceDocumentType", "SourceLineId", "WarehouseId", "Type", "State" },
                unique: true,
                filter: "\"SourceLineId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_ToWarehouseId",
                table: "InventoryTransactions",
                column: "ToWarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_Type_OccurredAtUtc",
                table: "InventoryTransactions",
                columns: new[] { "Type", "OccurredAtUtc" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryTransactions_State",
                table: "InventoryTransactions",
                sql: "\"State\" IN ('Good', 'Damaged', 'InTransit')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryTransactions_Type",
                table: "InventoryTransactions",
                sql: "\"Type\" IN ('Opening', 'GoodsReceipt', 'Sale', 'SaleReturn', 'PurchaseReturn', 'AdjustmentIn', 'AdjustmentOut', 'TransferOut', 'TransferIn', 'CountCorrection', 'Damaged', 'DamagedWriteOff', 'DamagedRepaired', 'Missing', 'BranchTransferOut', 'BranchTransferIn')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryBalances_QuantityDamaged",
                table: "InventoryBalances",
                sql: "\"QuantityDamaged\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryBalances_QuantityInTransit",
                table: "InventoryBalances",
                sql: "\"QuantityInTransit\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_BranchId_Number",
                table: "GoodsReceipts",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_Number",
                table: "GoodsReceipts",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_BranchId_Number",
                table: "Expenses",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_Number",
                table: "Expenses",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_Exchanges_BranchId_Number",
                table: "Exchanges",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Exchanges_Number",
                table: "Exchanges",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_BranchId_Number",
                table: "CustomerPayments",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_Number",
                table: "CustomerPayments",
                column: "Number");

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryTransactions_Branches_BranchId",
                table: "InventoryTransactions",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryTransactions_Products_ProductId",
                table: "InventoryTransactions",
                column: "ProductId",
                principalTable: "Products",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryTransactions_Users_ApprovedByUserId",
                table: "InventoryTransactions",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryTransactions_Warehouses_FromWarehouseId",
                table: "InventoryTransactions",
                column: "FromWarehouseId",
                principalTable: "Warehouses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryTransactions_Warehouses_ToWarehouseId",
                table: "InventoryTransactions",
                column: "ToWarehouseId",
                principalTable: "Warehouses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockAdjustments_Users_RejectedByUserId",
                table: "StockAdjustments",
                column: "RejectedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockAdjustments_Users_RequestedByUserId",
                table: "StockAdjustments",
                column: "RequestedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockCounts_Users_ApprovedByUserId",
                table: "StockCounts",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockCounts_Users_SubmittedByUserId",
                table: "StockCounts",
                column: "SubmittedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockTransfers_Branches_ToBranchId",
                table: "StockTransfers",
                column: "ToBranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockTransfers_Users_ApprovedByUserId",
                table: "StockTransfers",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockTransfers_Users_DispatchedByUserId",
                table: "StockTransfers",
                column: "DispatchedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockTransfers_Users_ReceivedByUserId",
                table: "StockTransfers",
                column: "ReceivedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Existing rows: the new columns are filled in here, before SQLite rebuilds the tables (the rebuild copies
            // the rows into tables whose new branch and article columns are checked foreign keys). Money is stored in
            // minor units: unit costs in ten-thousandths, values in paisa (rounded half away from zero).
            migrationBuilder.Sql("""
                UPDATE "InventoryTransactions" SET
                    "BranchId" = (SELECT w."BranchId" FROM "Warehouses" w WHERE w."Id" = "InventoryTransactions"."WarehouseId"),
                    "ProductId" = (SELECT v."ProductId" FROM "ProductVariants" v WHERE v."Id" = "InventoryTransactions"."ProductVariantId"),
                    "Colour" = (SELECT substr(c."Name", 1, 100) FROM "ProductVariants" v JOIN "Colours" c ON c."Id" = v."ColourId"
                        WHERE v."Id" = "InventoryTransactions"."ProductVariantId"),
                    "Size" = (SELECT substr(z."Label", 1, 20) FROM "ProductVariants" v JOIN "Sizes" z ON z."Id" = v."SizeId"
                        WHERE v."Id" = "InventoryTransactions"."ProductVariantId"),
                    "ValueChange" = CASE WHEN "QuantityChange" * "UnitCost" >= 0 THEN ("QuantityChange" * "UnitCost" + 50) / 100
                        ELSE ("QuantityChange" * "UnitCost" - 50) / 100 END
                WHERE "BranchId" = '00000000-0000-0000-0000-000000000000';
                """);
            migrationBuilder.Sql("""
                UPDATE "InventoryBalances" SET
                    "StockValue" = COALESCE((SELECT SUM(t."ValueChange") FROM "InventoryTransactions" t
                        WHERE t."WarehouseId" = "InventoryBalances"."WarehouseId" AND t."ProductVariantId" = "InventoryBalances"."ProductVariantId"
                        AND t."State" <> 'InTransit'), 0),
                    "LastReceivedAtUtc" = (SELECT MAX(t."OccurredAtUtc") FROM "InventoryTransactions" t
                        WHERE t."WarehouseId" = "InventoryBalances"."WarehouseId" AND t."ProductVariantId" = "InventoryBalances"."ProductVariantId"
                        AND t."QuantityChange" > 0);
                """);
            migrationBuilder.Sql("""
                UPDATE "StockTransfers" SET
                    "ToBranchId" = "BranchId",
                    "Stage" = CASE "Status" WHEN 'Posted' THEN 'Completed' WHEN 'Cancelled' THEN 'Cancelled' ELSE 'Draft' END
                WHERE "ToBranchId" = '00000000-0000-0000-0000-000000000000';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InventoryTransactions_Branches_BranchId",
                table: "InventoryTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_InventoryTransactions_Products_ProductId",
                table: "InventoryTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_InventoryTransactions_Users_ApprovedByUserId",
                table: "InventoryTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_InventoryTransactions_Warehouses_FromWarehouseId",
                table: "InventoryTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_InventoryTransactions_Warehouses_ToWarehouseId",
                table: "InventoryTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_StockAdjustments_Users_RejectedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropForeignKey(
                name: "FK_StockAdjustments_Users_RequestedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropForeignKey(
                name: "FK_StockCounts_Users_ApprovedByUserId",
                table: "StockCounts");

            migrationBuilder.DropForeignKey(
                name: "FK_StockCounts_Users_SubmittedByUserId",
                table: "StockCounts");

            migrationBuilder.DropForeignKey(
                name: "FK_StockTransfers_Branches_ToBranchId",
                table: "StockTransfers");

            migrationBuilder.DropForeignKey(
                name: "FK_StockTransfers_Users_ApprovedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropForeignKey(
                name: "FK_StockTransfers_Users_DispatchedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropForeignKey(
                name: "FK_StockTransfers_Users_ReceivedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_SupplierPayments_BranchId_Number",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_SupplierPayments_Number",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_ApprovedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_BranchId_Number",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_DispatchedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_Number",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_ReceivedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_Stage",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_ToBranchId_Stage",
                table: "StockTransfers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockTransfers_Stage",
                table: "StockTransfers");

            migrationBuilder.DropIndex(
                name: "IX_StockTransferLines_StockTransferId_ProductVariantId",
                table: "StockTransferLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockTransferLines_DispatchedAtCost_NotNegative",
                table: "StockTransferLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockTransferLines_DispatchedValue_NotNegative",
                table: "StockTransferLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockTransferLines_ReceivedQuantity",
                table: "StockTransferLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockTransferLines_ReceivedValue_NotNegative",
                table: "StockTransferLines");

            migrationBuilder.DropIndex(
                name: "IX_StockCounts_ApprovedByUserId",
                table: "StockCounts");

            migrationBuilder.DropIndex(
                name: "IX_StockCounts_BranchId_Number",
                table: "StockCounts");

            migrationBuilder.DropIndex(
                name: "IX_StockCounts_Number",
                table: "StockCounts");

            migrationBuilder.DropIndex(
                name: "IX_StockCounts_SubmittedByUserId",
                table: "StockCounts");

            migrationBuilder.DropIndex(
                name: "IX_StockCounts_WarehouseId_Status",
                table: "StockCounts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockCountLines_UnitCost_NotNegative",
                table: "StockCountLines");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_ApprovalRequestedAtUtc",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_BranchId_Number",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_Number",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_RejectedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_RequestedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockAdjustments_Reason",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_Sales_BranchId_Number",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_Sales_Number",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_BranchId_Number",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_Number",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseReturns_BranchId_Number",
                table: "PurchaseReturns");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseReturns_Number",
                table: "PurchaseReturns");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_BranchId_Number",
                table: "PurchaseOrders");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_Number",
                table: "PurchaseOrders");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseInvoices_BranchId_Number",
                table: "PurchaseInvoices");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseInvoices_Number",
                table: "PurchaseInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_MaximumStockLevel",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_Unit",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_BranchId_Number",
                table: "JournalEntries");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_Number",
                table: "JournalEntries");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_ApprovedByUserId",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_BranchId",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_FromWarehouseId",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_ProductId_OccurredAtUtc",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_SourceLine",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_ToWarehouseId",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_Type_OccurredAtUtc",
                table: "InventoryTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryTransactions_State",
                table: "InventoryTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryTransactions_Type",
                table: "InventoryTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryBalances_QuantityDamaged",
                table: "InventoryBalances");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryBalances_QuantityInTransit",
                table: "InventoryBalances");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceipts_BranchId_Number",
                table: "GoodsReceipts");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceipts_Number",
                table: "GoodsReceipts");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_BranchId_Number",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_Number",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Exchanges_BranchId_Number",
                table: "Exchanges");

            migrationBuilder.DropIndex(
                name: "IX_Exchanges_Number",
                table: "Exchanges");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_BranchId_Number",
                table: "CustomerPayments");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_Number",
                table: "CustomerPayments");

            migrationBuilder.DropColumn(
                name: "ApprovedAtUtc",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "DispatchedAtUtc",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "DispatchedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "ReceivedAtUtc",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "ReceivedByUserId",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "Stage",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "ToBranchId",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "DispatchedAtCost",
                table: "StockTransferLines");

            migrationBuilder.DropColumn(
                name: "DispatchedValue",
                table: "StockTransferLines");

            migrationBuilder.DropColumn(
                name: "ReceivedQuantity",
                table: "StockTransferLines");

            migrationBuilder.DropColumn(
                name: "ReceivedValue",
                table: "StockTransferLines");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "StockCounts");

            migrationBuilder.DropColumn(
                name: "Scope",
                table: "StockCounts");

            migrationBuilder.DropColumn(
                name: "SubmittedAtUtc",
                table: "StockCounts");

            migrationBuilder.DropColumn(
                name: "SubmittedByUserId",
                table: "StockCounts");

            migrationBuilder.DropColumn(
                name: "UnitCost",
                table: "StockCountLines");

            migrationBuilder.DropColumn(
                name: "ValueChange",
                table: "StockCountLines");

            migrationBuilder.DropColumn(
                name: "ApprovalRequestedAtUtc",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "RejectedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "RequestedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "MaximumStockLevel",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "Unit",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "Colour",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "FromWarehouseId",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "ProductId",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "Size",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "State",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "ToWarehouseId",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "ValueChange",
                table: "InventoryTransactions");

            migrationBuilder.DropColumn(
                name: "LastReceivedAtUtc",
                table: "InventoryBalances");

            migrationBuilder.DropColumn(
                name: "QuantityDamaged",
                table: "InventoryBalances");

            migrationBuilder.DropColumn(
                name: "QuantityInTransit",
                table: "InventoryBalances");

            migrationBuilder.DropColumn(
                name: "StockValue",
                table: "InventoryBalances");

            migrationBuilder.RenameColumn(
                name: "Reason",
                table: "InventoryTransactions",
                newName: "Notes");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_Number",
                table: "SupplierPayments",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_Number",
                table: "StockTransfers",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockCounts_Number",
                table: "StockCounts",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockCounts_WarehouseId",
                table: "StockCounts",
                column: "WarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_Number",
                table: "StockAdjustments",
                column: "Number",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockAdjustments_Reason",
                table: "StockAdjustments",
                sql: "\"Reason\" IN ('Damaged', 'Lost', 'Found', 'Correction', 'OpeningStock', 'Sample', 'Other')");

            migrationBuilder.CreateIndex(
                name: "IX_Sales_Number",
                table: "Sales",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_Number",
                table: "SaleReturns",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseReturns_Number",
                table: "PurchaseReturns",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_Number",
                table: "PurchaseOrders",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_Number",
                table: "PurchaseInvoices",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_Number",
                table: "JournalEntries",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_SourceLine",
                table: "InventoryTransactions",
                columns: new[] { "SourceDocumentType", "SourceLineId", "WarehouseId", "Type" },
                unique: true,
                filter: "\"SourceLineId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryTransactions_Type",
                table: "InventoryTransactions",
                sql: "\"Type\" IN ('Opening', 'GoodsReceipt', 'Sale', 'SaleReturn', 'PurchaseReturn', 'AdjustmentIn', 'AdjustmentOut', 'TransferOut', 'TransferIn', 'CountCorrection')");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_Number",
                table: "GoodsReceipts",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_Number",
                table: "Expenses",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Exchanges_Number",
                table: "Exchanges",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_Number",
                table: "CustomerPayments",
                column: "Number",
                unique: true);
        }
    }
}

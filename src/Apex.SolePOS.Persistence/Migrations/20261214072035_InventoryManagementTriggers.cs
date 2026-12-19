using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the stock ledger, the balances and the stock documents at the end of <c>InventoryManagement</c>,
    /// which dropped their triggers (that migration also filled in the new columns of existing rows before the
    /// rebuild). Every trigger is created again here.
    /// </summary>
    public partial class InventoryManagementTriggers : Migration
    {
        private static readonly string[] Documents = ["StockAdjustments", "StockTransfers", "StockCounts"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateAppendOnlyTriggers("InventoryTransactions");
            foreach (var document in Documents)
            {
                migrationBuilder.CreateLockedRowTriggers(document, "Status", IntegrityRules.LockedDocumentStatuses);
            }

            migrationBuilder.CreateLockedLineTriggers("StockAdjustmentLines", "StockAdjustmentId", "StockAdjustments", IntegrityRules.LockedDocumentStatuses);
            migrationBuilder.CreateLockedLineTriggers("StockTransferLines", "StockTransferId", "StockTransfers", IntegrityRules.LockedDocumentStatuses);
            migrationBuilder.CreateLockedLineTriggers("StockCountLines", "StockCountId", "StockCounts", IntegrityRules.LockedDocumentStatuses);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("InventoryTransactions", IntegrityRules.NoUpdate("InventoryTransactions"));
            migrationBuilder.DropTrigger("InventoryTransactions", IntegrityRules.NoDelete("InventoryTransactions"));
            foreach (var document in Documents)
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
        }
    }
}

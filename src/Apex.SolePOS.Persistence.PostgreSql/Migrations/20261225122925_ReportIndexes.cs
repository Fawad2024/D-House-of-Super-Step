using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class ReportIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_JournalEntryLines_AccountId",
                table: "JournalEntryLines");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_BusinessDate",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_ProductVariantId_WarehouseId_Occurred~",
                table: "InventoryTransactions");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntryLines_Balances",
                table: "JournalEntryLines",
                columns: new[] { "AccountId", "JournalEntryId", "Debit", "Credit" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_CostByDay",
                table: "InventoryTransactions",
                columns: new[] { "BusinessDate", "SourceDocumentType", "ProductId", "ValueChange" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_StockTotals",
                table: "InventoryTransactions",
                columns: new[] { "ProductVariantId", "WarehouseId", "State", "Type", "OccurredAtUtc", "QuantityChange", "ValueChange" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_JournalEntryLines_Balances",
                table: "JournalEntryLines");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_CostByDay",
                table: "InventoryTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransactions_StockTotals",
                table: "InventoryTransactions");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntryLines_AccountId",
                table: "JournalEntryLines",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_BusinessDate",
                table: "InventoryTransactions",
                column: "BusinessDate");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_ProductVariantId_WarehouseId_Occurred~",
                table: "InventoryTransactions",
                columns: new[] { "ProductVariantId", "WarehouseId", "OccurredAtUtc" });
        }
    }
}

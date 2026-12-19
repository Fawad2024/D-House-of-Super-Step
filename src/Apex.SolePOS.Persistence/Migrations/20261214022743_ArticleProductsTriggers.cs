using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilds StockAdjustments at the end of <c>ArticleProducts</c> (new foreign keys for the approver), which
    /// drops the table's own triggers; the line triggers were dropped before the rebuild. All are created again here.
    /// </summary>
    public partial class ArticleProductsTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateLockedRowTriggers("StockAdjustments", "Status", IntegrityRules.LockedDocumentStatuses);
            migrationBuilder.CreateLockedLineTriggers("StockAdjustmentLines", "StockAdjustmentId", "StockAdjustments", IntegrityRules.LockedDocumentStatuses);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("StockAdjustments", IntegrityRules.LockedNoUpdate("StockAdjustments"));
            migrationBuilder.DropTrigger("StockAdjustments", IntegrityRules.LockedNoDelete("StockAdjustments"));
            migrationBuilder.DropTrigger("StockAdjustmentLines", IntegrityRules.ParentLockedNoInsert("StockAdjustmentLines"));
            migrationBuilder.DropTrigger("StockAdjustmentLines", IntegrityRules.ParentLockedNoUpdate("StockAdjustmentLines"));
            migrationBuilder.DropTrigger("StockAdjustmentLines", IntegrityRules.ParentLockedNoDelete("StockAdjustmentLines"));
        }
    }
}

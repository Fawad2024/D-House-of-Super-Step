using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the sales at the end of <c>Promotions</c>, which dropped their triggers; they are created again here,
    /// together with those of the offers used on a sale.
    /// </summary>
    public partial class PromotionsTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("Sales", IntegrityRules.LockedNoUpdate("Sales"));
            migrationBuilder.DropTrigger("Sales", IntegrityRules.LockedNoDelete("Sales"));
            migrationBuilder.CreateLockedRowTriggers("Sales", "Status", IntegrityRules.LockedDocumentStatuses);
            foreach (var lines in LineTables)
            {
                migrationBuilder.CreateLockedLineTriggers(lines, "SaleId", "Sales", IntegrityRules.LockedDocumentStatuses);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var lines in LineTables)
            {
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoInsert(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoUpdate(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoDelete(lines));
            }
        }

        private static readonly string[] LineTables = [.. Promotions.SaleLineTables, "SalePromotions"];
    }
}

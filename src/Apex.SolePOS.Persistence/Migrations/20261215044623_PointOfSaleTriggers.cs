using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the sales and their lines at the end of <c>PointOfSale</c>, which dropped their triggers; they
    /// are created again here (a completed sale, its items and its payments can never change).
    /// </summary>
    public partial class PointOfSaleTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateLockedRowTriggers("Sales", "Status", IntegrityRules.LockedDocumentStatuses);
            foreach (var (lines, foreignKey, document) in PointOfSale.LineTables)
            {
                migrationBuilder.CreateLockedLineTriggers(lines, foreignKey, document, IntegrityRules.LockedDocumentStatuses);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("Sales", IntegrityRules.LockedNoUpdate("Sales"));
            migrationBuilder.DropTrigger("Sales", IntegrityRules.LockedNoDelete("Sales"));
            foreach (var (lines, _, _) in PointOfSale.LineTables)
            {
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoInsert(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoUpdate(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoDelete(lines));
            }
        }
    }
}

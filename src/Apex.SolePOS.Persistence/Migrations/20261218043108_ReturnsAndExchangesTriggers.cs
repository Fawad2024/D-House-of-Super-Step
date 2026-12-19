using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the returns, their lines and the sale payments at the end of <c>ReturnsAndExchanges</c>, which
    /// dropped their triggers; they are created again here (a posted return and a completed sale can never change).
    /// </summary>
    public partial class ReturnsAndExchangesTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateLockedRowTriggers("SaleReturns", "Status", IntegrityRules.LockedDocumentStatuses);
            foreach (var (lines, foreignKey, document) in ReturnsAndExchanges.LineTables)
            {
                migrationBuilder.CreateLockedLineTriggers(lines, foreignKey, document, IntegrityRules.LockedDocumentStatuses);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("SaleReturns", IntegrityRules.LockedNoUpdate("SaleReturns"));
            migrationBuilder.DropTrigger("SaleReturns", IntegrityRules.LockedNoDelete("SaleReturns"));
            foreach (var (lines, _, _) in ReturnsAndExchanges.LineTables)
            {
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoInsert(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoUpdate(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoDelete(lines));
            }
        }
    }
}

using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the shifts and the cash movements at the end of <c>CashShifts</c>, which dropped their triggers;
    /// they are created again here (a closed shift can never change, cash movements are append-only), with the
    /// append-only triggers of the new cash count tables.
    /// </summary>
    public partial class CashShiftsTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateLockedRowTriggers("CashierShifts", "Status", IntegrityRules.LockedShiftStatuses);
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.CreateAppendOnlyTriggers(table);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("CashierShifts", IntegrityRules.LockedNoUpdate("CashierShifts"));
            migrationBuilder.DropTrigger("CashierShifts", IntegrityRules.LockedNoDelete("CashierShifts"));
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.NoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.NoDelete(table));
            }
        }

        private static readonly string[] AppendOnlyTables = ["CashMovements", "CashCounts", "CashCountLines"];
    }
}

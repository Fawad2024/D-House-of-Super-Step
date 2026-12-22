using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the sales and their lines at the end of <c>PakistanTax</c> (new tax checks); their triggers, and those of
    /// the payments and offers that name the sales table, are created again here (a completed sale can never change).
    /// </summary>
    public partial class PakistanTaxTriggers : Migration
    {
        /// <summary>The sale tables whose triggers name the sales table (lines, payments, offers).</summary>
        internal static readonly string[] SaleChildTables = ["SaleLines", "SalePayments", "SalePromotions"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Drop(migrationBuilder);
            migrationBuilder.CreateLockedRowTriggers("Sales", "Status", IntegrityRules.LockedDocumentStatuses);
            foreach (var table in SaleChildTables)
            {
                migrationBuilder.CreateLockedLineTriggers(table, "SaleId", "Sales", IntegrityRules.LockedDocumentStatuses);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => Drop(migrationBuilder);

        private static void Drop(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("Sales", IntegrityRules.LockedNoUpdate("Sales"));
            migrationBuilder.DropTrigger("Sales", IntegrityRules.LockedNoDelete("Sales"));
            foreach (var table in SaleChildTables)
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.ParentLockedNoInsert(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.ParentLockedNoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.ParentLockedNoDelete(table));
            }
        }
    }
}

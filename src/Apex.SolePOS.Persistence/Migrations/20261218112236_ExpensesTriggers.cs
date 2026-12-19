using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the expenses at the end of <c>Expenses</c>, which dropped their triggers; they are created again
    /// here (a recorded expense can never change), with the append-only triggers of the new tables.
    /// </summary>
    public partial class ExpensesTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateLockedRowTriggers("Expenses", "Status", IntegrityRules.LockedDocumentStatuses);
            migrationBuilder.CreateAppendOnlyTriggers("ExpensePayments");
            migrationBuilder.CreateAppendOnlyTriggers("OwnerTransactions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("Expenses", IntegrityRules.LockedNoUpdate("Expenses"));
            migrationBuilder.DropTrigger("Expenses", IntegrityRules.LockedNoDelete("Expenses"));
            foreach (var table in new[] { "ExpensePayments", "OwnerTransactions" })
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.NoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.NoDelete(table));
            }
        }
    }
}

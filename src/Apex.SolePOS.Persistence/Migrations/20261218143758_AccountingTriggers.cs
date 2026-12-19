using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt several ledgers at the end of <c>Accounting</c>, which dropped their triggers; they are created
    /// again here, with the append-only triggers of the new tables and the rule that nothing is posted in a closed month.
    /// </summary>
    public partial class AccountingTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in RebuiltAppendOnlyTables)
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.NoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.NoDelete(table));
                migrationBuilder.CreateAppendOnlyTriggers(table);
            }

            migrationBuilder.CreateAppendOnlyTriggers("AccountVouchers");
            migrationBuilder.CreateAppendOnlyTriggers("CustomerAccountEntries");
            foreach (var table in RebuiltDocuments)
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.LockedNoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.LockedNoDelete(table));
                migrationBuilder.CreateLockedRowTriggers(table, "Status", IntegrityRules.LockedDocumentStatuses);
            }

            migrationBuilder.CreateLockedLineTriggers("JournalEntryLines", "JournalEntryId", "JournalEntries", IntegrityRules.LockedDocumentStatuses);
            migrationBuilder.DropTrigger("JournalEntries", IntegrityRules.JournalMustBalance);
            migrationBuilder.CreateJournalBalanceTrigger();
            migrationBuilder.CreateJournalPeriodTrigger();
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("JournalEntries", IntegrityRules.JournalPeriodOpen);
            migrationBuilder.DropTrigger("JournalEntryLines", IntegrityRules.ParentLockedNoInsert("JournalEntryLines"));
            migrationBuilder.DropTrigger("JournalEntryLines", IntegrityRules.ParentLockedNoUpdate("JournalEntryLines"));
            migrationBuilder.DropTrigger("JournalEntryLines", IntegrityRules.ParentLockedNoDelete("JournalEntryLines"));
            foreach (var table in new[] { "AccountVouchers", "CustomerAccountEntries" })
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.NoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.NoDelete(table));
            }
        }

        private static readonly string[] RebuiltAppendOnlyTables = ["SupplierLedgerEntries", "PrintHistories", "InventoryTransactions", "CashMovements"];
        private static readonly string[] RebuiltDocuments = ["JournalEntries", "CustomerPayments"];
    }
}

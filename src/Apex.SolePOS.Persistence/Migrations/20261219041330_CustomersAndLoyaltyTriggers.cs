using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt several ledgers and documents at the end of <c>CustomersAndLoyalty</c>, which dropped their
    /// triggers; they are created again here (a posted sale, return or journal entry and every ledger row stay as they are).
    /// </summary>
    public partial class CustomersAndLoyaltyTriggers : Migration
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

            foreach (var table in RebuiltDocuments)
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.LockedNoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.LockedNoDelete(table));
                migrationBuilder.CreateLockedRowTriggers(table, "Status", IntegrityRules.LockedDocumentStatuses);
            }

            foreach (var (lines, foreignKey, document) in CustomersAndLoyalty.LineTables)
            {
                migrationBuilder.CreateLockedLineTriggers(lines, foreignKey, document, IntegrityRules.LockedDocumentStatuses);
            }

            migrationBuilder.DropTrigger("JournalEntries", IntegrityRules.JournalMustBalance);
            migrationBuilder.DropTrigger("JournalEntries", IntegrityRules.JournalPeriodOpen);
            migrationBuilder.CreateJournalBalanceTrigger();
            migrationBuilder.CreateJournalPeriodTrigger();
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (lines, _, _) in CustomersAndLoyalty.LineTables)
            {
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoInsert(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoUpdate(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoDelete(lines));
            }
        }

        private static readonly string[] RebuiltAppendOnlyTables = ["SupplierLedgerEntries", "PrintHistories", "InventoryTransactions", "LoyaltyTransactions"];
        private static readonly string[] RebuiltDocuments = ["Sales", "SaleReturns", "JournalEntries"];
    }
}

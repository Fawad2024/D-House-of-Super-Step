using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the goods receipts, supplier bills, returns and their lines at the end of <c>Purchasing</c>,
    /// which dropped their triggers; they are created again here, with the append-only triggers of the supplier
    /// ledger, the bill-to-receipt links and the order closures.
    /// </summary>
    public partial class PurchasingTriggers : Migration
    {
        private static readonly string[] AppendOnly = ["SupplierLedgerEntries", "PurchaseInvoiceReceipts", "PurchaseOrderClosures"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in AppendOnly)
            {
                migrationBuilder.CreateAppendOnlyTriggers(table);
            }

            foreach (var document in Purchasing.Documents)
            {
                migrationBuilder.CreateLockedRowTriggers(document, "Status", IntegrityRules.LockedDocumentStatuses);
            }

            foreach (var (lines, foreignKey, document) in Purchasing.LineTables)
            {
                migrationBuilder.CreateLockedLineTriggers(lines, foreignKey, document, IntegrityRules.LockedDocumentStatuses);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in AppendOnly)
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.NoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.NoDelete(table));
            }

            foreach (var document in Purchasing.Documents)
            {
                migrationBuilder.DropTrigger(document, IntegrityRules.LockedNoUpdate(document));
                migrationBuilder.DropTrigger(document, IntegrityRules.LockedNoDelete(document));
            }

            foreach (var (lines, _, _) in Purchasing.LineTables)
            {
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoInsert(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoUpdate(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoDelete(lines));
            }
        }
    }
}

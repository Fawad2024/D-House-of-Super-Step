using Microsoft.EntityFrameworkCore.Migrations;

namespace Apex.SolePOS.Persistence.Integrity;

/// <summary>
/// The integrity triggers of the complete database architecture (Phase 3), shared by the SQLite migration
/// <c>IntegrityTriggers</c> and the PostgreSQL migration <c>InitialCreate</c>. The table lists are frozen: a later
/// table gets its triggers from its own migration, never by editing this list.
/// </summary>
public static class ArchitectureTriggers
{
    /// <summary>Ledgers and histories that only ever receive new rows.</summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables =
    [
        "AuditLogs", "OpeningBalances", "LoginHistories", "PriceHistories", "InventoryTransactions", "CashMovements", "LoyaltyTransactions",
        "GiftCardTransactions", "ExpenseAttachments", "CommissionTransactions", "BackupHistories", "PrintHistories",
    ];

    /// <summary>Documents that become final once posted or cancelled.</summary>
    public static readonly IReadOnlyList<string> PostableDocumentTables =
    [
        "StockAdjustments", "StockTransfers", "StockCounts", "Sales", "SaleReturns", "Exchanges", "PurchaseOrders", "GoodsReceipts",
        "PurchaseInvoices", "PurchaseReturns", "SupplierPayments", "CustomerPayments", "JournalEntries", "Expenses",
    ];

    /// <summary>Lines (and sale payments) that are final while their document is.</summary>
    public static readonly IReadOnlyList<(string Lines, string ForeignKey, string Document)> DocumentLineTables =
    [
        ("StockAdjustmentLines", "StockAdjustmentId", "StockAdjustments"),
        ("StockTransferLines", "StockTransferId", "StockTransfers"),
        ("StockCountLines", "StockCountId", "StockCounts"),
        ("SaleLines", "SaleId", "Sales"),
        ("SalePayments", "SaleId", "Sales"),
        ("SaleReturnLines", "SaleReturnId", "SaleReturns"),
        ("PurchaseOrderLines", "PurchaseOrderId", "PurchaseOrders"),
        ("GoodsReceiptLines", "GoodsReceiptId", "GoodsReceipts"),
        ("PurchaseInvoiceLines", "PurchaseInvoiceId", "PurchaseInvoices"),
        ("PurchaseReturnLines", "PurchaseReturnId", "PurchaseReturns"),
        ("JournalEntryLines", "JournalEntryId", "JournalEntries"),
    ];

    /// <summary>
    /// Creates every trigger of the architecture. Existing triggers of the same name are replaced, so the method also
    /// restores triggers that a SQLite table rebuild dropped.
    /// </summary>
    public static void CreateArchitectureTriggers(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.CreateIntegrityFunctions();

        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.DropTrigger(table, IntegrityRules.NoUpdate(table));
            migrationBuilder.DropTrigger(table, IntegrityRules.NoDelete(table));
            migrationBuilder.CreateAppendOnlyTriggers(table);
        }

        foreach (var table in PostableDocumentTables)
        {
            migrationBuilder.CreateLockedRowTriggers(table, "Status", IntegrityRules.LockedDocumentStatuses);
        }

        migrationBuilder.CreateLockedRowTriggers("CashierShifts", "Status", IntegrityRules.LockedShiftStatuses);

        foreach (var (lines, foreignKey, document) in DocumentLineTables)
        {
            migrationBuilder.CreateLockedLineTriggers(lines, foreignKey, document, IntegrityRules.LockedDocumentStatuses);
        }

        migrationBuilder.CreateJournalBalanceTrigger();
    }
}

using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class Accounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierLedgerEntries_DocumentType",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierLedgerEntries_Kind",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PrintHistories_DocumentType",
                table: "PrintHistories");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_CashDrawerSource",
                table: "JournalEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntries_SourceDocumentType",
                table: "JournalEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryTransactions_SourceDocumentType",
                table: "InventoryTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentSequences_DocumentType",
                table: "DocumentSequences");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CashMovements_Type",
                table: "CashMovements");

            migrationBuilder.AddColumn<Guid>(
                name: "ReversesEntryId",
                table: "SupplierLedgerEntries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CashMovementId",
                table: "CustomerPayments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsAccessory",
                table: "Categories",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "AccountVouchers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    Party = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReversesVoucherId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountVouchers", x => x.Id);
                    table.CheckConstraint("CK_AccountVouchers_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_AccountVouchers_Amount_NotNegative", "\"Amount\" >= 0");
                    table.CheckConstraint("CK_AccountVouchers_Kind", "\"Kind\" IN ('Journal', 'Payment', 'Receipt', 'Contra', 'Opening')");
                    table.ForeignKey(
                        name: "FK_AccountVouchers_AccountVouchers_ReversesVoucherId",
                        column: x => x.ReversesVoucherId,
                        principalTable: "AccountVouchers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AccountVouchers_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AccountVouchers_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AccountVouchers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BankReconciliations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    StatementDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StatementBalance = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    BookBalance = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Notes = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankReconciliations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankReconciliations_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankReconciliations_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CustomerAccountEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Change = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    JournalNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerAccountEntries", x => x.Id);
                    table.CheckConstraint("CK_CustomerAccountEntries_Change", "\"Change\" <> 0");
                    table.CheckConstraint("CK_CustomerAccountEntries_Kind", "\"Kind\" IN ('OpeningBalance', 'PaymentReversal', 'WriteOff')");
                    table.CheckConstraint("CK_CustomerAccountEntries_Payment", "(\"Kind\" = 'PaymentReversal') = (\"PaymentId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_CustomerAccountEntries_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustomerAccountEntries_CustomerPayments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "CustomerPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustomerAccountEntries_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustomerAccountEntries_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BankReconciliationLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BankReconciliationId = table.Column<Guid>(type: "uuid", nullable: false),
                    JournalEntryLineId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankReconciliationLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankReconciliationLines_BankReconciliations_BankReconciliat~",
                        column: x => x.BankReconciliationId,
                        principalTable: "BankReconciliations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BankReconciliationLines_JournalEntryLines_JournalEntryLineId",
                        column: x => x.JournalEntryLineId,
                        principalTable: "JournalEntryLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierLedgerEntries_ReversesEntryId",
                table: "SupplierLedgerEntries",
                column: "ReversesEntryId",
                unique: true,
                filter: "\"ReversesEntryId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierLedgerEntries_DocumentType",
                table: "SupplierLedgerEntries",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierLedgerEntries_Kind",
                table: "SupplierLedgerEntries",
                sql: "\"Kind\" IN ('OpeningBalance', 'Purchase', 'Payment', 'Return', 'PaymentReversal')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PrintHistories_DocumentType",
                table: "PrintHistories",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_OncePerDocument",
                table: "JournalEntries",
                columns: new[] { "SourceDocumentType", "SourceDocumentId", "BranchId" },
                unique: true,
                filter: "\"SourceDocumentType\" <> 'StockTransfer' AND \"ReversesEntryId\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntries_SourceDocumentType",
                table: "JournalEntries",
                sql: "\"SourceDocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryTransactions_SourceDocumentType",
                table: "InventoryTransactions",
                sql: "\"SourceDocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentSequences_DocumentType",
                table: "DocumentSequences",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'GiftCard', 'CustomerAccount', 'Expense', 'JournalEntry', 'JournalVoucher', 'PaymentVoucher', 'ReceiptVoucher', 'ContraVoucher', 'YearClosing', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_CashMovementId",
                table: "CustomerPayments",
                column: "CashMovementId",
                unique: true,
                filter: "\"CashMovementId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CashMovements_Type",
                table: "CashMovements",
                sql: "\"Type\" IN ('Deposit', 'Withdrawal', 'Receipt', 'Expense', 'PettyCash', 'BankDeposit', 'FromAccounts', 'SupplierPayment')");

            migrationBuilder.CreateIndex(
                name: "IX_AccountVouchers_BranchId_Date",
                table: "AccountVouchers",
                columns: new[] { "BranchId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_AccountVouchers_BranchId_Number",
                table: "AccountVouchers",
                columns: new[] { "BranchId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountVouchers_IdempotencyKey",
                table: "AccountVouchers",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountVouchers_JournalEntryId",
                table: "AccountVouchers",
                column: "JournalEntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountVouchers_ReversesVoucherId",
                table: "AccountVouchers",
                column: "ReversesVoucherId",
                unique: true,
                filter: "\"ReversesVoucherId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AccountVouchers_UserId",
                table: "AccountVouchers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_BankReconciliationLines_BankReconciliationId",
                table: "BankReconciliationLines",
                column: "BankReconciliationId");

            migrationBuilder.CreateIndex(
                name: "IX_BankReconciliationLines_JournalEntryLineId",
                table: "BankReconciliationLines",
                column: "JournalEntryLineId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankReconciliations_AccountId_StatementDate",
                table: "BankReconciliations",
                columns: new[] { "AccountId", "StatementDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BankReconciliations_UserId",
                table: "BankReconciliations",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAccountEntries_BranchId",
                table: "CustomerAccountEntries",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAccountEntries_CustomerId_Date",
                table: "CustomerAccountEntries",
                columns: new[] { "CustomerId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAccountEntries_IdempotencyKey",
                table: "CustomerAccountEntries",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAccountEntries_PaymentId",
                table: "CustomerAccountEntries",
                column: "PaymentId",
                unique: true,
                filter: "\"PaymentId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAccountEntries_SingleOpening",
                table: "CustomerAccountEntries",
                column: "CustomerId",
                unique: true,
                filter: "\"Kind\" = 'OpeningBalance'");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAccountEntries_UserId",
                table: "CustomerAccountEntries",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerPayments_CashMovements_CashMovementId",
                table: "CustomerPayments",
                column: "CashMovementId",
                principalTable: "CashMovements",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SupplierLedgerEntries_SupplierLedgerEntries_ReversesEntryId",
                table: "SupplierLedgerEntries",
                column: "ReversesEntryId",
                principalTable: "SupplierLedgerEntries",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // The default category for laces, socks and polish sells as accessories from now on.
            migrationBuilder.Sql("UPDATE \"Categories\" SET \"IsAccessory\" = true WHERE \"NormalizedName\" = 'ACCESSORIES';");

            migrationBuilder.CreateAppendOnlyTriggers("AccountVouchers");
            migrationBuilder.CreateAppendOnlyTriggers("CustomerAccountEntries");
            migrationBuilder.CreateJournalPeriodTrigger();
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("JournalEntries", IntegrityRules.JournalPeriodOpen);
            migrationBuilder.DropForeignKey(
                name: "FK_CustomerPayments_CashMovements_CashMovementId",
                table: "CustomerPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_SupplierLedgerEntries_SupplierLedgerEntries_ReversesEntryId",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropTable(
                name: "AccountVouchers");

            migrationBuilder.DropTable(
                name: "BankReconciliationLines");

            migrationBuilder.DropTable(
                name: "CustomerAccountEntries");

            migrationBuilder.DropTable(
                name: "BankReconciliations");

            migrationBuilder.DropIndex(
                name: "IX_SupplierLedgerEntries_ReversesEntryId",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierLedgerEntries_DocumentType",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierLedgerEntries_Kind",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PrintHistories_DocumentType",
                table: "PrintHistories");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_OncePerDocument",
                table: "JournalEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntries_SourceDocumentType",
                table: "JournalEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InventoryTransactions_SourceDocumentType",
                table: "InventoryTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentSequences_DocumentType",
                table: "DocumentSequences");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_CashMovementId",
                table: "CustomerPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CashMovements_Type",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "ReversesEntryId",
                table: "SupplierLedgerEntries");

            migrationBuilder.DropColumn(
                name: "CashMovementId",
                table: "CustomerPayments");

            migrationBuilder.DropColumn(
                name: "IsAccessory",
                table: "Categories");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierLedgerEntries_DocumentType",
                table: "SupplierLedgerEntries",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'Expense', 'JournalEntry', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierLedgerEntries_Kind",
                table: "SupplierLedgerEntries",
                sql: "\"Kind\" IN ('OpeningBalance', 'Purchase', 'Payment', 'Return')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PrintHistories_DocumentType",
                table: "PrintHistories",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'Expense', 'JournalEntry', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_CashDrawerSource",
                table: "JournalEntries",
                columns: new[] { "SourceDocumentType", "SourceDocumentId" },
                unique: true,
                filter: "\"SourceDocumentType\" = 'CashierShift'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntries_SourceDocumentType",
                table: "JournalEntries",
                sql: "\"SourceDocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'Expense', 'JournalEntry', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InventoryTransactions_SourceDocumentType",
                table: "InventoryTransactions",
                sql: "\"SourceDocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'Expense', 'JournalEntry', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentSequences_DocumentType",
                table: "DocumentSequences",
                sql: "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'Expense', 'JournalEntry', 'CashierShift', 'OpeningBalance')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CashMovements_Type",
                table: "CashMovements",
                sql: "\"Type\" IN ('Deposit', 'Withdrawal', 'Receipt', 'Expense', 'PettyCash', 'BankDeposit')");
        }
    }
}

using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <summary>
    /// Purchasing (Prompt 08): supplier profile, landed cost on goods receipts, bills linked to receipts, order
    /// closures and the supplier ledger, with the append-only triggers of the three new tables.
    /// </summary>
    public partial class Purchasing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseInvoices_GoodsReceipts_GoodsReceiptId",
                table: "PurchaseInvoices");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseInvoices_GoodsReceiptId",
                table: "PurchaseInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseInvoices_OtherCharges_NotNegative",
                table: "PurchaseInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseInvoiceLines_TaxAmount_NotNegative",
                table: "PurchaseInvoiceLines");

            migrationBuilder.DropColumn(
                name: "GoodsReceiptId",
                table: "PurchaseInvoices");

            migrationBuilder.DropColumn(
                name: "TaxAmount",
                table: "PurchaseInvoiceLines");

            migrationBuilder.RenameColumn(
                name: "OtherCharges",
                table: "PurchaseInvoices",
                newName: "FreightAmount");

            migrationBuilder.AddColumn<string>(
                name: "CompanyName",
                table: "Suppliers",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CreditLimit",
                table: "Suppliers",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "Suppliers",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SalesTaxNumber",
                table: "Suppliers",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WhatsApp",
                table: "Suppliers",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StockValue",
                table: "PurchaseReturns",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountAmount",
                table: "GoodsReceipts",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "FreightAmount",
                table: "GoodsReceipts",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "LandedTotal",
                table: "GoodsReceipts",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "TaxAmount",
                table: "GoodsReceipts",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "LandedCost",
                table: "GoodsReceiptLines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "PurchaseInvoiceReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    GoodsReceiptId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseInvoiceReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoiceReceipts_GoodsReceipts_GoodsReceiptId",
                        column: x => x.GoodsReceiptId,
                        principalTable: "GoodsReceipts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoiceReceipts_PurchaseInvoices_PurchaseInvoiceId",
                        column: x => x.PurchaseInvoiceId,
                        principalTable: "PurchaseInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseOrderClosures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseOrderClosures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PurchaseOrderClosures_PurchaseOrders_PurchaseOrderId",
                        column: x => x.PurchaseOrderId,
                        principalTable: "PurchaseOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseOrderClosures_Users_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupplierLedgerEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    EntryDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DocumentType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Debit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Credit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierLedgerEntries", x => x.Id);
                    table.CheckConstraint("CK_SupplierLedgerEntries_Amounts", "\"Debit\" >= 0 AND \"Credit\" >= 0 AND ((\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0))");
                    table.CheckConstraint("CK_SupplierLedgerEntries_Credit_NotNegative", "\"Credit\" >= 0");
                    table.CheckConstraint("CK_SupplierLedgerEntries_Debit_NotNegative", "\"Debit\" >= 0");
                    table.CheckConstraint("CK_SupplierLedgerEntries_DocumentType", "\"DocumentType\" IN ('Sale', 'SaleReturn', 'Exchange', 'StockAdjustment', 'StockTransfer', 'StockCount', 'PurchaseOrder', 'GoodsReceipt', 'PurchaseInvoice', 'PurchaseReturn', 'SupplierPayment', 'CustomerPayment', 'Expense', 'JournalEntry', 'CashierShift', 'OpeningBalance')");
                    table.CheckConstraint("CK_SupplierLedgerEntries_DueDate", "\"DueDate\" IS NULL OR \"DueDate\" >= \"EntryDate\"");
                    table.CheckConstraint("CK_SupplierLedgerEntries_Kind", "\"Kind\" IN ('OpeningBalance', 'Purchase', 'Payment', 'Return')");
                    table.ForeignKey(
                        name: "FK_SupplierLedgerEntries_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierLedgerEntries_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierLedgerEntries_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });


            migrationBuilder.AddCheckConstraint(
                name: "CK_Suppliers_CreditLimit_NotNegative",
                table: "Suppliers",
                sql: "\"CreditLimit\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseReturns_StockValue_NotNegative",
                table: "PurchaseReturns",
                sql: "\"StockValue\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_InvoiceDate",
                table: "PurchaseInvoices",
                column: "InvoiceDate");


            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseInvoices_FreightAmount_NotNegative",
                table: "PurchaseInvoices",
                sql: "\"FreightAmount\" >= 0");


            migrationBuilder.AddCheckConstraint(
                name: "CK_GoodsReceipts_DiscountAmount_NotNegative",
                table: "GoodsReceipts",
                sql: "\"DiscountAmount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GoodsReceipts_FreightAmount_NotNegative",
                table: "GoodsReceipts",
                sql: "\"FreightAmount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GoodsReceipts_LandedTotal_NotNegative",
                table: "GoodsReceipts",
                sql: "\"LandedTotal\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GoodsReceipts_TaxAmount_NotNegative",
                table: "GoodsReceipts",
                sql: "\"TaxAmount\" >= 0");


            migrationBuilder.AddCheckConstraint(
                name: "CK_GoodsReceiptLines_LandedCost_NotNegative",
                table: "GoodsReceiptLines",
                sql: "\"LandedCost\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoiceReceipts_GoodsReceiptId",
                table: "PurchaseInvoiceReceipts",
                column: "GoodsReceiptId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoiceReceipts_PurchaseInvoiceId",
                table: "PurchaseInvoiceReceipts",
                column: "PurchaseInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrderClosures_ClosedByUserId",
                table: "PurchaseOrderClosures",
                column: "ClosedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrderClosures_PurchaseOrderId",
                table: "PurchaseOrderClosures",
                column: "PurchaseOrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierLedgerEntries_BranchId",
                table: "SupplierLedgerEntries",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierLedgerEntries_DocumentType_DocumentId",
                table: "SupplierLedgerEntries",
                columns: new[] { "DocumentType", "DocumentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierLedgerEntries_SupplierId_EntryDate",
                table: "SupplierLedgerEntries",
                columns: new[] { "SupplierId", "EntryDate" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierLedgerEntries_UserId",
                table: "SupplierLedgerEntries",
                column: "UserId");

            migrationBuilder.CreateAppendOnlyTriggers("SupplierLedgerEntries");
            migrationBuilder.CreateAppendOnlyTriggers("PurchaseInvoiceReceipts");
            migrationBuilder.CreateAppendOnlyTriggers("PurchaseOrderClosures");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PurchaseInvoiceReceipts");

            migrationBuilder.DropTable(
                name: "PurchaseOrderClosures");

            migrationBuilder.DropTable(
                name: "SupplierLedgerEntries");


            migrationBuilder.DropCheckConstraint(
                name: "CK_Suppliers_CreditLimit_NotNegative",
                table: "Suppliers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseReturns_StockValue_NotNegative",
                table: "PurchaseReturns");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseInvoices_InvoiceDate",
                table: "PurchaseInvoices");


            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseInvoices_FreightAmount_NotNegative",
                table: "PurchaseInvoices");


            migrationBuilder.DropCheckConstraint(
                name: "CK_GoodsReceipts_DiscountAmount_NotNegative",
                table: "GoodsReceipts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GoodsReceipts_FreightAmount_NotNegative",
                table: "GoodsReceipts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GoodsReceipts_LandedTotal_NotNegative",
                table: "GoodsReceipts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GoodsReceipts_TaxAmount_NotNegative",
                table: "GoodsReceipts");


            migrationBuilder.DropCheckConstraint(
                name: "CK_GoodsReceiptLines_LandedCost_NotNegative",
                table: "GoodsReceiptLines");

            migrationBuilder.DropColumn(
                name: "CompanyName",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "CreditLimit",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "SalesTaxNumber",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "WhatsApp",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "StockValue",
                table: "PurchaseReturns");

            migrationBuilder.DropColumn(
                name: "DiscountAmount",
                table: "GoodsReceipts");

            migrationBuilder.DropColumn(
                name: "FreightAmount",
                table: "GoodsReceipts");

            migrationBuilder.DropColumn(
                name: "LandedTotal",
                table: "GoodsReceipts");

            migrationBuilder.DropColumn(
                name: "TaxAmount",
                table: "GoodsReceipts");

            migrationBuilder.DropColumn(
                name: "LandedCost",
                table: "GoodsReceiptLines");

            migrationBuilder.RenameColumn(
                name: "FreightAmount",
                table: "PurchaseInvoices",
                newName: "OtherCharges");

            migrationBuilder.AddColumn<Guid>(
                name: "GoodsReceiptId",
                table: "PurchaseInvoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TaxAmount",
                table: "PurchaseInvoiceLines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_GoodsReceiptId",
                table: "PurchaseInvoices",
                column: "GoodsReceiptId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseInvoices_OtherCharges_NotNegative",
                table: "PurchaseInvoices",
                sql: "\"OtherCharges\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseInvoiceLines_TaxAmount_NotNegative",
                table: "PurchaseInvoiceLines",
                sql: "\"TaxAmount\" >= 0");

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseInvoices_GoodsReceipts_GoodsReceiptId",
                table: "PurchaseInvoices",
                column: "GoodsReceiptId",
                principalTable: "GoodsReceipts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}

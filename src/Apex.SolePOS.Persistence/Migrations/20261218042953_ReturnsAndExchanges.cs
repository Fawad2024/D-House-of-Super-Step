using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// Returns and exchanges: each returned item's condition, reason, tax and stock location; the refund split into
    /// money paid back and value put towards an exchange, its way of paying and approval; the exchange credit payment.
    /// </summary>
    public partial class ReturnsAndExchanges : Migration
    {
        internal static readonly (string Lines, string ForeignKey, string Document)[] LineTables =
        [
            ("SaleReturnLines", "SaleReturnId", "SaleReturns"),
            ("SalePayments", "SaleId", "Sales"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite rebuilds SaleReturns, SaleReturnLines, SalePayments and PaymentMethods at the end of this
            // migration; the rename that finishes a rebuild fails on a trigger that mentions a table being rebuilt.
            // ReturnsAndExchangesTriggers creates them again.
            migrationBuilder.DropTrigger("SaleReturns", IntegrityRules.LockedNoUpdate("SaleReturns"));
            migrationBuilder.DropTrigger("SaleReturns", IntegrityRules.LockedNoDelete("SaleReturns"));
            foreach (var (lines, _, _) in LineTables)
            {
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoInsert(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoUpdate(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoDelete(lines));
            }

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalePayments_Kind",
                table: "SalePayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentMethods_Kind",
                table: "PaymentMethods");

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovalId",
                table: "SaleReturns",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CashierUserId",
                table: "SaleReturns",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<long>(
                name: "ExchangeCredit",
                table: "SaleReturns",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "RefundPaid",
                table: "SaleReturns",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "RefundPaymentMethodId",
                table: "SaleReturns",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RefundReference",
                table: "SaleReturns",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TaxTotal",
                table: "SaleReturns",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "Condition",
                table: "SaleReturnLines",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "Resellable");

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "SaleReturnLines",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StockWarehouseId",
                table: "SaleReturnLines",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<long>(
                name: "TaxAmount",
                table: "SaleReturnLines",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_ApprovalId",
                table: "SaleReturns",
                column: "ApprovalId");

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_CashierUserId_BusinessDate",
                table: "SaleReturns",
                columns: new[] { "CashierUserId", "BusinessDate" });

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_RefundPaymentMethodId",
                table: "SaleReturns",
                column: "RefundPaymentMethodId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturns_ExchangeCredit_NotNegative",
                table: "SaleReturns",
                sql: "\"ExchangeCredit\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturns_Refund",
                table: "SaleReturns",
                sql: "\"RefundPaid\" + \"ExchangeCredit\" = \"RefundTotal\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturns_RefundPaid_NotNegative",
                table: "SaleReturns",
                sql: "\"RefundPaid\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturns_Tax",
                table: "SaleReturns",
                sql: "\"TaxTotal\" <= \"RefundTotal\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturns_TaxTotal_NotNegative",
                table: "SaleReturns",
                sql: "\"TaxTotal\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturnLines_StockWarehouseId",
                table: "SaleReturnLines",
                column: "StockWarehouseId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturnLines_Condition",
                table: "SaleReturnLines",
                sql: "\"Condition\" IN ('Resellable', 'Damaged', 'Defective')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturnLines_Restock",
                table: "SaleReturnLines",
                sql: "(\"Condition\" = 'Resellable' AND \"Restock\") OR (\"Condition\" <> 'Resellable' AND NOT \"Restock\")");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturnLines_Tax",
                table: "SaleReturnLines",
                sql: "\"TaxAmount\" <= \"RefundAmount\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleReturnLines_TaxAmount_NotNegative",
                table: "SaleReturnLines",
                sql: "\"TaxAmount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalePayments_Kind",
                table: "SalePayments",
                sql: "\"Kind\" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount', 'ExchangeCredit')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentMethods_Kind",
                table: "PaymentMethods",
                sql: "\"Kind\" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount', 'ExchangeCredit')");

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturnLines_Warehouses_StockWarehouseId",
                table: "SaleReturnLines",
                column: "StockWarehouseId",
                principalTable: "Warehouses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturns_ManagerApprovals_ApprovalId",
                table: "SaleReturns",
                column: "ApprovalId",
                principalTable: "ManagerApprovals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturns_PaymentMethods_RefundPaymentMethodId",
                table: "SaleReturns",
                column: "RefundPaymentMethodId",
                principalTable: "PaymentMethods",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturns_Users_CashierUserId",
                table: "SaleReturns",
                column: "CashierUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The "Exchange credit" way of paying is seeded by this version; the previous schema does not allow its kind.
            // (Once an exchange is posted it is referenced and the downgrade stops here, as it should.)
            migrationBuilder.Sql("DELETE FROM \"PaymentMethods\" WHERE \"Kind\" = 'ExchangeCredit';");

            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturnLines_Warehouses_StockWarehouseId",
                table: "SaleReturnLines");

            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturns_ManagerApprovals_ApprovalId",
                table: "SaleReturns");

            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturns_PaymentMethods_RefundPaymentMethodId",
                table: "SaleReturns");

            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturns_Users_CashierUserId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_ApprovalId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_CashierUserId_BusinessDate",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_RefundPaymentMethodId",
                table: "SaleReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturns_ExchangeCredit_NotNegative",
                table: "SaleReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturns_Refund",
                table: "SaleReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturns_RefundPaid_NotNegative",
                table: "SaleReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturns_Tax",
                table: "SaleReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturns_TaxTotal_NotNegative",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturnLines_StockWarehouseId",
                table: "SaleReturnLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturnLines_Condition",
                table: "SaleReturnLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturnLines_Restock",
                table: "SaleReturnLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturnLines_Tax",
                table: "SaleReturnLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleReturnLines_TaxAmount_NotNegative",
                table: "SaleReturnLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalePayments_Kind",
                table: "SalePayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentMethods_Kind",
                table: "PaymentMethods");

            migrationBuilder.DropColumn(
                name: "ApprovalId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "CashierUserId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "ExchangeCredit",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "RefundPaid",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "RefundPaymentMethodId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "RefundReference",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "TaxTotal",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "Condition",
                table: "SaleReturnLines");

            migrationBuilder.DropColumn(
                name: "Reason",
                table: "SaleReturnLines");

            migrationBuilder.DropColumn(
                name: "StockWarehouseId",
                table: "SaleReturnLines");

            migrationBuilder.DropColumn(
                name: "TaxAmount",
                table: "SaleReturnLines");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalePayments_Kind",
                table: "SalePayments",
                sql: "\"Kind\" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentMethods_Kind",
                table: "PaymentMethods",
                sql: "\"Kind\" IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'GiftCard', 'StoreCredit', 'CustomerAccount')");
        }
    }
}

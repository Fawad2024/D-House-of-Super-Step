using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// The point of sale: the price list and discount approval of a sale, each line's part of the bill discount, and
    /// where each way of paying is offered (till, suppliers).
    /// </summary>
    public partial class PointOfSale : Migration
    {
        internal static readonly (string Lines, string ForeignKey, string Document)[] LineTables =
        [
            ("SaleLines", "SaleId", "Sales"),
            ("SalePayments", "SaleId", "Sales"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite rebuilds Sales and SaleLines at the end of this migration; the rename that finishes a rebuild
            // fails on a trigger that mentions a table being rebuilt. PointOfSaleTriggers creates them again.
            migrationBuilder.DropTrigger("Sales", IntegrityRules.LockedNoUpdate("Sales"));
            migrationBuilder.DropTrigger("Sales", IntegrityRules.LockedNoDelete("Sales"));
            foreach (var (lines, _, _) in LineTables)
            {
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoInsert(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoUpdate(lines));
                migrationBuilder.DropTrigger(lines, IntegrityRules.ParentLockedNoDelete(lines));
            }

            migrationBuilder.DropIndex(
                name: "IX_Sales_CashierUserId",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines");

            migrationBuilder.AddColumn<Guid>(
                name: "DiscountApprovalId",
                table: "Sales",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceLevel",
                table: "Sales",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "Retail");

            migrationBuilder.AddColumn<long>(
                name: "BillDiscountShare",
                table: "SaleLines",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "UsedFor",
                table: "PaymentMethods",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "Both");

            migrationBuilder.CreateIndex(
                name: "IX_Sales_CashierUserId_BusinessDate",
                table: "Sales",
                columns: new[] { "CashierUserId", "BusinessDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Sales_DiscountApprovalId",
                table: "Sales",
                column: "DiscountApprovalId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sales_PriceLevel",
                table: "Sales",
                sql: "\"PriceLevel\" IN ('Retail', 'Wholesale')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLines_BillDiscountShare_NotNegative",
                table: "SaleLines",
                sql: "\"BillDiscountShare\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines",
                sql: "\"NetAmount\" = \"GrossAmount\" - \"DiscountAmount\" - \"BillDiscountShare\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentMethods_UsedFor",
                table: "PaymentMethods",
                sql: "\"UsedFor\" IN ('None', 'Sales', 'Purchases', 'Both')");

            migrationBuilder.AddForeignKey(
                name: "FK_Sales_ManagerApprovals_DiscountApprovalId",
                table: "Sales",
                column: "DiscountApprovalId",
                principalTable: "ManagerApprovals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Sales_ManagerApprovals_DiscountApprovalId",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_Sales_CashierUserId_BusinessDate",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_Sales_DiscountApprovalId",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sales_PriceLevel",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_BillDiscountShare_NotNegative",
                table: "SaleLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentMethods_UsedFor",
                table: "PaymentMethods");

            migrationBuilder.DropColumn(
                name: "DiscountApprovalId",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "PriceLevel",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "BillDiscountShare",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "UsedFor",
                table: "PaymentMethods");

            migrationBuilder.CreateIndex(
                name: "IX_Sales_CashierUserId",
                table: "Sales",
                column: "CashierUserId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines",
                sql: "\"NetAmount\" = \"GrossAmount\" - \"DiscountAmount\"");
        }
    }
}

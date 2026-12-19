using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <summary>
    /// The point of sale: the price list and discount approval of a sale, each line's part of the bill discount, and
    /// where each way of paying is offered (till, suppliers).
    /// </summary>
    public partial class PointOfSale : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Sales_CashierUserId",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines");

            migrationBuilder.AddColumn<Guid>(
                name: "DiscountApprovalId",
                table: "Sales",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceLevel",
                table: "Sales",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Retail");

            migrationBuilder.AddColumn<decimal>(
                name: "BillDiscountShare",
                table: "SaleLines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "UsedFor",
                table: "PaymentMethods",
                type: "character varying(30)",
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

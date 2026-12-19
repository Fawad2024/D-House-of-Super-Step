using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ArticleProducts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite rebuilds StockAdjustments at the end of this migration (new foreign keys). Its rename step checks every
            // trigger that mentions the table, so the line triggers are dropped first and created again in ArticleProductsTriggers.
            migrationBuilder.DropTrigger("StockAdjustmentLines", IntegrityRules.ParentLockedNoInsert("StockAdjustmentLines"));
            migrationBuilder.DropTrigger("StockAdjustmentLines", IntegrityRules.ParentLockedNoUpdate("StockAdjustmentLines"));
            migrationBuilder.DropTrigger("StockAdjustmentLines", IntegrityRules.ParentLockedNoDelete("StockAdjustmentLines"));

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "StockAdjustments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ManagerApprovalId",
                table: "StockAdjustments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "System",
                table: "SizeGroups",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "EU");

            migrationBuilder.AddColumn<long>(
                name: "CostPrice",
                table: "ProductVariants",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "Width",
                table: "ProductVariants",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MinimumSalePrice",
                table: "Products",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "PurchaseCost",
                table: "Products",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "ReorderLevel",
                table: "Products",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SupplierId",
                table: "Products",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WholesalePrice",
                table: "Products",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "ThumbnailData",
                table: "ProductImages",
                type: "BLOB",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_ApprovedByUserId",
                table: "StockAdjustments",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_ManagerApprovalId",
                table: "StockAdjustments",
                column: "ManagerApprovalId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SizeGroups_System",
                table: "SizeGroups",
                sql: "\"System\" IN ('EU', 'UK', 'US', 'Kids', 'Custom', 'FreeSize')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProductVariants_CostPrice_NotNegative",
                table: "ProductVariants",
                sql: "\"CostPrice\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_Products_SupplierId",
                table: "Products",
                column: "SupplierId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_MinimumSalePrice",
                table: "Products",
                sql: "\"MinimumSalePrice\" IS NULL OR \"MinimumSalePrice\" <= \"DefaultSalePrice\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_MinimumSalePrice_NotNegative",
                table: "Products",
                sql: "\"MinimumSalePrice\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_PurchaseCost_NotNegative",
                table: "Products",
                sql: "\"PurchaseCost\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_ReorderLevel",
                table: "Products",
                sql: "\"ReorderLevel\" IS NULL OR \"ReorderLevel\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_WholesalePrice_NotNegative",
                table: "Products",
                sql: "\"WholesalePrice\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProductImages_ThumbnailSize",
                table: "ProductImages",
                sql: "\"ThumbnailData\" IS NULL OR length(\"ThumbnailData\") BETWEEN 1 AND 65536");

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Suppliers_SupplierId",
                table: "Products",
                column: "SupplierId",
                principalTable: "Suppliers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockAdjustments_ManagerApprovals_ManagerApprovalId",
                table: "StockAdjustments",
                column: "ManagerApprovalId",
                principalTable: "ManagerApprovals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockAdjustments_Users_ApprovedByUserId",
                table: "StockAdjustments",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Products_Suppliers_SupplierId",
                table: "Products");

            migrationBuilder.DropForeignKey(
                name: "FK_StockAdjustments_ManagerApprovals_ManagerApprovalId",
                table: "StockAdjustments");

            migrationBuilder.DropForeignKey(
                name: "FK_StockAdjustments_Users_ApprovedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_ApprovedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_ManagerApprovalId",
                table: "StockAdjustments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SizeGroups_System",
                table: "SizeGroups");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProductVariants_CostPrice_NotNegative",
                table: "ProductVariants");

            migrationBuilder.DropIndex(
                name: "IX_Products_SupplierId",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_MinimumSalePrice",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_MinimumSalePrice_NotNegative",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_PurchaseCost_NotNegative",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_ReorderLevel",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_WholesalePrice_NotNegative",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProductImages_ThumbnailSize",
                table: "ProductImages");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "ManagerApprovalId",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "System",
                table: "SizeGroups");

            migrationBuilder.DropColumn(
                name: "CostPrice",
                table: "ProductVariants");

            migrationBuilder.DropColumn(
                name: "Width",
                table: "ProductVariants");

            migrationBuilder.DropColumn(
                name: "MinimumSalePrice",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "PurchaseCost",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ReorderLevel",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "SupplierId",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "WholesalePrice",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ThumbnailData",
                table: "ProductImages");
        }
    }
}

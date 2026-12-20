using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class Promotions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Promotions_Branches_BranchId",
                table: "Promotions");

            migrationBuilder.DropForeignKey(
                name: "FK_Sales_Coupons_CouponId",
                table: "Sales");

            migrationBuilder.DropForeignKey(
                name: "FK_Sales_Promotions_PromotionId",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_Sales_CouponId",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_Sales_PromotionId",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_Promotions_BranchId",
                table: "Promotions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Promotions_MinimumBillAmount_NotNegative",
                table: "Promotions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Promotions_Scope",
                table: "Promotions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Coupons_Dates",
                table: "Coupons");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Coupons_DiscountType",
                table: "Coupons");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Coupons_DiscountValue_NotNegative",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "CouponId",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "PromotionId",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "ScopeTargetId",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "DiscountType",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "DiscountValue",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "EndsOn",
                table: "Coupons");

            migrationBuilder.DropColumn(
                name: "StartsOn",
                table: "Coupons");

            migrationBuilder.RenameColumn(
                name: "Scope",
                table: "Promotions",
                newName: "Type");

            migrationBuilder.RenameColumn(
                name: "MinimumBillAmount",
                table: "Promotions",
                newName: "MinimumAmount");

            migrationBuilder.AddColumn<decimal>(
                name: "PromotionDiscount",
                table: "Sales",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "PromotionAmount",
                table: "SaleLines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "BelowMinimumApproved",
                table: "Promotions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "BuyQuantity",
                table: "Promotions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "Combines",
                table: "Promotions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CustomerCategory",
                table: "Promotions",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "GetQuantity",
                table: "Promotions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "MaxUses",
                table: "Promotions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxUsesPerCustomer",
                table: "Promotions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MembersOnly",
                table: "Promotions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "MinimumQuantity",
                table: "Promotions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "Promotions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Prices",
                table: "Promotions",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Priority",
                table: "Promotions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TimesUsed",
                table: "Promotions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "WithMembership",
                table: "Promotions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<Guid>(
                name: "PromotionId",
                table: "Coupons",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "CollectionArticles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CollectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CollectionArticles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CollectionArticles_Collections_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "Collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CollectionArticles_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PromotionTargets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PromotionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PromotionTargets", x => x.Id);
                    table.CheckConstraint("CK_PromotionTargets_Kind", "\"Kind\" IN ('Article', 'Category', 'Brand', 'Collection', 'Colour', 'Size')");
                    table.ForeignKey(
                        name: "FK_PromotionTargets_Promotions_PromotionId",
                        column: x => x.PromotionId,
                        principalTable: "Promotions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SalePromotions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SaleId = table.Column<Guid>(type: "uuid", nullable: false),
                    SaleLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    PromotionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CouponId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Pieces = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePromotions", x => x.Id);
                    table.CheckConstraint("CK_SalePromotions_Amount", "\"Amount\" > 0 AND \"Pieces\" > 0");
                    table.CheckConstraint("CK_SalePromotions_Amount_NotNegative", "\"Amount\" >= 0");
                    table.CheckConstraint("CK_SalePromotions_Coupon", "\"CouponId\" IS NULL OR \"PromotionId\" IS NOT NULL");
                    table.CheckConstraint("CK_SalePromotions_LineNumber", "\"LineNumber\" >= 1");
                    table.ForeignKey(
                        name: "FK_SalePromotions_Coupons_CouponId",
                        column: x => x.CouponId,
                        principalTable: "Coupons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalePromotions_Promotions_PromotionId",
                        column: x => x.PromotionId,
                        principalTable: "Promotions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalePromotions_SaleLines_SaleLineId",
                        column: x => x.SaleLineId,
                        principalTable: "SaleLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalePromotions_Sales_SaleId",
                        column: x => x.SaleId,
                        principalTable: "Sales",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sales_PromotionDiscount",
                table: "Sales",
                sql: "\"PromotionDiscount\" <= \"LineDiscountTotal\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sales_PromotionDiscount_NotNegative",
                table: "Sales",
                sql: "\"PromotionDiscount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLines_PromotionAmount",
                table: "SaleLines",
                sql: "\"PromotionAmount\" <= \"DiscountAmount\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLines_PromotionAmount_NotNegative",
                table: "SaleLines",
                sql: "\"PromotionAmount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Promotions_CustomerCategory",
                table: "Promotions",
                sql: "\"CustomerCategory\" IN ('Regular', 'Vip', 'Wholesale', 'Staff')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Promotions_MinimumAmount_NotNegative",
                table: "Promotions",
                sql: "\"MinimumAmount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Promotions_Prices",
                table: "Promotions",
                sql: "\"Prices\" IN ('Retail', 'Wholesale', 'Both')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Promotions_Quantities",
                table: "Promotions",
                sql: "\"BuyQuantity\" >= 1 AND \"GetQuantity\" >= 1 AND \"MinimumQuantity\" >= 1 AND \"Priority\" BETWEEN 1 AND 99");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Promotions_Type",
                table: "Promotions",
                sql: "\"Type\" IN ('Percentage', 'FixedAmount', 'Article', 'Category', 'Brand', 'SizeClearance', 'ColourClearance', 'BuyOneGetOne', 'BuyTwo', 'Bundle', 'MinimumBill', 'Membership', 'Coupon', 'Wholesale')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Promotions_Uses",
                table: "Promotions",
                sql: "\"TimesUsed\" >= 0 AND (\"MaxUses\" IS NULL OR \"TimesUsed\" <= \"MaxUses\") AND (\"MaxUsesPerCustomer\" IS NULL OR \"MaxUsesPerCustomer\" >= 1)");

            migrationBuilder.CreateIndex(
                name: "IX_CollectionArticles_CollectionId_ProductId",
                table: "CollectionArticles",
                columns: new[] { "CollectionId", "ProductId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CollectionArticles_ProductId",
                table: "CollectionArticles",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_PromotionTargets_PromotionId_Kind_TargetId",
                table: "PromotionTargets",
                columns: new[] { "PromotionId", "Kind", "TargetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalePromotions_CouponId",
                table: "SalePromotions",
                column: "CouponId");

            migrationBuilder.CreateIndex(
                name: "IX_SalePromotions_PromotionId",
                table: "SalePromotions",
                column: "PromotionId");

            migrationBuilder.CreateIndex(
                name: "IX_SalePromotions_SaleId_LineNumber",
                table: "SalePromotions",
                columns: new[] { "SaleId", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalePromotions_SaleLineId",
                table: "SalePromotions",
                column: "SaleLineId");

            migrationBuilder.CreateLockedLineTriggers("SalePromotions", "SaleId", "Sales", IntegrityRules.LockedDocumentStatuses);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CollectionArticles");

            migrationBuilder.DropTable(
                name: "PromotionTargets");

            migrationBuilder.DropTable(
                name: "SalePromotions");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS apex_salepromotions_parent_locked();");

            // Offers of the new kinds do not fit the old tables.
            migrationBuilder.Sql("DELETE FROM \"Coupons\";");
            migrationBuilder.Sql("DELETE FROM \"Promotions\";");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sales_PromotionDiscount",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sales_PromotionDiscount_NotNegative",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_PromotionAmount",
                table: "SaleLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_PromotionAmount_NotNegative",
                table: "SaleLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Promotions_CustomerCategory",
                table: "Promotions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Promotions_MinimumAmount_NotNegative",
                table: "Promotions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Promotions_Prices",
                table: "Promotions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Promotions_Quantities",
                table: "Promotions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Promotions_Type",
                table: "Promotions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Promotions_Uses",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "PromotionDiscount",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "PromotionAmount",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "BelowMinimumApproved",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "BuyQuantity",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "Combines",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "CustomerCategory",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "GetQuantity",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "MaxUses",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "MaxUsesPerCustomer",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "MembersOnly",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "MinimumQuantity",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "Prices",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "TimesUsed",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "WithMembership",
                table: "Promotions");

            migrationBuilder.RenameColumn(
                name: "Type",
                table: "Promotions",
                newName: "Scope");

            migrationBuilder.RenameColumn(
                name: "MinimumAmount",
                table: "Promotions",
                newName: "MinimumBillAmount");

            migrationBuilder.AddColumn<Guid>(
                name: "CouponId",
                table: "Sales",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PromotionId",
                table: "Sales",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                table: "Promotions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ScopeTargetId",
                table: "Promotions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "PromotionId",
                table: "Coupons",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "DiscountType",
                table: "Coupons",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountValue",
                table: "Coupons",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateOnly>(
                name: "EndsOn",
                table: "Coupons",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<DateOnly>(
                name: "StartsOn",
                table: "Coupons",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.CreateIndex(
                name: "IX_Sales_CouponId",
                table: "Sales",
                column: "CouponId");

            migrationBuilder.CreateIndex(
                name: "IX_Sales_PromotionId",
                table: "Sales",
                column: "PromotionId");

            migrationBuilder.CreateIndex(
                name: "IX_Promotions_BranchId",
                table: "Promotions",
                column: "BranchId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Promotions_MinimumBillAmount_NotNegative",
                table: "Promotions",
                sql: "\"MinimumBillAmount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Promotions_Scope",
                table: "Promotions",
                sql: "(\"Scope\" = 'WholeBill') = (\"ScopeTargetId\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Coupons_Dates",
                table: "Coupons",
                sql: "\"EndsOn\" >= \"StartsOn\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Coupons_DiscountType",
                table: "Coupons",
                sql: "\"DiscountType\" IN ('Percentage', 'FixedAmount')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Coupons_DiscountValue_NotNegative",
                table: "Coupons",
                sql: "\"DiscountValue\" >= 0");

            migrationBuilder.AddForeignKey(
                name: "FK_Promotions_Branches_BranchId",
                table: "Promotions",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Sales_Coupons_CouponId",
                table: "Sales",
                column: "CouponId",
                principalTable: "Coupons",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Sales_Promotions_PromotionId",
                table: "Sales",
                column: "PromotionId",
                principalTable: "Promotions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}

using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    /// <summary>The history of printed shoe box labels (Prompt 20).</summary>
    public partial class LabelPrintHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LabelPrintJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UserName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PrintedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Source = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Reference = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Layout = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Printer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Labels = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabelPrintJobs", x => x.Id);
                    table.CheckConstraint("CK_LabelPrintJobs_Labels", "\"Labels\" >= 1");
                    table.CheckConstraint("CK_LabelPrintJobs_Source", "\"Source\" IN ('Manual', 'Article', 'Variant', 'GoodsReceipt', 'Reprint')");
                    table.ForeignKey(
                        name: "FK_LabelPrintJobs_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LabelPrintJobs_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LabelPrintLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LabelPrintJobId = table.Column<Guid>(type: "uuid", nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false),
                    ProductVariantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArticleNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ProductName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Size = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Colour = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Barcode = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: true),
                    Copies = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabelPrintLines", x => x.Id);
                    table.CheckConstraint("CK_LabelPrintLines_Copies", "\"Copies\" BETWEEN 1 AND 999");
                    table.CheckConstraint("CK_LabelPrintLines_LineNumber", "\"LineNumber\" >= 1");
                    table.CheckConstraint("CK_LabelPrintLines_Price_NotNegative", "\"Price\" >= 0");
                    table.ForeignKey(
                        name: "FK_LabelPrintLines_LabelPrintJobs_LabelPrintJobId",
                        column: x => x.LabelPrintJobId,
                        principalTable: "LabelPrintJobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LabelPrintLines_ProductVariants_ProductVariantId",
                        column: x => x.ProductVariantId,
                        principalTable: "ProductVariants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LabelPrintJobs_BranchId",
                table: "LabelPrintJobs",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_LabelPrintJobs_PrintedAtUtc",
                table: "LabelPrintJobs",
                column: "PrintedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_LabelPrintJobs_UserId",
                table: "LabelPrintJobs",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_LabelPrintLines_LabelPrintJobId_LineNumber",
                table: "LabelPrintLines",
                columns: new[] { "LabelPrintJobId", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LabelPrintLines_ProductVariantId",
                table: "LabelPrintLines",
                column: "ProductVariantId");

            // What was printed, and when, is never changed afterwards.
            migrationBuilder.CreateAppendOnlyTriggers("LabelPrintJobs");
            migrationBuilder.CreateAppendOnlyTriggers("LabelPrintLines");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LabelPrintLines");

            migrationBuilder.DropTable(
                name: "LabelPrintJobs");
        }
    }
}

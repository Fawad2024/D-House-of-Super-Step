using Apex.SolePOS.Persistence.Integrity;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class PakistanTax : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines");

            migrationBuilder.AddColumn<bool>(
                name: "IsExempt",
                table: "TaxCategories",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "DiscountTax",
                table: "Sales",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "AfterDiscount");

            migrationBuilder.AddColumn<string>(
                name: "TaxRounding",
                table: "Sales",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "PerLine");

            migrationBuilder.AddColumn<Guid>(
                name: "TaxCategoryId",
                table: "SaleLines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TaxExempt",
                table: "SaleLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "TaxIncluded",
                table: "SaleLines",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "FbrSubmissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentNumber = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Tax = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    QueuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FbrInvoiceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AcceptedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FbrSubmissions", x => x.Id);
                    table.CheckConstraint("CK_FbrSubmissions_Accepted", "(\"Status\" = 'Accepted') = (\"FbrInvoiceNumber\" IS NOT NULL)");
                    table.CheckConstraint("CK_FbrSubmissions_Amount_NotNegative", "\"Amount\" >= 0");
                    table.CheckConstraint("CK_FbrSubmissions_Attempts", "\"Attempts\" >= 0");
                    table.CheckConstraint("CK_FbrSubmissions_Kind", "\"Kind\" IN ('Sale', 'Return')");
                    table.CheckConstraint("CK_FbrSubmissions_Status", "\"Status\" IN ('Waiting', 'Accepted', 'Rejected')");
                    table.CheckConstraint("CK_FbrSubmissions_Tax_NotNegative", "\"Tax\" >= 0");
                    table.ForeignKey(
                        name: "FK_FbrSubmissions_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TaxCategoryRates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TaxCategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    RatePercent = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaxCategoryRates", x => x.Id);
                    table.CheckConstraint("CK_TaxCategoryRates_RatePercent_NotNegative", "\"RatePercent\" >= 0");
                    table.ForeignKey(
                        name: "FK_TaxCategoryRates_TaxCategories_TaxCategoryId",
                        column: x => x.TaxCategoryId,
                        principalTable: "TaxCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TaxCategoryRates_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FbrSubmissionAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FbrSubmissionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    AttemptedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FbrSubmissionAttempts", x => x.Id);
                    table.CheckConstraint("CK_FbrSubmissionAttempts_Number", "\"Number\" >= 1");
                    table.CheckConstraint("CK_FbrSubmissionAttempts_Outcome", "\"Outcome\" IN ('Accepted', 'WillRetry', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_FbrSubmissionAttempts_FbrSubmissions_FbrSubmissionId",
                        column: x => x.FbrSubmissionId,
                        principalTable: "FbrSubmissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sales_DiscountTax",
                table: "Sales",
                sql: "\"DiscountTax\" IN ('AfterDiscount', 'OnFullPrice')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sales_TaxRounding",
                table: "Sales",
                sql: "\"TaxRounding\" IN ('PerLine', 'PerBill')");

            migrationBuilder.CreateIndex(
                name: "IX_SaleLines_TaxCategoryId",
                table: "SaleLines",
                column: "TaxCategoryId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines",
                sql: "\"NetAmount\" = \"GrossAmount\" - \"DiscountAmount\" - \"BillDiscountShare\" + CASE WHEN \"TaxIncluded\" THEN 0 ELSE \"TaxAmount\" END");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLines_Tax",
                table: "SaleLines",
                sql: "\"TaxAmount\" <= \"NetAmount\" AND (\"TaxExempt\" = FALSE OR \"TaxAmount\" = 0)");

            migrationBuilder.CreateIndex(
                name: "IX_FbrSubmissionAttempts_AttemptedAtUtc",
                table: "FbrSubmissionAttempts",
                column: "AttemptedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_FbrSubmissionAttempts_FbrSubmissionId_Number",
                table: "FbrSubmissionAttempts",
                columns: new[] { "FbrSubmissionId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FbrSubmissions_BranchId",
                table: "FbrSubmissions",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_FbrSubmissions_FbrInvoiceNumber",
                table: "FbrSubmissions",
                column: "FbrInvoiceNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FbrSubmissions_Kind_DocumentId",
                table: "FbrSubmissions",
                columns: new[] { "Kind", "DocumentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FbrSubmissions_QueuedAtUtc",
                table: "FbrSubmissions",
                column: "QueuedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_FbrSubmissions_Status_NextAttemptAtUtc",
                table: "FbrSubmissions",
                columns: new[] { "Status", "NextAttemptAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TaxCategoryRates_CreatedByUserId",
                table: "TaxCategoryRates",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TaxCategoryRates_TaxCategoryId_EffectiveFrom",
                table: "TaxCategoryRates",
                columns: new[] { "TaxCategoryId", "EffectiveFrom" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleLines_TaxCategories_TaxCategoryId",
                table: "SaleLines",
                column: "TaxCategoryId",
                principalTable: "TaxCategories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // History of tax rates and of FBR attempts: written once, never changed.
            migrationBuilder.CreateAppendOnlyTriggers("TaxCategoryRates");
            migrationBuilder.CreateAppendOnlyTriggers("FbrSubmissionAttempts");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SaleLines_TaxCategories_TaxCategoryId",
                table: "SaleLines");

            migrationBuilder.DropTable(
                name: "FbrSubmissionAttempts");

            migrationBuilder.DropTable(
                name: "TaxCategoryRates");

            migrationBuilder.DropTable(
                name: "FbrSubmissions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sales_DiscountTax",
                table: "Sales");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sales_TaxRounding",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_SaleLines_TaxCategoryId",
                table: "SaleLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLines_Tax",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "IsExempt",
                table: "TaxCategories");

            migrationBuilder.DropColumn(
                name: "DiscountTax",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "TaxRounding",
                table: "Sales");

            migrationBuilder.DropColumn(
                name: "TaxCategoryId",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "TaxExempt",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "TaxIncluded",
                table: "SaleLines");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLines_NetAmount",
                table: "SaleLines",
                sql: "\"NetAmount\" = \"GrossAmount\" - \"DiscountAmount\" - \"BillDiscountShare\"");
        }
    }
}

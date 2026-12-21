using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <inheritdoc />
    /// <summary>The shop's details at the time of each sale, return and payment, for receipts printed again later (Prompt 19).</summary>
    public partial class ReceiptSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReceiptSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    DocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    BranchId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ShopName = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    BranchName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Address = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Phone = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    WhatsApp = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    Email = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    TaxNumber = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    SalesTaxNumber = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    ExchangePolicy = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ReceiptFooter = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReceiptSnapshots", x => x.Id);
                    table.CheckConstraint("CK_ReceiptSnapshots_Kind", "\"Kind\" IN ('Sale', 'Return', 'CustomerPayment', 'SupplierPayment')");
                    table.ForeignKey(
                        name: "FK_ReceiptSnapshots_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptSnapshots_BranchId",
                table: "ReceiptSnapshots",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptSnapshots_Kind_DocumentId",
                table: "ReceiptSnapshots",
                columns: new[] { "Kind", "DocumentId" },
                unique: true);

            // The shop's details printed on a receipt never change after the document is posted.
            migrationBuilder.CreateAppendOnlyTriggers("ReceiptSnapshots");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReceiptSnapshots");
        }
    }
}

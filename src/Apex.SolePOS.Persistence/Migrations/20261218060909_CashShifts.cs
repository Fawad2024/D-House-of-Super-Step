using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CashShifts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite rebuilds the shifts and cash movements below, which drops their triggers; dropping them first keeps
            // the rebuild simple. CashShiftsTriggers creates them again, with those of the new count tables.
            migrationBuilder.DropTrigger("CashierShifts", IntegrityRules.LockedNoUpdate("CashierShifts"));
            migrationBuilder.DropTrigger("CashierShifts", IntegrityRules.LockedNoDelete("CashierShifts"));
            migrationBuilder.DropTrigger("CashMovements", IntegrityRules.NoUpdate("CashMovements"));
            migrationBuilder.DropTrigger("CashMovements", IntegrityRules.NoDelete("CashMovements"));

            migrationBuilder.DropCheckConstraint(
                name: "CK_CashMovements_Type",
                table: "CashMovements");

            migrationBuilder.DropIndex(
                name: "IX_CashierShifts_CashierUserId",
                table: "CashierShifts");

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovalId",
                table: "CashMovements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reference",
                table: "CashMovements",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovalId",
                table: "CashierShifts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "OpeningDifference",
                table: "CashierShifts",
                type: "INTEGER",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OpeningNotes",
                table: "CashierShifts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PreviousShiftId",
                table: "CashierShifts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CashCounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CashierShiftId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Purpose = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    CountedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OtherAmount = table.Column<long>(type: "INTEGER", precision: 18, scale: 2, nullable: false),
                    Total = table.Column<long>(type: "INTEGER", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashCounts", x => x.Id);
                    table.CheckConstraint("CK_CashCounts_OtherAmount_NotNegative", "\"OtherAmount\" >= 0");
                    table.CheckConstraint("CK_CashCounts_Purpose", "\"Purpose\" IN ('Opening', 'Closing')");
                    table.CheckConstraint("CK_CashCounts_Total_NotNegative", "\"Total\" >= 0");
                    table.ForeignKey(
                        name: "FK_CashCounts_CashierShifts_CashierShiftId",
                        column: x => x.CashierShiftId,
                        principalTable: "CashierShifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CashCounts_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CashCountLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CashCountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Denomination = table.Column<long>(type: "INTEGER", precision: 18, scale: 2, nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    Amount = table.Column<long>(type: "INTEGER", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashCountLines", x => x.Id);
                    table.CheckConstraint("CK_CashCountLines_Amount_NotNegative", "\"Amount\" >= 0");
                    table.CheckConstraint("CK_CashCountLines_Denomination", "\"Denomination\" > 0");
                    table.CheckConstraint("CK_CashCountLines_Denomination_NotNegative", "\"Denomination\" >= 0");
                    table.CheckConstraint("CK_CashCountLines_Quantity", "\"Quantity\" > 0");
                    table.ForeignKey(
                        name: "FK_CashCountLines_CashCounts_CashCountId",
                        column: x => x.CashCountId,
                        principalTable: "CashCounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_CashDrawerSource",
                table: "JournalEntries",
                columns: new[] { "SourceDocumentType", "SourceDocumentId" },
                unique: true,
                filter: "\"SourceDocumentType\" = 'CashierShift'");

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_ApprovalId",
                table: "CashMovements",
                column: "ApprovalId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CashMovements_Type",
                table: "CashMovements",
                sql: "\"Type\" IN ('Deposit', 'Withdrawal', 'Receipt', 'Expense', 'PettyCash', 'BankDeposit')");

            migrationBuilder.CreateIndex(
                name: "IX_CashierShifts_ApprovalId",
                table: "CashierShifts",
                column: "ApprovalId");

            migrationBuilder.CreateIndex(
                name: "IX_CashierShifts_CashierUserId_BusinessDate",
                table: "CashierShifts",
                columns: new[] { "CashierUserId", "BusinessDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CashierShifts_PreviousShiftId",
                table: "CashierShifts",
                column: "PreviousShiftId",
                unique: true,
                filter: "\"PreviousShiftId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CashCountLines_CashCountId_Denomination",
                table: "CashCountLines",
                columns: new[] { "CashCountId", "Denomination" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CashCounts_CashierShiftId_Purpose",
                table: "CashCounts",
                columns: new[] { "CashierShiftId", "Purpose" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CashCounts_UserId",
                table: "CashCounts",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_CashierShifts_CashierShifts_PreviousShiftId",
                table: "CashierShifts",
                column: "PreviousShiftId",
                principalTable: "CashierShifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CashierShifts_ManagerApprovals_ApprovalId",
                table: "CashierShifts",
                column: "ApprovalId",
                principalTable: "ManagerApprovals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CashMovements_ManagerApprovals_ApprovalId",
                table: "CashMovements",
                column: "ApprovalId",
                principalTable: "ManagerApprovals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Older versions know only the first three kinds of cash movement (and never recorded any): the entries of this
            // version are taken out so the old check can be restored. CashShiftsTriggers.Down dropped their triggers.
            migrationBuilder.Sql("DELETE FROM \"CashMovements\";");

            migrationBuilder.DropForeignKey(
                name: "FK_CashierShifts_CashierShifts_PreviousShiftId",
                table: "CashierShifts");

            migrationBuilder.DropForeignKey(
                name: "FK_CashierShifts_ManagerApprovals_ApprovalId",
                table: "CashierShifts");

            migrationBuilder.DropForeignKey(
                name: "FK_CashMovements_ManagerApprovals_ApprovalId",
                table: "CashMovements");

            migrationBuilder.DropTable(
                name: "CashCountLines");

            migrationBuilder.DropTable(
                name: "CashCounts");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_CashDrawerSource",
                table: "JournalEntries");

            migrationBuilder.DropIndex(
                name: "IX_CashMovements_ApprovalId",
                table: "CashMovements");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CashMovements_Type",
                table: "CashMovements");

            migrationBuilder.DropIndex(
                name: "IX_CashierShifts_ApprovalId",
                table: "CashierShifts");

            migrationBuilder.DropIndex(
                name: "IX_CashierShifts_CashierUserId_BusinessDate",
                table: "CashierShifts");

            migrationBuilder.DropIndex(
                name: "IX_CashierShifts_PreviousShiftId",
                table: "CashierShifts");

            migrationBuilder.DropColumn(
                name: "ApprovalId",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "Reference",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "ApprovalId",
                table: "CashierShifts");

            migrationBuilder.DropColumn(
                name: "OpeningDifference",
                table: "CashierShifts");

            migrationBuilder.DropColumn(
                name: "OpeningNotes",
                table: "CashierShifts");

            migrationBuilder.DropColumn(
                name: "PreviousShiftId",
                table: "CashierShifts");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CashMovements_Type",
                table: "CashMovements",
                sql: "\"Type\" IN ('PayIn', 'PayOut', 'Drop')");

            migrationBuilder.CreateIndex(
                name: "IX_CashierShifts_CashierUserId",
                table: "CashierShifts",
                column: "CashierUserId");
        }
    }
}

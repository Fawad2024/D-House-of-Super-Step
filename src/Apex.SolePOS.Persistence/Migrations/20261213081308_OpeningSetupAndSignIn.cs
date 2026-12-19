using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OpeningSetupAndSignIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PinHash",
                table: "Users",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PinSetAtUtc",
                table: "Users",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RecoveryKeyCreatedAtUtc",
                table: "Users",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecoveryKeyHash",
                table: "Users",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "BusinessProfiles",
                type: "TEXT",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExchangePolicy",
                table: "BusinessProfiles",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FinancialYearStartMonth",
                table: "BusinessProfiles",
                type: "INTEGER",
                nullable: false,
                defaultValue: 7);

            migrationBuilder.AddColumn<string>(
                name: "InvoicePrefix",
                table: "BusinessProfiles",
                type: "TEXT",
                maxLength: 10,
                nullable: false,
                defaultValue: "DH-");

            migrationBuilder.AddColumn<string>(
                name: "SalesTaxNumber",
                table: "BusinessProfiles",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TaxStatus",
                table: "BusinessProfiles",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRegistered");

            // A profile from version 1.0 setup that already holds an NTN is income-tax registered.
            migrationBuilder.Sql("UPDATE \"BusinessProfiles\" SET \"TaxStatus\" = 'IncomeTax' WHERE \"TaxNumber\" IS NOT NULL AND trim(\"TaxNumber\") <> '';");

            migrationBuilder.AddColumn<string>(
                name: "WhatsApp",
                table: "BusinessProfiles",
                type: "TEXT",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BankAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    BankName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AccountTitle = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    AccountNumber = table.Column<string>(type: "TEXT", maxLength: 34, nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BusinessLogos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Data = table.Column<byte[]>(type: "BLOB", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessLogos", x => x.Id);
                    table.CheckConstraint("CK_BusinessLogos_ContentType", "\"ContentType\" IN ('image/png', 'image/jpeg')");
                    table.CheckConstraint("CK_BusinessLogos_SingleRow", "\"Id\" = '00000000-0000-0000-0000-000000000001'");
                    table.CheckConstraint("CK_BusinessLogos_Size", "length(\"Data\") BETWEEN 1 AND 2097152");
                });

            migrationBuilder.CreateTable(
                name: "Warehouses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Warehouses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OpeningBalances",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    BankAccountId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 4, nullable: false),
                    AsOfDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpeningBalances", x => x.Id);
                    table.CheckConstraint("CK_OpeningBalances_Amount", "CAST(\"Amount\" AS REAL) >= 0");
                    table.CheckConstraint("CK_OpeningBalances_BankAccount", "(\"Kind\" = 'Bank' AND \"BankAccountId\" IS NOT NULL) OR (\"Kind\" = 'Cash' AND \"BankAccountId\" IS NULL)");
                    table.CheckConstraint("CK_OpeningBalances_Kind", "\"Kind\" IN ('Cash', 'Bank')");
                    table.ForeignKey(
                        name: "FK_OpeningBalances_BankAccounts_BankAccountId",
                        column: x => x.BankAccountId,
                        principalTable: "BankAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OpeningBalances_Users_RecordedByUserId",
                        column: x => x.RecordedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_BusinessProfiles_FinancialYearStartMonth",
                table: "BusinessProfiles",
                sql: "\"FinancialYearStartMonth\" BETWEEN 1 AND 12");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BusinessProfiles_TaxStatus",
                table: "BusinessProfiles",
                sql: "\"TaxStatus\" IN ('NotRegistered', 'IncomeTax', 'SalesTax')");

            migrationBuilder.CreateIndex(
                name: "IX_BankAccounts_AccountNumber",
                table: "BankAccounts",
                column: "AccountNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpeningBalances_BankAccountId",
                table: "OpeningBalances",
                column: "BankAccountId",
                unique: true,
                filter: "\"BankAccountId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OpeningBalances_RecordedByUserId",
                table: "OpeningBalances",
                column: "RecordedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OpeningBalances_SingleCash",
                table: "OpeningBalances",
                column: "Kind",
                unique: true,
                filter: "\"Kind\" = 'Cash'");

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_NormalizedName",
                table: "Warehouses",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_SingleDefault",
                table: "Warehouses",
                column: "IsDefault",
                unique: true,
                filter: "\"IsDefault\" = 1");

            // Opening balances are posted financial records: the database rejects updates and deletes.
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_OpeningBalances_NoUpdate" BEFORE UPDATE ON "OpeningBalances"
                BEGIN
                    SELECT RAISE(ABORT, 'OpeningBalances is append-only: rows cannot be updated.');
                END;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_OpeningBalances_NoDelete" BEFORE DELETE ON "OpeningBalances"
                BEGIN
                    SELECT RAISE(ABORT, 'OpeningBalances is append-only: rows cannot be deleted.');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_OpeningBalances_NoUpdate\";");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_OpeningBalances_NoDelete\";");

            migrationBuilder.DropTable(
                name: "BusinessLogos");

            migrationBuilder.DropTable(
                name: "OpeningBalances");

            migrationBuilder.DropTable(
                name: "Warehouses");

            migrationBuilder.DropTable(
                name: "BankAccounts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BusinessProfiles_FinancialYearStartMonth",
                table: "BusinessProfiles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BusinessProfiles_TaxStatus",
                table: "BusinessProfiles");

            migrationBuilder.DropColumn(
                name: "PinHash",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "PinSetAtUtc",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "RecoveryKeyCreatedAtUtc",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "RecoveryKeyHash",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "BusinessProfiles");

            migrationBuilder.DropColumn(
                name: "ExchangePolicy",
                table: "BusinessProfiles");

            migrationBuilder.DropColumn(
                name: "FinancialYearStartMonth",
                table: "BusinessProfiles");

            migrationBuilder.DropColumn(
                name: "InvoicePrefix",
                table: "BusinessProfiles");

            migrationBuilder.DropColumn(
                name: "SalesTaxNumber",
                table: "BusinessProfiles");

            migrationBuilder.DropColumn(
                name: "TaxStatus",
                table: "BusinessProfiles");

            migrationBuilder.DropColumn(
                name: "WhatsApp",
                table: "BusinessProfiles");
        }
    }
}

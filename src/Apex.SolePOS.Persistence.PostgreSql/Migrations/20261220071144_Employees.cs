using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class Employees : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CommissionRules_Brands_BrandId",
                table: "CommissionRules");

            migrationBuilder.DropForeignKey(
                name: "FK_CommissionRules_Categories_CategoryId",
                table: "CommissionRules");

            migrationBuilder.DropForeignKey(
                name: "FK_CommissionRules_Employees_EmployeeId",
                table: "CommissionRules");

            migrationBuilder.DropIndex(
                name: "IX_SalesTargets_EmployeeId",
                table: "SalesTargets");

            migrationBuilder.DropIndex(
                name: "IX_CommissionTransactions_SaleLineId",
                table: "CommissionTransactions");

            migrationBuilder.DropIndex(
                name: "IX_CommissionRules_BrandId",
                table: "CommissionRules");

            migrationBuilder.DropIndex(
                name: "IX_CommissionRules_CategoryId",
                table: "CommissionRules");

            migrationBuilder.DropIndex(
                name: "IX_CommissionRules_EmployeeId",
                table: "CommissionRules");

            migrationBuilder.DropIndex(
                name: "IX_CommissionRules_OrganizationId",
                table: "CommissionRules");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CommissionRules_Dates",
                table: "CommissionRules");

            migrationBuilder.DropColumn(
                name: "BrandId",
                table: "CommissionRules");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                table: "CommissionRules");

            migrationBuilder.DropColumn(
                name: "EmployeeId",
                table: "CommissionRules");

            migrationBuilder.DropColumn(
                name: "EndsOn",
                table: "CommissionRules");

            migrationBuilder.DropColumn(
                name: "StartsOn",
                table: "CommissionRules");

            migrationBuilder.AddColumn<Guid>(
                name: "CommissionRuleId",
                table: "Employees",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "Employees",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Permanent");

            migrationBuilder.AddColumn<Guid>(
                name: "EmployeePayId",
                table: "CommissionTransactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "CommissionTransactions",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Correction");

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "CommissionTransactions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Pieces",
                table: "CommissionTransactions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "SaleReturnLineId",
                table: "CommissionTransactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "CommissionTransactions",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "NormalizedName",
                table: "CommissionRules",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "TargetBonus",
                table: "CommissionRules",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "CommissionRuleCategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CommissionRuleId = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Basis = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Rate = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommissionRuleCategories", x => x.Id);
                    table.CheckConstraint("CK_CommissionRuleCategories_Basis", "\"Basis\" IN ('PercentOfSales', 'FixedPerPiece')");
                    table.CheckConstraint("CK_CommissionRuleCategories_Rate_NotNegative", "\"Rate\" >= 0");
                    table.ForeignKey(
                        name: "FK_CommissionRuleCategories_Categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "Categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CommissionRuleCategories_CommissionRules_CommissionRuleId",
                        column: x => x.CommissionRuleId,
                        principalTable: "CommissionRules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmployeeLeaves",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    FirstDay = table.Column<DateOnly>(type: "date", nullable: false),
                    LastDay = table.Column<DateOnly>(type: "date", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    IsCancelled = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeLeaves", x => x.Id);
                    table.CheckConstraint("CK_EmployeeLeaves_Days", "\"LastDay\" >= \"FirstDay\"");
                    table.CheckConstraint("CK_EmployeeLeaves_Kind", "\"Kind\" IN ('Casual', 'Sick', 'Annual', 'Unpaid')");
                    table.ForeignKey(
                        name: "FK_EmployeeLeaves_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EmployeePays",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    BasicSalary = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Additions = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Deductions = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExpenseId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReversesPayId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeePays", x => x.Id);
                    table.CheckConstraint("CK_EmployeePays_Additions_NotNegative", "\"Additions\" >= 0");
                    table.CheckConstraint("CK_EmployeePays_Amount_NotNegative", "\"Amount\" >= 0");
                    table.CheckConstraint("CK_EmployeePays_BasicSalary_NotNegative", "\"BasicSalary\" >= 0");
                    table.CheckConstraint("CK_EmployeePays_Deductions_NotNegative", "\"Deductions\" >= 0");
                    table.CheckConstraint("CK_EmployeePays_Kind", "\"Kind\" IN ('Salary', 'Commission')");
                    table.ForeignKey(
                        name: "FK_EmployeePays_EmployeePays_ReversesPayId",
                        column: x => x.ReversesPayId,
                        principalTable: "EmployeePays",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeePays_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeePays_Expenses_ExpenseId",
                        column: x => x.ExpenseId,
                        principalTable: "Expenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeePays_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalesTargets_EmployeeId_PeriodStart",
                table: "SalesTargets",
                columns: new[] { "EmployeeId", "PeriodStart" },
                unique: true,
                filter: "\"EmployeeId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_CommissionRuleId",
                table: "Employees",
                column: "CommissionRuleId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Employees_Status",
                table: "Employees",
                sql: "\"Status\" IN ('Permanent', 'Probation', 'Contract', 'PartTime')");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionTransactions_EmployeePayId",
                table: "CommissionTransactions",
                column: "EmployeePayId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionTransactions_SaleLine_Earned",
                table: "CommissionTransactions",
                column: "SaleLineId",
                unique: true,
                filter: "\"SaleLineId\" IS NOT NULL AND \"SaleReturnLineId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionTransactions_SaleReturnLineId",
                table: "CommissionTransactions",
                column: "SaleReturnLineId",
                unique: true,
                filter: "\"SaleReturnLineId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionTransactions_UserId",
                table: "CommissionTransactions",
                column: "UserId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CommissionTransactions_Kind",
                table: "CommissionTransactions",
                sql: "\"Kind\" IN ('Sale', 'Return', 'TargetBonus', 'BonusReversed', 'Correction')");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionRules_OrganizationId_NormalizedName",
                table: "CommissionRules",
                columns: new[] { "OrganizationId", "NormalizedName" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_CommissionRules_TargetBonus_NotNegative",
                table: "CommissionRules",
                sql: "\"TargetBonus\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionRuleCategories_CategoryId",
                table: "CommissionRuleCategories",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionRuleCategories_CommissionRuleId_CategoryId",
                table: "CommissionRuleCategories",
                columns: new[] { "CommissionRuleId", "CategoryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeLeaves_EmployeeId_FirstDay",
                table: "EmployeeLeaves",
                columns: new[] { "EmployeeId", "FirstDay" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeePays_EmployeeId_Kind_Month_Attempt",
                table: "EmployeePays",
                columns: new[] { "EmployeeId", "Kind", "Month", "Attempt" },
                unique: true,
                filter: "\"ReversesPayId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeePays_ExpenseId",
                table: "EmployeePays",
                column: "ExpenseId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeePays_Month",
                table: "EmployeePays",
                column: "Month");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeePays_ReversesPayId",
                table: "EmployeePays",
                column: "ReversesPayId",
                unique: true,
                filter: "\"ReversesPayId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeePays_UserId",
                table: "EmployeePays",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_CommissionTransactions_EmployeePays_EmployeePayId",
                table: "CommissionTransactions",
                column: "EmployeePayId",
                principalTable: "EmployeePays",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CommissionTransactions_SaleReturnLines_SaleReturnLineId",
                table: "CommissionTransactions",
                column: "SaleReturnLineId",
                principalTable: "SaleReturnLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CommissionTransactions_Users_UserId",
                table: "CommissionTransactions",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Employees_CommissionRules_CommissionRuleId",
                table: "Employees",
                column: "CommissionRuleId",
                principalTable: "CommissionRules",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.CreateAppendOnlyTriggers("EmployeePays");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CommissionTransactions_EmployeePays_EmployeePayId",
                table: "CommissionTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_CommissionTransactions_SaleReturnLines_SaleReturnLineId",
                table: "CommissionTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_CommissionTransactions_Users_UserId",
                table: "CommissionTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_Employees_CommissionRules_CommissionRuleId",
                table: "Employees");

            migrationBuilder.DropTable(
                name: "CommissionRuleCategories");

            migrationBuilder.DropTable(
                name: "EmployeeLeaves");

            migrationBuilder.DropTable(
                name: "EmployeePays");

            migrationBuilder.DropIndex(
                name: "IX_SalesTargets_EmployeeId_PeriodStart",
                table: "SalesTargets");

            migrationBuilder.DropIndex(
                name: "IX_Employees_CommissionRuleId",
                table: "Employees");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Employees_Status",
                table: "Employees");

            migrationBuilder.DropIndex(
                name: "IX_CommissionTransactions_EmployeePayId",
                table: "CommissionTransactions");

            migrationBuilder.DropIndex(
                name: "IX_CommissionTransactions_SaleLine_Earned",
                table: "CommissionTransactions");

            migrationBuilder.DropIndex(
                name: "IX_CommissionTransactions_SaleReturnLineId",
                table: "CommissionTransactions");

            migrationBuilder.DropIndex(
                name: "IX_CommissionTransactions_UserId",
                table: "CommissionTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CommissionTransactions_Kind",
                table: "CommissionTransactions");

            migrationBuilder.DropIndex(
                name: "IX_CommissionRules_OrganizationId_NormalizedName",
                table: "CommissionRules");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CommissionRules_TargetBonus_NotNegative",
                table: "CommissionRules");

            migrationBuilder.DropColumn(
                name: "CommissionRuleId",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "EmployeePayId",
                table: "CommissionTransactions");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "CommissionTransactions");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "CommissionTransactions");

            migrationBuilder.DropColumn(
                name: "Pieces",
                table: "CommissionTransactions");

            migrationBuilder.DropColumn(
                name: "SaleReturnLineId",
                table: "CommissionTransactions");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "CommissionTransactions");

            migrationBuilder.DropColumn(
                name: "NormalizedName",
                table: "CommissionRules");

            migrationBuilder.DropColumn(
                name: "TargetBonus",
                table: "CommissionRules");

            migrationBuilder.AddColumn<Guid>(
                name: "BrandId",
                table: "CommissionRules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CategoryId",
                table: "CommissionRules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EmployeeId",
                table: "CommissionRules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "EndsOn",
                table: "CommissionRules",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "StartsOn",
                table: "CommissionRules",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.CreateIndex(
                name: "IX_SalesTargets_EmployeeId",
                table: "SalesTargets",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionTransactions_SaleLineId",
                table: "CommissionTransactions",
                column: "SaleLineId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionRules_BrandId",
                table: "CommissionRules",
                column: "BrandId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionRules_CategoryId",
                table: "CommissionRules",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionRules_EmployeeId",
                table: "CommissionRules",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionRules_OrganizationId",
                table: "CommissionRules",
                column: "OrganizationId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CommissionRules_Dates",
                table: "CommissionRules",
                sql: "\"EndsOn\" IS NULL OR \"EndsOn\" >= \"StartsOn\"");

            migrationBuilder.AddForeignKey(
                name: "FK_CommissionRules_Brands_BrandId",
                table: "CommissionRules",
                column: "BrandId",
                principalTable: "Brands",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CommissionRules_Categories_CategoryId",
                table: "CommissionRules",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CommissionRules_Employees_EmployeeId",
                table: "CommissionRules",
                column: "EmployeeId",
                principalTable: "Employees",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}

using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class Expenses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_BankAccounts_BankAccountId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_CashierShifts_CashierShiftId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_BankAccountId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_CashierShiftId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_ExpenseCategoryId",
                table: "Expenses");

            // Never used before this version: a different column, not the old one under a new name.
            migrationBuilder.DropColumn(
                name: "CashierShiftId",
                table: "Expenses");

            migrationBuilder.AddColumn<Guid>(
                name: "ReversesExpenseId",
                table: "Expenses",
                type: "uuid",
                nullable: true);

            // Never used before this version: a different column, not the old one under a new name.
            migrationBuilder.DropColumn(
                name: "BankAccountId",
                table: "Expenses");

            migrationBuilder.AddColumn<Guid>(
                name: "RecurringExpenseId",
                table: "Expenses",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "PaymentMethodId",
                table: "Expenses",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovalId",
                table: "Expenses",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "Expenses",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CashSource",
                table: "Expenses",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Expenses",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateOnly>(
                name: "DueDate",
                table: "Expenses",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EnteredByUserId",
                table: "Expenses",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<bool>(
                name: "PaidAtEntry",
                table: "Expenses",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "RecurringDueDate",
                table: "Expenses",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Privacy",
                table: "ExpenseCategories",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Normal");

            migrationBuilder.AddColumn<int>(
                name: "SortOrder",
                table: "ExpenseCategories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "ExpenseBudgets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpenseCategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseBudgets", x => x.Id);
                    table.CheckConstraint("CK_ExpenseBudgets_Amount_NotNegative", "\"Amount\" >= 0");
                    table.ForeignKey(
                        name: "FK_ExpenseBudgets_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpenseBudgets_ExpenseCategories_ExpenseCategoryId",
                        column: x => x.ExpenseCategoryId,
                        principalTable: "ExpenseCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpensePayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpenseId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PaymentMethodId = table.Column<Guid>(type: "uuid", nullable: false),
                    CashSource = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CashMovementId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovalId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpensePayments", x => x.Id);
                    table.CheckConstraint("CK_ExpensePayments_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_ExpensePayments_Amount_NotNegative", "\"Amount\" >= 0");
                    table.CheckConstraint("CK_ExpensePayments_CashSource", "\"CashSource\" IN ('Drawer', 'PettyCash', 'OwnersPocket')");
                    table.ForeignKey(
                        name: "FK_ExpensePayments_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpensePayments_CashMovements_CashMovementId",
                        column: x => x.CashMovementId,
                        principalTable: "CashMovements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpensePayments_Expenses_ExpenseId",
                        column: x => x.ExpenseId,
                        principalTable: "Expenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpensePayments_ManagerApprovals_ApprovalId",
                        column: x => x.ApprovalId,
                        principalTable: "ManagerApprovals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpensePayments_PaymentMethods_PaymentMethodId",
                        column: x => x.PaymentMethodId,
                        principalTable: "PaymentMethods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpensePayments_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OwnerTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PaymentMethodId = table.Column<Guid>(type: "uuid", nullable: false),
                    CashSource = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    JournalNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: false),
                    ReversesId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnerTransactions", x => x.Id);
                    table.CheckConstraint("CK_OwnerTransactions_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_OwnerTransactions_Amount_NotNegative", "\"Amount\" >= 0");
                    table.CheckConstraint("CK_OwnerTransactions_CashSource", "\"CashSource\" IN ('Drawer', 'PettyCash', 'OwnersPocket')");
                    table.CheckConstraint("CK_OwnerTransactions_Kind", "\"Kind\" IN ('Drawing', 'Contribution')");
                    table.ForeignKey(
                        name: "FK_OwnerTransactions_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OwnerTransactions_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OwnerTransactions_OwnerTransactions_ReversesId",
                        column: x => x.ReversesId,
                        principalTable: "OwnerTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OwnerTransactions_PaymentMethods_PaymentMethodId",
                        column: x => x.PaymentMethodId,
                        principalTable: "PaymentMethods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OwnerTransactions_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RecurringExpenses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpenseCategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Payee = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Frequency = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Handled = table.Column<int>(type: "integer", nullable: false),
                    NextDueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecurringExpenses", x => x.Id);
                    table.CheckConstraint("CK_RecurringExpenses_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_RecurringExpenses_Amount_NotNegative", "\"Amount\" >= 0");
                    table.CheckConstraint("CK_RecurringExpenses_Dates", "\"EndDate\" IS NULL OR \"EndDate\" >= \"StartDate\"");
                    table.CheckConstraint("CK_RecurringExpenses_Frequency", "\"Frequency\" IN ('Weekly', 'Monthly', 'Quarterly', 'Yearly')");
                    table.CheckConstraint("CK_RecurringExpenses_Handled", "\"Handled\" >= 0");
                    table.ForeignKey(
                        name: "FK_RecurringExpenses_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RecurringExpenses_ExpenseCategories_ExpenseCategoryId",
                        column: x => x.ExpenseCategoryId,
                        principalTable: "ExpenseCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_ApprovalId",
                table: "Expenses",
                column: "ApprovalId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_ApprovedByUserId",
                table: "Expenses",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_EnteredByUserId",
                table: "Expenses",
                column: "EnteredByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_ExpenseCategoryId_ExpenseDate",
                table: "Expenses",
                columns: new[] { "ExpenseCategoryId", "ExpenseDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_RecurringExpenseId_RecurringDueDate",
                table: "Expenses",
                columns: new[] { "RecurringExpenseId", "RecurringDueDate" },
                unique: true,
                filter: "\"RecurringExpenseId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_ReversesExpenseId",
                table: "Expenses",
                column: "ReversesExpenseId",
                unique: true,
                filter: "\"ReversesExpenseId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Expenses_CashSource",
                table: "Expenses",
                sql: "\"CashSource\" IN ('Drawer', 'PettyCash', 'OwnersPocket')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Expenses_PaymentMethod",
                table: "Expenses",
                sql: "\"PaidAtEntry\" = (\"PaymentMethodId\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Expenses_Recurring",
                table: "Expenses",
                sql: "(\"RecurringExpenseId\" IS NULL) = (\"RecurringDueDate\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ExpenseCategories_Privacy",
                table: "ExpenseCategories",
                sql: "\"Privacy\" IN ('Normal', 'Salary', 'Confidential')");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseBudgets_BranchId_ExpenseCategoryId_Month",
                table: "ExpenseBudgets",
                columns: new[] { "BranchId", "ExpenseCategoryId", "Month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseBudgets_ExpenseCategoryId",
                table: "ExpenseBudgets",
                column: "ExpenseCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpensePayments_AccountId",
                table: "ExpensePayments",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpensePayments_ApprovalId",
                table: "ExpensePayments",
                column: "ApprovalId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpensePayments_CashMovementId",
                table: "ExpensePayments",
                column: "CashMovementId",
                unique: true,
                filter: "\"CashMovementId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ExpensePayments_ExpenseId",
                table: "ExpensePayments",
                column: "ExpenseId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpensePayments_IdempotencyKey",
                table: "ExpensePayments",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpensePayments_PaidOn",
                table: "ExpensePayments",
                column: "PaidOn");

            migrationBuilder.CreateIndex(
                name: "IX_ExpensePayments_PaymentMethodId",
                table: "ExpensePayments",
                column: "PaymentMethodId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpensePayments_UserId",
                table: "ExpensePayments",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_OwnerTransactions_AccountId",
                table: "OwnerTransactions",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_OwnerTransactions_BranchId_Date",
                table: "OwnerTransactions",
                columns: new[] { "BranchId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_OwnerTransactions_IdempotencyKey",
                table: "OwnerTransactions",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OwnerTransactions_PaymentMethodId",
                table: "OwnerTransactions",
                column: "PaymentMethodId");

            migrationBuilder.CreateIndex(
                name: "IX_OwnerTransactions_ReversesId",
                table: "OwnerTransactions",
                column: "ReversesId",
                unique: true,
                filter: "\"ReversesId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OwnerTransactions_UserId",
                table: "OwnerTransactions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_RecurringExpenses_BranchId_IsActive_NextDueDate",
                table: "RecurringExpenses",
                columns: new[] { "BranchId", "IsActive", "NextDueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_RecurringExpenses_ExpenseCategoryId",
                table: "RecurringExpenses",
                column: "ExpenseCategoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_Expenses_ReversesExpenseId",
                table: "Expenses",
                column: "ReversesExpenseId",
                principalTable: "Expenses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_ManagerApprovals_ApprovalId",
                table: "Expenses",
                column: "ApprovalId",
                principalTable: "ManagerApprovals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_RecurringExpenses_RecurringExpenseId",
                table: "Expenses",
                column: "RecurringExpenseId",
                principalTable: "RecurringExpenses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_Users_ApprovedByUserId",
                table: "Expenses",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_Users_EnteredByUserId",
                table: "Expenses",
                column: "EnteredByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.CreateAppendOnlyTriggers("ExpensePayments");
            migrationBuilder.CreateAppendOnlyTriggers("OwnerTransactions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_Expenses_ReversesExpenseId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_ManagerApprovals_ApprovalId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_RecurringExpenses_RecurringExpenseId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_Users_ApprovedByUserId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_Users_EnteredByUserId",
                table: "Expenses");

            migrationBuilder.DropTable(
                name: "ExpenseBudgets");

            migrationBuilder.DropTable(
                name: "ExpensePayments");

            migrationBuilder.DropTable(
                name: "OwnerTransactions");

            migrationBuilder.DropTable(
                name: "RecurringExpenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_ApprovalId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_ApprovedByUserId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_EnteredByUserId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_ExpenseCategoryId_ExpenseDate",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_RecurringExpenseId_RecurringDueDate",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_ReversesExpenseId",
                table: "Expenses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Expenses_CashSource",
                table: "Expenses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Expenses_PaymentMethod",
                table: "Expenses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Expenses_Recurring",
                table: "Expenses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ExpenseCategories_Privacy",
                table: "ExpenseCategories");

            migrationBuilder.DropColumn(
                name: "ApprovalId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "CashSource",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "DueDate",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "EnteredByUserId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "PaidAtEntry",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "RecurringDueDate",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "Privacy",
                table: "ExpenseCategories");

            migrationBuilder.DropColumn(
                name: "SortOrder",
                table: "ExpenseCategories");

            migrationBuilder.DropColumn(
                name: "ReversesExpenseId",
                table: "Expenses");

            migrationBuilder.AddColumn<Guid>(
                name: "CashierShiftId",
                table: "Expenses",
                type: "uuid",
                nullable: true);

            migrationBuilder.DropColumn(
                name: "RecurringExpenseId",
                table: "Expenses");

            migrationBuilder.AddColumn<Guid>(
                name: "BankAccountId",
                table: "Expenses",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "PaymentMethodId",
                table: "Expenses",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_BankAccountId",
                table: "Expenses",
                column: "BankAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_CashierShiftId",
                table: "Expenses",
                column: "CashierShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_ExpenseCategoryId",
                table: "Expenses",
                column: "ExpenseCategoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_BankAccounts_BankAccountId",
                table: "Expenses",
                column: "BankAccountId",
                principalTable: "BankAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_CashierShifts_CashierShiftId",
                table: "Expenses",
                column: "CashierShiftId",
                principalTable: "CashierShifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}

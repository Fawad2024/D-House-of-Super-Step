using System;
using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UserManagementAndAccessControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_UserSessions_EndReason",
                table: "UserSessions");

            migrationBuilder.AddColumn<string>(
                name: "Client",
                table: "UserSessions",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "Desktop");

            migrationBuilder.AddColumn<Guid>(
                name: "EndedByUserId",
                table: "UserSessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiresAtUtc",
                table: "UserSessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TokenHash",
                table: "UserSessions",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CounterId",
                table: "UserBranches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ManagerApprovals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ApprovedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Permission = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RequestedByName = table.Column<string>(type: "TEXT", nullable: false),
                    RequestedByEmployeeId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ApprovedByName = table.Column<string>(type: "TEXT", nullable: false),
                    ApprovedByEmployeeId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    EntityType = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    EntityId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    MachineName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManagerApprovals", x => x.Id);
                    table.CheckConstraint("CK_ManagerApprovals_NotSelf", "\"RequestedByUserId\" IS NULL OR \"RequestedByUserId\" <> \"ApprovedByUserId\"");
                    table.ForeignKey(
                        name: "FK_ManagerApprovals_Employees_ApprovedByEmployeeId",
                        column: x => x.ApprovedByEmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ManagerApprovals_Employees_RequestedByEmployeeId",
                        column: x => x.RequestedByEmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ManagerApprovals_Users_ApprovedByUserId",
                        column: x => x.ApprovedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ManagerApprovals_Users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_EndedAtUtc",
                table: "UserSessions",
                column: "EndedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_EndedByUserId",
                table: "UserSessions",
                column: "EndedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_TokenHash",
                table: "UserSessions",
                column: "TokenHash",
                unique: true,
                filter: "\"TokenHash\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UserSessions_ApiToken",
                table: "UserSessions",
                sql: "\"Client\" <> 'Api' OR \"TokenHash\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UserSessions_Client",
                table: "UserSessions",
                sql: "\"Client\" IN ('Desktop', 'Api')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UserSessions_EndReason",
                table: "UserSessions",
                sql: "\"EndReason\" IN ('SignedOut', 'ApplicationClosed', 'Expired', 'Terminated', 'AccessChanged', 'LockedOut')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UserSessions_ExpiresAfterStart",
                table: "UserSessions",
                sql: "\"ExpiresAtUtc\" IS NULL OR \"ExpiresAtUtc\" > \"StartedAtUtc\"");

            migrationBuilder.CreateIndex(
                name: "IX_UserBranches_CounterId",
                table: "UserBranches",
                column: "CounterId");

            migrationBuilder.CreateIndex(
                name: "IX_ManagerApprovals_ApprovedAtUtc",
                table: "ManagerApprovals",
                column: "ApprovedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ManagerApprovals_ApprovedByEmployeeId",
                table: "ManagerApprovals",
                column: "ApprovedByEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_ManagerApprovals_ApprovedByUserId",
                table: "ManagerApprovals",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ManagerApprovals_RequestedByEmployeeId",
                table: "ManagerApprovals",
                column: "RequestedByEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_ManagerApprovals_RequestedByUserId",
                table: "ManagerApprovals",
                column: "RequestedByUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_UserBranches_Counters_CounterId",
                table: "UserBranches",
                column: "CounterId",
                principalTable: "Counters",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_UserSessions_Users_EndedByUserId",
                table: "UserSessions",
                column: "EndedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Approvals are evidence: rows can be added, never changed or removed.
            migrationBuilder.CreateAppendOnlyTriggers("ManagerApprovals");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("This database upgrade cannot be undone. Restore the backup made before the upgrade instead.");
    }
}

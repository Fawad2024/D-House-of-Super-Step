using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BackupRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_BackupHistories_Kind",
                table: "BackupHistories");

            migrationBuilder.AddColumn<string>(
                name: "Destination",
                table: "BackupHistories",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Encrypted",
                table: "BackupHistories",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_BackupHistories_Kind",
                table: "BackupHistories",
                sql: "\"Kind\" IN ('Manual', 'Automatic', 'BeforeRestore', 'BeforeUpgrade', 'OnClose', 'ScheduledTask')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_BackupHistories_Kind",
                table: "BackupHistories");

            migrationBuilder.DropColumn(
                name: "Destination",
                table: "BackupHistories");

            migrationBuilder.DropColumn(
                name: "Encrypted",
                table: "BackupHistories");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BackupHistories_Kind",
                table: "BackupHistories",
                sql: "\"Kind\" IN ('Manual', 'Automatic', 'BeforeRestore', 'BeforeUpgrade')");
        }
    }
}

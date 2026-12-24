using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class Licensing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No earlier version wrote licences (the table was reserved); a hand-made row could not hold the new values.
            migrationBuilder.Sql("DELETE FROM \"Licenses\";");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Licenses_Edition",
                table: "Licenses");

            migrationBuilder.RenameColumn(
                name: "Edition",
                table: "Licenses",
                newName: "Type");

            migrationBuilder.AddColumn<string>(
                name: "Document",
                table: "Licenses",
                type: "character varying(16000)",
                maxLength: 16000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "GraceDays",
                table: "Licenses",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Scope",
                table: "Licenses",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_Licenses_IsActive",
                table: "Licenses",
                column: "IsActive");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Licenses_GraceDays",
                table: "Licenses",
                sql: "\"GraceDays\" BETWEEN 0 AND 90");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Licenses_Scope",
                table: "Licenses",
                sql: "\"Scope\" IN ('SinglePc', 'MultipleTerminals', 'MultiBranch')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Licenses_Type",
                table: "Licenses",
                sql: "\"Type\" IN ('Trial', 'Annual', 'Perpetual')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Licenses_IsActive",
                table: "Licenses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Licenses_GraceDays",
                table: "Licenses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Licenses_Scope",
                table: "Licenses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Licenses_Type",
                table: "Licenses");

            migrationBuilder.DropColumn(
                name: "Document",
                table: "Licenses");

            migrationBuilder.DropColumn(
                name: "GraceDays",
                table: "Licenses");

            migrationBuilder.DropColumn(
                name: "Scope",
                table: "Licenses");

            migrationBuilder.RenameColumn(
                name: "Type",
                table: "Licenses",
                newName: "Edition");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Licenses_Edition",
                table: "Licenses",
                sql: "\"Edition\" IN ('SingleBranch', 'MultiBranch')");
        }
    }
}

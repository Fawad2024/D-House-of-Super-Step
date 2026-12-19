using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UserPreferencesAndBranch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing accounts keep the full menu they had before menu modes existed; roles without the
            // navigation.advanced permission still see the simple menu (decided in the application layer).
            migrationBuilder.AddColumn<string>(
                name: "NavigationMode",
                table: "Users",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Advanced");

            migrationBuilder.AddColumn<string>(
                name: "Theme",
                table: "Users",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Light");

            migrationBuilder.AddColumn<string>(
                name: "BranchName",
                table: "BusinessProfiles",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "Main Branch");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Users_NavigationMode",
                table: "Users",
                sql: "\"NavigationMode\" IN ('Simple', 'Advanced')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Users_Theme",
                table: "Users",
                sql: "\"Theme\" IN ('Light', 'Dark')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Users_NavigationMode",
                table: "Users");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Users_Theme",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "NavigationMode",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Theme",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "BranchName",
                table: "BusinessProfiles");
        }
    }
}

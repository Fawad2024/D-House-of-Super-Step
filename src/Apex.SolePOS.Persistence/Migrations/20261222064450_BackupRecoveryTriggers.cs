using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the backup history at the end of <c>BackupRecovery</c> (new kinds of backup); its append-only
    /// triggers are created again here (the history of backups can never be changed or removed).
    /// </summary>
    public partial class BackupRecoveryTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Drop(migrationBuilder);
            migrationBuilder.CreateAppendOnlyTriggers("BackupHistories");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => Drop(migrationBuilder);

        private static void Drop(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTrigger("BackupHistories", IntegrityRules.NoUpdate("BackupHistories"));
            migrationBuilder.DropTrigger("BackupHistories", IntegrityRules.NoDelete("BackupHistories"));
        }
    }
}

using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// Database-level protection of ledgers and posted documents (hand-written; no model change). Kept apart from
    /// CompleteDatabaseArchitecture because EF Core rebuilds SQLite tables at the end of a migration, which drops any
    /// trigger on a rebuilt table (OpeningBalances lost its triggers that way and gets them back here).
    /// </summary>
    public partial class IntegrityTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CreateArchitectureTriggers();

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("This database upgrade cannot be undone. Restore the backup made before the upgrade instead.");
    }
}

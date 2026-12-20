using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Apex.SolePOS.Persistence.Migrations
{
    /// <summary>
    /// SQLite rebuilt the commission ledger at the end of <c>Employees</c>, which dropped its triggers; they are created again
    /// here, together with those of the salaries and commission that were recorded.
    /// </summary>
    public partial class EmployeesTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.NoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.NoDelete(table));
                migrationBuilder.CreateAppendOnlyTriggers(table);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
            {
                migrationBuilder.DropTrigger(table, IntegrityRules.NoUpdate(table));
                migrationBuilder.DropTrigger(table, IntegrityRules.NoDelete(table));
            }
        }

        private static readonly string[] Tables = ["CommissionTransactions", "EmployeePays"];
    }
}

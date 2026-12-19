using Apex.SolePOS.Persistence.Integrity;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Apex.SolePOS.Persistence.Migrations;

/// <summary>
/// Hand-written parts of the CompleteDatabaseArchitecture migration (SQLite):
/// <list type="number">
/// <item>Before the schema changes, the data that the changes would drop is copied aside: the single business profile,
/// each user's role and the opening balance amounts (stored as text until now).</item>
/// <item>After the schema changes, the copied data is moved into the new tables: the profile becomes an organization
/// plus its main branch (with the first counter and the invoice numbering), users get their role in UserRoles and the
/// main branch in UserBranches, warehouses, bank accounts and opening balances are linked, the permission codes in use
/// are added to Permissions, and amounts are converted exactly to paisa.</item>
/// </list>
/// On a new, empty database the copy steps simply find no rows. EF Core rebuilds the changed SQLite tables at the end of
/// the migration, copying the converted values. The integrity triggers follow in the IntegrityTriggers migration.
/// </summary>
public partial class CompleteDatabaseArchitecture
{
    /// <summary>The organization keeps the id of the old single business profile (and of the logo row).</summary>
    internal const string UpgradedOrganizationId = "00000000-0000-0000-0000-000000000001";
    internal const string UpgradedBranchId = "00000000-0000-0000-0000-000000000002";
    internal const string UpgradedCounterId = "00000000-0000-0000-0000-000000000003";
    internal const string UpgradedSalesSequenceId = "00000000-0000-0000-0000-000000000004";

    private static void BeforeSchemaChanges(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""CREATE TABLE "__Upgrade_BusinessProfiles" AS SELECT * FROM "BusinessProfiles";""");
        migrationBuilder.Sql("""CREATE TABLE "__Upgrade_UserRoles" AS SELECT "Id" AS "UserId", "RoleId" FROM "Users";""");
        migrationBuilder.Sql("""CREATE TABLE "__Upgrade_OpeningAmounts" AS SELECT "Id", CAST("Amount" AS TEXT) AS "Amount" FROM "OpeningBalances";""");
    }

    private static void AfterSchemaChanges(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql($"""
            INSERT INTO "Organizations" ("Id", "Name", "Address", "TaxStatus", "TaxNumber", "SalesTaxNumber", "CurrencyCode",
                "FinancialYearStartMonth", "CreatedAtUtc", "CreatedByUserId", "UpdatedAtUtc", "UpdatedByUserId", "Version")
            SELECT '{UpgradedOrganizationId}', "BusinessName", "Address", "TaxStatus", "TaxNumber", "SalesTaxNumber", "CurrencyCode",
                "FinancialYearStartMonth", "CreatedAtUtc", "CreatedByUserId", "UpdatedAtUtc", "UpdatedByUserId", 1
            FROM "__Upgrade_BusinessProfiles";
            """);
        migrationBuilder.Sql($"""
            INSERT INTO "Branches" ("Id", "OrganizationId", "Code", "NormalizedCode", "Name", "Address", "Phone", "WhatsApp", "Email",
                "InvoicePrefix", "ExchangePolicy", "ReceiptFooter", "IsDefault", "IsActive", "CreatedAtUtc", "CreatedByUserId", "Version")
            SELECT '{UpgradedBranchId}', '{UpgradedOrganizationId}', 'MAIN', 'MAIN', "BranchName", "Address", "Phone", "WhatsApp", "Email",
                "InvoicePrefix", "ExchangePolicy", "ReceiptFooter", 1, 1, "CreatedAtUtc", "CreatedByUserId", 1
            FROM "__Upgrade_BusinessProfiles";
            """);
        migrationBuilder.Sql($"""
            UPDATE "Warehouses" SET "BranchId" = '{UpgradedBranchId}'
            WHERE EXISTS (SELECT 1 FROM "Branches" WHERE "Id" = '{UpgradedBranchId}');
            """);
        migrationBuilder.Sql($"""
            UPDATE "BankAccounts" SET "OrganizationId" = '{UpgradedOrganizationId}'
            WHERE EXISTS (SELECT 1 FROM "Organizations" WHERE "Id" = '{UpgradedOrganizationId}');
            """);
        migrationBuilder.Sql($"""
            INSERT INTO "Counters" ("Id", "BranchId", "Code", "NormalizedCode", "Name", "DefaultWarehouseId", "IsActive", "CreatedAtUtc", "Version")
            SELECT '{UpgradedCounterId}', b."Id", 'C1', 'C1', 'Counter 1',
                (SELECT w."Id" FROM "Warehouses" w WHERE w."BranchId" = b."Id" AND w."IsDefault" = 1), 1, b."CreatedAtUtc", 1
            FROM "Branches" b WHERE b."Id" = '{UpgradedBranchId}';
            """);
        migrationBuilder.Sql($"""
            INSERT INTO "DocumentSequences" ("Id", "BranchId", "DocumentType", "Period", "Prefix", "NextNumber", "Padding", "CreatedAtUtc", "Version")
            SELECT '{UpgradedSalesSequenceId}', b."Id", 'Sale', 0, b."InvoicePrefix", 1, 6, b."CreatedAtUtc", 1
            FROM "Branches" b WHERE b."Id" = '{UpgradedBranchId}';
            """);

        // Each user keeps the role they had and works in the main branch.
        migrationBuilder.Sql("""INSERT INTO "UserRoles" ("UserId", "RoleId") SELECT "UserId", "RoleId" FROM "__Upgrade_UserRoles";""");
        migrationBuilder.Sql($"""
            INSERT INTO "UserBranches" ("UserId", "BranchId", "IsDefault")
            SELECT "Id", '{UpgradedBranchId}', 1 FROM "Users" WHERE EXISTS (SELECT 1 FROM "Branches" WHERE "Id" = '{UpgradedBranchId}');
            """);

        // Permission codes already granted (descriptions are refreshed from the code on start-up).
        migrationBuilder.Sql("""
            INSERT INTO "Permissions" ("Code", "Group", "Description")
            SELECT DISTINCT "Permission", substr("Permission", 1, instr("Permission" || '.', '.') - 1), "Permission" FROM "RolePermissions";
            """);

        // Opening balances: link to the main branch and convert the text amount exactly to paisa
        // ("1234.5" → 123450). No floating point is involved. Its append-only triggers are lifted for this update; the table
        // rebuild drops them anyway and IntegrityTriggers creates them again.
        migrationBuilder.DropTrigger("OpeningBalances", IntegrityRules.NoUpdate("OpeningBalances"));
        migrationBuilder.DropTrigger("OpeningBalances", IntegrityRules.NoDelete("OpeningBalances"));
        migrationBuilder.Sql($"""
            UPDATE "OpeningBalances" SET
                "BranchId" = '{UpgradedBranchId}',
                "Amount" = (
                    SELECT CAST(substr(a."Amount", 1, instr(a."Amount" || '.', '.') - 1) AS INTEGER) * 100
                         + CAST(substr(substr(a."Amount", instr(a."Amount" || '.', '.') + 1) || '00', 1, 2) AS INTEGER)
                    FROM "__Upgrade_OpeningAmounts" a WHERE a."Id" = "OpeningBalances"."Id")
            WHERE EXISTS (SELECT 1 FROM "__Upgrade_OpeningAmounts" a WHERE a."Id" = "OpeningBalances"."Id");
            """);

        migrationBuilder.Sql("""DROP TABLE "__Upgrade_BusinessProfiles";""");
        migrationBuilder.Sql("""DROP TABLE "__Upgrade_UserRoles";""");
        migrationBuilder.Sql("""DROP TABLE "__Upgrade_OpeningAmounts";""");

        // The integrity triggers are created by the next migration (IntegrityTriggers): EF Core performs SQLite table
        // rebuilds at the end of a migration, which would drop triggers created here.
    }
}

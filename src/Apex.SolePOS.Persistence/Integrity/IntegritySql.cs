using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Apex.SolePOS.Persistence.Integrity;

/// <summary>
/// Creates the triggers of <see cref="IntegrityRules"/> in a migration, in the SQL dialect of the provider that runs
/// the migration. Called from the migrations of both providers.
/// <para>
/// Migrations that already shipped call these methods, so the generated SQL must never change meaning. To change a
/// rule, add new methods and a new migration that drops and recreates the trigger.
/// </para>
/// </summary>
public static class IntegritySql
{
    private const string PgRejectFunction = "apex_reject_change";

    /// <summary>Shared trigger function for PostgreSQL (nothing to do on SQLite). Call once, before the other methods.</summary>
    public static void CreateIntegrityFunctions(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        if (Provider(migrationBuilder) == DatabaseProvider.PostgreSql)
        {
            migrationBuilder.Sql($"""
                CREATE OR REPLACE FUNCTION {PgRejectFunction}() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION '%', TG_ARGV[0] USING ERRCODE = 'integrity_constraint_violation';
                END
                $$;
                """);
        }
    }

    public static void DropIntegrityFunctions(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        if (Provider(migrationBuilder) == DatabaseProvider.PostgreSql)
        {
            migrationBuilder.Sql($"DROP FUNCTION IF EXISTS {PgRejectFunction}();");
        }
    }

    /// <summary>Rows can be inserted, never updated or deleted.</summary>
    public static void CreateAppendOnlyTriggers(this MigrationBuilder migrationBuilder, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        Reject(migrationBuilder, IntegrityRules.NoUpdate(table), table, "UPDATE", null, $"{table} rows are append-only: they cannot be changed. Post a reversing entry instead.");
        Reject(migrationBuilder, IntegrityRules.NoDelete(table), table, "DELETE", null, $"{table} rows are append-only: they cannot be deleted. Post a reversing entry instead.");
    }

    /// <summary>A row whose status column holds one of <paramref name="lockedStatuses"/> can no longer be updated or deleted.</summary>
    public static void CreateLockedRowTriggers(this MigrationBuilder migrationBuilder, string table, string statusColumn, params string[] lockedStatuses)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        var condition = $"OLD.\"{statusColumn}\" IN ({List(lockedStatuses)})";
        Reject(migrationBuilder, IntegrityRules.LockedNoUpdate(table), table, "UPDATE", condition, $"This {Singular(table)} is final and cannot be changed. Make a correcting document instead.");
        Reject(migrationBuilder, IntegrityRules.LockedNoDelete(table), table, "DELETE", condition, $"This {Singular(table)} is final and cannot be deleted. Make a correcting document instead.");
    }

    /// <summary>Lines cannot be added, changed or removed once their document is posted or cancelled.</summary>
    public static void CreateLockedLineTriggers(this MigrationBuilder migrationBuilder, string lineTable, string foreignKeyColumn, string parentTable,
        params string[] lockedStatuses)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        var message = $"The {Singular(parentTable)} is final: its lines cannot be added, changed or removed.";
        var parentLocked = $"SELECT 1 FROM \"{parentTable}\" WHERE \"Id\" = {{0}}.\"{foreignKeyColumn}\" AND \"Status\" IN ({List(lockedStatuses)})";
        if (Provider(migrationBuilder) == DatabaseProvider.Sqlite)
        {
            SqliteReject(migrationBuilder, IntegrityRules.ParentLockedNoInsert(lineTable), lineTable, "INSERT", $"EXISTS ({string.Format(null, parentLocked, "NEW")})", message);
            SqliteReject(migrationBuilder, IntegrityRules.ParentLockedNoUpdate(lineTable), lineTable, "UPDATE",
                $"EXISTS ({string.Format(null, parentLocked, "OLD")}) OR EXISTS ({string.Format(null, parentLocked, "NEW")})", message);
            SqliteReject(migrationBuilder, IntegrityRules.ParentLockedNoDelete(lineTable), lineTable, "DELETE", $"EXISTS ({string.Format(null, parentLocked, "OLD")})", message);
            return;
        }

        var function = $"apex_{lineTable.ToLowerInvariant()}_parent_locked";
        migrationBuilder.Sql($"""
            CREATE OR REPLACE FUNCTION {function}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP IN ('UPDATE', 'DELETE') AND EXISTS ({string.Format(null, parentLocked, "OLD")}) THEN
                    RAISE EXCEPTION '{Escape(message)}' USING ERRCODE = 'integrity_constraint_violation';
                END IF;
                IF TG_OP IN ('INSERT', 'UPDATE') AND EXISTS ({string.Format(null, parentLocked, "NEW")}) THEN
                    RAISE EXCEPTION '{Escape(message)}' USING ERRCODE = 'integrity_constraint_violation';
                END IF;
                IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                END IF;
                RETURN NEW;
            END
            $$;
            """);
        foreach (var (name, operation) in new[]
                 {
                     (IntegrityRules.ParentLockedNoInsert(lineTable), "INSERT"),
                     (IntegrityRules.ParentLockedNoUpdate(lineTable), "UPDATE"),
                     (IntegrityRules.ParentLockedNoDelete(lineTable), "DELETE"),
                 })
        {
            migrationBuilder.Sql($"CREATE TRIGGER \"{name}\" BEFORE {operation} ON \"{lineTable}\" FOR EACH ROW EXECUTE FUNCTION {function}();");
        }
    }

    /// <summary>A journal entry can only be posted with at least two lines whose debits equal the credits and the header totals.</summary>
    public static void CreateJournalBalanceTrigger(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string Message = "A journal entry can only be posted when its debits equal its credits.";
        const string Lines = "FROM \"JournalEntryLines\" WHERE \"JournalEntryId\" = NEW.\"Id\"";
        var unbalanced = $"""
            (SELECT COUNT(*) {Lines}) < 2
                OR (SELECT COALESCE(SUM("Debit"), 0) {Lines}) <> (SELECT COALESCE(SUM("Credit"), 0) {Lines})
                OR (SELECT COALESCE(SUM("Debit"), 0) {Lines}) <> NEW."TotalDebit"
                OR NEW."TotalDebit" <> NEW."TotalCredit"
            """;
        if (Provider(migrationBuilder) == DatabaseProvider.Sqlite)
        {
            SqliteReject(migrationBuilder, IntegrityRules.JournalMustBalance, "JournalEntries", "UPDATE",
                $"NEW.\"Status\" = 'Posted' AND OLD.\"Status\" <> 'Posted' AND ({unbalanced})", Message);
            return;
        }

        migrationBuilder.Sql($"""
            CREATE OR REPLACE FUNCTION apex_journal_must_balance() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF {unbalanced} THEN
                    RAISE EXCEPTION '{Message}' USING ERRCODE = 'integrity_constraint_violation';
                END IF;
                RETURN NEW;
            END
            $$;
            """);
        migrationBuilder.Sql($"""
            CREATE TRIGGER "{IntegrityRules.JournalMustBalance}" BEFORE UPDATE ON "JournalEntries" FOR EACH ROW
            WHEN (NEW."Status" = 'Posted' AND OLD."Status" <> 'Posted') EXECUTE FUNCTION apex_journal_must_balance();
            """);
    }

    /// <summary>A journal entry cannot be posted on a date whose accounting month is closed.</summary>
    public static void CreateJournalPeriodTrigger(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string Message = "The accounts of this month are closed: nothing can be posted on that date.";
        const string Closed = """
            EXISTS (SELECT 1 FROM "AccountingPeriods" p
                JOIN "FiscalYears" y ON y."Id" = p."FiscalYearId"
                JOIN "Branches" b ON b."OrganizationId" = y."OrganizationId"
                WHERE b."Id" = NEW."BranchId" AND p."Status" = 'Closed' AND p."StartDate" <= NEW."EntryDate" AND p."EndDate" >= NEW."EntryDate")
            """;
        if (Provider(migrationBuilder) == DatabaseProvider.Sqlite)
        {
            SqliteReject(migrationBuilder, IntegrityRules.JournalPeriodOpen, "JournalEntries", "UPDATE",
                $"NEW.\"Status\" = 'Posted' AND OLD.\"Status\" <> 'Posted' AND {Closed}", Message);
            return;
        }

        migrationBuilder.Sql($"""
            CREATE OR REPLACE FUNCTION apex_journal_period_open() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF {Closed} THEN
                    RAISE EXCEPTION '{Message}' USING ERRCODE = 'integrity_constraint_violation';
                END IF;
                RETURN NEW;
            END
            $$;
            """);
        migrationBuilder.Sql($"""
            CREATE TRIGGER "{IntegrityRules.JournalPeriodOpen}" BEFORE UPDATE ON "JournalEntries" FOR EACH ROW
            WHEN (NEW."Status" = 'Posted' AND OLD."Status" <> 'Posted') EXECUTE FUNCTION apex_journal_period_open();
            """);
    }

    public static void DropTrigger(this MigrationBuilder migrationBuilder, string table, string trigger)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(Provider(migrationBuilder) == DatabaseProvider.Sqlite
            ? $"DROP TRIGGER IF EXISTS \"{trigger}\";"
            : $"DROP TRIGGER IF EXISTS \"{trigger}\" ON \"{table}\";");
    }

    private static void Reject(MigrationBuilder migrationBuilder, string name, string table, string operation, string? condition, string message)
    {
        if (Provider(migrationBuilder) == DatabaseProvider.Sqlite)
        {
            SqliteReject(migrationBuilder, name, table, operation, condition, message);
            return;
        }

        var when = condition is null ? string.Empty : $" WHEN ({condition})";
        migrationBuilder.Sql($"CREATE TRIGGER \"{name}\" BEFORE {operation} ON \"{table}\" FOR EACH ROW{when} EXECUTE FUNCTION {PgRejectFunction}('{Escape(message)}');");
    }

    private static void SqliteReject(MigrationBuilder migrationBuilder, string name, string table, string operation, string? condition, string message)
    {
        var when = condition is null ? string.Empty : $"\nWHEN {condition}";
        migrationBuilder.Sql($"""
            CREATE TRIGGER "{name}" BEFORE {operation} ON "{table}"{when}
            BEGIN
                SELECT RAISE(ABORT, '{Escape(message)}');
            END;
            """);
    }

    private static DatabaseProvider Provider(MigrationBuilder migrationBuilder) => DatabaseProviders.FromProviderName(migrationBuilder.ActiveProvider);

    private static string List(string[] values) => string.Join(", ", values.Select(v => $"'{Escape(v)}'"));

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    /// <summary>"SaleReturns" → "sale return", for messages.</summary>
    private static string Singular(string table)
    {
        var name = table.EndsWith("ies", StringComparison.Ordinal) ? table[..^3] + "y" : table.TrimEnd('s');
        var words = System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
        return words.ToLowerInvariant();
    }
}

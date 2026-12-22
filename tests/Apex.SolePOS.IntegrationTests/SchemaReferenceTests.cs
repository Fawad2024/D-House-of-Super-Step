using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Apex.SolePOS.Persistence;
using Apex.SolePOS.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Apex.SolePOS.IntegrationTests;

/// <summary>
/// Keeps <c>docs/DATABASE_SCHEMA.md</c> equal to the model: every table, column, key, index, check constraint and trigger,
/// with the column types of both providers. After a model change run the tests once with
/// <c>APEX_UPDATE_SCHEMA_DOC=1</c> to rewrite the file, then review the difference.
/// </summary>
public sealed class SchemaReferenceTests
{
    private const string UpdateVariable = "APEX_UPDATE_SCHEMA_DOC";

    /// <summary>Sections in the order of the specification, keyed by the domain namespace.</summary>
    private static readonly (string Namespace, string Title)[] Areas =
    [
        ("Organizations", "Organization"), ("Settings", "Organization settings"), ("Identity", "Security"), ("Auditing", "Security: audit"),
        ("Catalog", "Product catalogue"), ("Inventory", "Inventory"), ("Sales", "Sales"), ("Purchasing", "Purchasing"),
        ("Customers", "Customers"), ("Promotions", "Promotions"), ("Finance", "Accounting"), ("Tax", "Tax and FBR"), ("Employees", "Employees"), ("SystemData", "System"),
    ];

    [Fact]
    public void Schema_reference_document_matches_the_model()
    {
        var expected = Render();
        var path = Path.Combine(RepositoryRoot(), "docs", "DATABASE_SCHEMA.md");
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllText(path, expected, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        var actual = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : string.Empty;
        Assert.True(expected == actual,
            $"docs/DATABASE_SCHEMA.md is out of date. Run the tests with {UpdateVariable}=1 to regenerate it, then review the change.");
    }

    private static string Render()
    {
        using var postgres = new AppDbContext(Persistence.PostgreSql.DependencyInjection.CreateOptions("Host=localhost;Database=apex_schema_doc"), TimeProvider.System, null);
        using var sqlite = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options, TimeProvider.System, null);
        var pgModel = postgres.GetService<IDesignTimeModel>().Model;
        var liteModel = sqlite.GetService<IDesignTimeModel>().Model;

        var entities = pgModel.GetEntityTypes().Where(e => e.GetTableName() is not null).ToList();
        var text = new StringBuilder();
        text.Append("# Database schema reference\n\n")
            .Append("Generated from the EF Core model by `SchemaReferenceTests` (do not edit by hand; see `DATABASE.md` for the rules\n")
            .Append("behind it). Run the tests with `").Append(UpdateVariable).Append("=1` after a model change to regenerate this file.\n\n")
            .Append(CultureInfo.InvariantCulture, $"{entities.Count} tables. Types are given for PostgreSQL and SQLite. On SQLite, money is an INTEGER of minor units:\n")
            .Append("`×100` for rupee amounts (paisa), `×10000` for unit costs, rates and percentages with four decimals.\n\n");

        text.Append("## Contents\n\n");
        foreach (var (ns, title) in Areas)
        {
            var tables = entities.Where(e => Area(e) == ns).Select(e => e.GetTableName()!).Order(StringComparer.Ordinal).ToList();
            text.Append(CultureInfo.InvariantCulture, $"- **{title}**: {string.Join(", ", tables.Select(t => $"[{t}](#{t.ToLowerInvariant()})"))}\n");
        }

        var unplaced = entities.Where(e => !Areas.Any(a => a.Namespace == Area(e))).Select(e => e.Name).ToList();
        Assert.True(unplaced.Count == 0, "Entities outside the known areas: " + string.Join(", ", unplaced));

        foreach (var (ns, title) in Areas)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {title}\n");
            foreach (var entity in entities.Where(e => Area(e) == ns).OrderBy(e => e.GetTableName(), StringComparer.Ordinal))
            {
                RenderTable(text, entity, liteModel.FindEntityType(entity.Name)!);
            }
        }

        return text.ToString();
    }

    private static void RenderTable(StringBuilder text, IEntityType entity, IEntityType lite)
    {
        var table = entity.GetTableName()!;
        var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
        text.Append(CultureInfo.InvariantCulture, $"\n### {table}\n\n");
        text.Append(CultureInfo.InvariantCulture, $"Entity `{entity.ClrType.Name}`");
        if (entity.GetDeclaredQueryFilters().Count > 0)
        {
            text.Append(" · soft-deleted (query filter on `DeletedAtUtc`)");
        }

        if (entity.GetDeclaredTriggers().Any(t => t.ModelName.EndsWith("_NoUpdate", StringComparison.Ordinal) && !t.ModelName.Contains("Locked", StringComparison.Ordinal)))
        {
            text.Append(" · append-only");
        }

        text.Append("\n\n| Column | PostgreSQL | SQLite | Null | Notes |\n|---|---|---|---|---|\n");
        var primaryKey = entity.FindPrimaryKey()!.Properties;
        foreach (var property in entity.GetProperties().OrderBy(p => primaryKey.Contains(p) ? 0 : 1).ThenBy(p => ColumnOrder(p)).ThenBy(p => p.GetColumnName(store), StringComparer.Ordinal))
        {
            var liteProperty = lite.FindProperty(property.Name)!;
            var notes = new List<string>();
            if (primaryKey.Contains(property))
            {
                notes.Add("PK");
            }

            foreach (var foreignKey in property.GetContainingForeignKeys())
            {
                notes.Add($"FK → {foreignKey.PrincipalEntityType.GetTableName()} ({foreignKey.DeleteBehavior})");
            }

            if (property.IsConcurrencyToken)
            {
                notes.Add("concurrency token");
            }

            if (liteProperty.GetValueConverter() is MinorUnitsConverter converter)
            {
                notes.Add(converter.Scale == 2 ? "×100" : "×10000");
            }

            if (property.FindAnnotation("Apex:Signed") is not null)
            {
                notes.Add("may be negative");
            }

            text.Append(CultureInfo.InvariantCulture,
                $"| {property.GetColumnName(store)} | {property.GetColumnType()} | {liteProperty.GetColumnType()} | {(property.IsColumnNullable(store) ? "yes" : "")} | {string.Join("; ", notes)} |\n");
        }

        var indexes = entity.GetIndexes().OrderBy(i => i.GetDatabaseName(store), StringComparer.Ordinal).ToList();
        if (indexes.Count > 0)
        {
            text.Append("\nIndexes:\n\n");
            foreach (var index in indexes)
            {
                var columns = string.Join(", ", index.Properties.Select(p => p.GetColumnName(store)));
                var filter = index.GetFilter() is { } f ? $" where `{f}`" : string.Empty;
                text.Append(CultureInfo.InvariantCulture, $"- `{index.GetDatabaseName(store)}` ({columns}){(index.IsUnique ? " **unique**" : "")}{filter}\n");
            }
        }

        var checks = entity.GetCheckConstraints().OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        if (checks.Count > 0)
        {
            text.Append("\nChecks:\n\n");
            foreach (var check in checks)
            {
                text.Append(CultureInfo.InvariantCulture, $"- `{check.Name}`: `{check.Sql.ReplaceLineEndings(" ")}`\n");
            }
        }

        var triggers = entity.GetDeclaredTriggers().Select(t => t.ModelName).Order(StringComparer.Ordinal).ToList();
        if (triggers.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"\nTriggers: {string.Join(", ", triggers.Select(t => $"`{t}`"))}\n");
        }
    }

    /// <summary>Audit and bookkeeping columns go last so each table starts with its own data.</summary>
    private static int ColumnOrder(IProperty property) => property.Name switch
    {
        "CreatedAtUtc" or "CreatedByUserId" or "UpdatedAtUtc" or "UpdatedByUserId" or "Version" or "DeletedAtUtc" or "DeletedByUserId" => 1,
        _ => 0,
    };

    private static string Area(IEntityType entity) => entity.ClrType.Namespace!.Split('.')[^1];

    private static string RepositoryRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));
}

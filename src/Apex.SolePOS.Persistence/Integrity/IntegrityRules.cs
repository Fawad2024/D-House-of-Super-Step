using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Apex.SolePOS.Persistence.Integrity;

/// <summary>
/// The immutability rules of the schema, derived from the domain types. They are registered in the EF model (so the
/// model snapshot shows every trigger and <c>DatabaseTests</c> can check that each one exists in the database) and the
/// migrations create them with <see cref="IntegritySql"/>.
/// <list type="bullet">
/// <item><see cref="IAppendOnly"/> tables: no UPDATE, no DELETE.</item>
/// <item><see cref="PostableDocument"/> tables: a posted or cancelled row can no longer be updated or deleted; a
/// posted row must have its number and posting time (CHECK).</item>
/// <item><see cref="DocumentLine"/> tables: no INSERT, UPDATE or DELETE while the parent document is posted or cancelled.</item>
/// <item>Cashier shifts: a closed shift can no longer change.</item>
/// <item>Journal entries: posting is refused unless the lines balance and match the header totals, and when the month of
/// the entry is closed.</item>
/// </list>
/// </summary>
public static class IntegrityRules
{
    public static readonly string[] LockedDocumentStatuses = [nameof(DocumentStatus.Posted), nameof(DocumentStatus.Cancelled)];
    public static readonly string[] LockedShiftStatuses = [nameof(ShiftStatus.Closed)];

    public static string NoUpdate(string table) => $"TR_{table}_NoUpdate";

    public static string NoDelete(string table) => $"TR_{table}_NoDelete";

    public static string LockedNoUpdate(string table) => $"TR_{table}_Locked_NoUpdate";

    public static string LockedNoDelete(string table) => $"TR_{table}_Locked_NoDelete";

    public static string ParentLockedNoInsert(string table) => $"TR_{table}_ParentLocked_NoInsert";

    public static string ParentLockedNoUpdate(string table) => $"TR_{table}_ParentLocked_NoUpdate";

    public static string ParentLockedNoDelete(string table) => $"TR_{table}_ParentLocked_NoDelete";

    public const string JournalMustBalance = "TR_JournalEntries_MustBalance";
    public const string JournalPeriodOpen = "TR_JournalEntries_PeriodMustBeOpen";

    /// <summary>Registers the triggers and posting CHECKs in the model.</summary>
    public static void Apply(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(e => e.BaseType is null).ToList())
        {
            var clr = entityType.ClrType;
            var table = entityType.GetTableName()!;
            var triggers = new List<string>();
            if (typeof(IAppendOnly).IsAssignableFrom(clr))
            {
                triggers.Add(NoUpdate(table));
                triggers.Add(NoDelete(table));
            }

            if (typeof(PostableDocument).IsAssignableFrom(clr) || clr == typeof(CashierShift))
            {
                triggers.Add(LockedNoUpdate(table));
                triggers.Add(LockedNoDelete(table));
            }

            if (typeof(PostableDocument).IsAssignableFrom(clr))
            {
                entityType.AddCheckConstraint($"CK_{table}_PostedHasNumber",
                    "\"Status\" = 'Draft' OR (\"Number\" IS NOT NULL AND \"PostedAtUtc\" IS NOT NULL) OR \"Status\" = 'Cancelled'");
            }

            if (typeof(DocumentLine).IsAssignableFrom(clr))
            {
                _ = ParentDocument(entityType);
                triggers.Add(ParentLockedNoInsert(table));
                triggers.Add(ParentLockedNoUpdate(table));
                triggers.Add(ParentLockedNoDelete(table));
            }

            if (clr == typeof(JournalEntry))
            {
                triggers.Add(JournalMustBalance);
                triggers.Add(JournalPeriodOpen);
            }

            if (triggers.Count > 0)
            {
                modelBuilder.Entity(clr).ToTable(t =>
                {
                    foreach (var trigger in triggers)
                    {
                        t.HasTrigger(trigger);
                    }
                });
            }
        }
    }

    /// <summary>The foreign key of a document line to its (postable) document.</summary>
    public static IReadOnlyForeignKey ParentDocument(IReadOnlyEntityType lineType)
    {
        ArgumentNullException.ThrowIfNull(lineType);
        return lineType.GetForeignKeys().SingleOrDefault(fk => typeof(PostableDocument).IsAssignableFrom(fk.PrincipalEntityType.ClrType))
            ?? throw new InvalidOperationException($"{lineType.ClrType.Name} is a document line without exactly one parent document.");
    }
}

namespace Apex.SolePOS.Domain.Common;

/// <summary>
/// Marks an entity whose rows may be inserted but never updated or deleted (audit log, stock and money ledgers,
/// payments, histories). Corrections are made by inserting reversing entries. The rule is enforced both by the
/// DbContext and by database triggers.
/// </summary>
public interface IAppendOnly;

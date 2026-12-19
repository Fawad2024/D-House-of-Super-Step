namespace Apex.SolePOS.Domain.Common;

/// <summary>
/// An entity whose creation and last modification are stamped automatically by the persistence layer.
/// All timestamps are UTC. <see cref="Version"/> is an optimistic concurrency token: it is increased on every save,
/// and a save based on an older version fails instead of silently overwriting someone else's change.
/// </summary>
public abstract class AuditableEntity : Entity
{
    public DateTime CreatedAtUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public long Version { get; set; }
}

namespace Apex.SolePOS.Domain.Common;

/// <summary>
/// Base type for all persisted entities. Identifiers are time-ordered GUIDs (version 7) so that
/// records created on different machines (network or multi-branch deployments) never collide and
/// still index well.
/// </summary>
public abstract class Entity
{
    public Guid Id { get; protected init; } = Guid.CreateVersion7();
}

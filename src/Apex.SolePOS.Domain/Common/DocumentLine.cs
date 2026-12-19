namespace Apex.SolePOS.Domain.Common;

/// <summary>
/// A line of a <see cref="PostableDocument"/>. Lines can only be added, changed or removed while the document is a
/// draft; once it is posted the database refuses any change to them.
/// </summary>
public abstract class DocumentLine : Entity
{
    public int LineNumber { get; protected set; }
}

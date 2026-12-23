namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>Represents a single task whose content is blocks, such as paragraphs, where the content of an <see cref="AdfTaskItem"/> is inline nodes.</summary>
public sealed class AdfBlockTaskItem : AdfNode
{
    /// <inheritdoc />
    public override AdfNodeKind Kind => AdfNodeKind.BlockTaskItem;

    /// <summary>Gets whether the task is done.</summary>
    public required AdfTaskState State { get; init; }
}

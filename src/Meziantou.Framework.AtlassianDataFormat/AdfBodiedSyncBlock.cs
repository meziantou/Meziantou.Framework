namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>Represents a synchronized block with its content: the source that <see cref="AdfSyncBlock"/> nodes refer to.</summary>
public sealed class AdfBodiedSyncBlock : AdfNode
{
    /// <inheritdoc />
    public override AdfNodeKind Kind => AdfNodeKind.BodiedSyncBlock;

    /// <summary>Gets the identifier of the resource that holds the content of the block.</summary>
    public string? ResourceId { get; init; }
}

namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>Represents a reference to a synchronized block. The document does not hold its content, which is stored by Atlassian.</summary>
public sealed class AdfSyncBlock : AdfNode
{
    /// <inheritdoc />
    public override AdfNodeKind Kind => AdfNodeKind.SyncBlock;

    /// <summary>Gets the identifier of the resource that holds the content of the block.</summary>
    public string? ResourceId { get; init; }
}

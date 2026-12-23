namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>Represents the link between a node and the nodes it gets its data from.</summary>
public sealed class AdfDataConsumerMark : AdfMark
{
    /// <inheritdoc />
    public override AdfMarkKind Kind => AdfMarkKind.DataConsumer;

    /// <summary>Gets the identifiers of the nodes that provide the data.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];
}

namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>Represents the identity of a node that other nodes can refer to.</summary>
public sealed class AdfFragmentMark : AdfMark
{
    /// <inheritdoc />
    public override AdfMarkKind Kind => AdfMarkKind.Fragment;

    /// <summary>Gets the identifier of the fragment.</summary>
    public required string LocalId { get; init; }

    /// <summary>Gets the name of the fragment.</summary>
    public string? Name { get; init; }
}

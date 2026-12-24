namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>A block of a sequence diagram at one of its places in the diagram, with its horizontal extent.</summary>
internal sealed class SequenceBlockNode(SequenceBlock block)
{
    public SequenceBlock Block { get; } = block;

    /// <summary>Gets the steps of each section.</summary>
    public List<List<SequenceStepNode>> Sections { get; } = [.. block.Sections.Select(_ => new List<SequenceStepNode>())];

    /// <summary>Gets or sets the tag of the frame, with the keyword of the block.</summary>
    public TextBlock? Tag { get; set; }

    /// <summary>Gets the labels of the sections.</summary>
    public List<TextBlock?> Labels { get; } = [];

    public double Left { get; set; }

    public double Right { get; set; }
}

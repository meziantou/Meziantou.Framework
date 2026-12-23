namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>A node of a mindmap being laid out: its size, the height of its subtree and its position.</summary>
internal sealed class MindmapLayoutNode(MindmapNode source, TextBlock text)
{
    public MindmapNode Source { get; } = source;

    public TextBlock Text { get; } = text;

    public List<MindmapLayoutNode> Children { get; } = [];

    public int Depth { get; set; }

    /// <summary>Gets or sets the section, which gives the color: -1 for the root.</summary>
    public int Section { get; set; }

    public double Padding { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    /// <summary>Gets or sets the rectangle that the shape covers, around a node at the origin: the clouds and the bangs go beyond their box.</summary>
    public SceneBounds Extent { get; set; }

    /// <summary>Gets half of the width of the space of the node, whose middle is the middle of its text.</summary>
    public double HalfWidth => Math.Max(-Extent.X, Extent.Right);

    /// <summary>Gets half of the height of the space of the node.</summary>
    public double HalfHeight => Math.Max(-Extent.Y, Extent.Bottom);

    public double SubtreeHeight { get; set; }

    public double X { get; set; }

    public double Y { get; set; }
}

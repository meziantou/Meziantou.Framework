namespace Meziantou.Framework.Charts;

/// <summary>A link of a Sankey layout.</summary>
internal sealed class SankeyLink(SankeyNode source, SankeyNode target, double value, double weight, int index)
{
    public SankeyNode Source { get; } = source;

    public SankeyNode Target { get; } = target;

    public double Value { get; } = value;

    /// <summary>The value scaled by the power of two that brings the largest value of the layout near 1, so the sums of the layout cannot overflow.</summary>
    public double Weight { get; } = weight;

    /// <summary>The index of the link, which is also the index of its row.</summary>
    public int Index { get; } = index;

    public double Width { get; set; }

    /// <summary>The first link between the same nodes: this link, unless several links have the same source and the same target.</summary>
    public SankeyLink First { get; set; } = null!;

    /// <summary>The index of the link in <see cref="SankeyNode.SourceLinks"/> of its source.</summary>
    public int SourcePosition { get; set; }

    /// <summary>The widths of the links before it in <see cref="SankeyNode.SourceLinks"/> of its source.</summary>
    public double SourceOffset { get; set; }

    /// <summary>The index of the link in <see cref="SankeyNode.TargetLinks"/> of its target.</summary>
    public int TargetPosition { get; set; }

    /// <summary>The widths of the links before it in <see cref="SankeyNode.TargetLinks"/> of its target.</summary>
    public double TargetOffset { get; set; }

    /// <summary>The y coordinate of the middle of the link where it leaves its source.</summary>
    public double Y0 { get; set; }

    /// <summary>The y coordinate of the middle of the link where it reaches its target.</summary>
    public double Y1 { get; set; }
}

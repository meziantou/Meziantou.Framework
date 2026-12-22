namespace Meziantou.Framework.Charts;

/// <summary>A node of a Sankey layout.</summary>
internal sealed class SankeyNode(string name, int index)
{
    public string Name { get; } = name;

    public int Index { get; } = index;

    /// <summary>The links that leave the node.</summary>
    public List<SankeyLink> SourceLinks { get; } = [];

    /// <summary>The links that reach the node.</summary>
    public List<SankeyLink> TargetLinks { get; } = [];

    /// <summary>Gets or sets a value that indicates whether the targets moved since <see cref="SourceLinks"/> was sorted.</summary>
    public bool HasStaleSourceLinks { get; set; }

    /// <summary>Gets or sets a value that indicates whether the sources moved since <see cref="TargetLinks"/> was sorted.</summary>
    public bool HasStaleTargetLinks { get; set; }

    public double Value { get; set; }

    /// <summary>The value in the unit of <see cref="SankeyLink.Weight"/>.</summary>
    public double Weight { get; set; }

    public int Depth { get; set; }

    public int Height { get; set; }

    public int Layer { get; set; }

    public double X0 { get; set; }

    public double X1 { get; set; }

    public double Y0 { get; set; }

    public double Y1 { get; set; }
}

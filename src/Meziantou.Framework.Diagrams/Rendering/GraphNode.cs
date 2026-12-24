using Meziantou.Framework.Diagrams.Layout;

namespace Meziantou.Framework.Diagrams.Rendering;

internal sealed class GraphNode
{
    public double Width { get; set; }

    public double Height { get; set; }

    public GraphCluster? Cluster { get; set; }

    /// <summary>Gets or sets the drawing of the node, centered on a point.</summary>
    public Action<SceneGroup, double, double>? Draw { get; set; }

    /// <summary>Gets or sets where an edge from the center toward a point leaves the node, or <see langword="null"/> for its bounding rectangle.</summary>
    public Func<LayoutPoint, LayoutPoint, LayoutPoint>? Intersect { get; set; }

    /// <summary>
    /// Gets or sets the points an edge goes through between the border of the rectangle of the node and its shape, from the
    /// outside to the inside, when it comes from a point; <see langword="null"/> when nothing around the shape is in its way.
    /// </summary>
    public Func<LayoutPoint, LayoutPoint, IReadOnlyList<LayoutPoint>>? Approach { get; set; }

    /// <summary>Gets or sets what sizes the node before the layout, with whether the flow of the graph that holds it is horizontal.</summary>
    public Action<bool>? Arrange { get; set; }

    public double X { get; set; }

    public double Y { get; set; }

    public SceneBounds Bounds => new(X - (Width / 2), Y - (Height / 2), Width, Height);

    public LayoutPoint Center => new(X, Y);

    public LayoutPoint IntersectToward(LayoutPoint toward)
    {
        if (Intersect is not null)
            return Intersect(Center, toward);

        return Geometry.IntersectRectangle(Bounds, toward);
    }
}

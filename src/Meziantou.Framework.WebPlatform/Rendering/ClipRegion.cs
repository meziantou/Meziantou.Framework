using Meziantou.Framework.WebPlatform.Css.Layout;

namespace Meziantou.Framework.WebPlatform.Rendering;

/// <summary>
/// The clip region of a drawing state (https://html.spec.whatwg.org/multipage/canvas.html#clipping-region): the intersection of
/// a path with the region that was clipped. It is immutable: the regions that are made by successive clips share the paths of the
/// first ones, and the drawings of these regions share the scopes of the display list (see <see cref="DisplayListBuilder.SaveClip"/>).
/// </summary>
internal sealed class ClipRegion
{
    /// <summary>The distance under which an edge is on whole pixels: its antialiasing changes no coverage (the rounding errors of a transform).</summary>
    private const double EdgeTolerance = 1e-9;

    private readonly PhysicalRect? _rect;

    private ClipRegion(ClipRegion? parent, DisplayPath path, PhysicalRect? rect)
    {
        Parent = parent;
        Path = path;
        Depth = (parent?.Depth ?? 0) + 1;
        _rect = rect;
    }

    /// <summary>The region that <see cref="Path"/> clips, or null when it clips the whole bitmap.</summary>
    public ClipRegion? Parent { get; }

    /// <summary>The path that clips <see cref="Parent"/>, in the coordinates of the bitmap.</summary>
    public DisplayPath Path { get; }

    /// <summary>The number of paths of the region.</summary>
    public int Depth { get; }

    /// <summary>Returns the intersection of a region with a path.</summary>
    /// <param name="region">The region, or null for the whole bitmap.</param>
    /// <param name="path">The path, in the coordinates of the bitmap.</param>
    /// <param name="mergeRectangles">
    /// Whether two rectangles are replaced with their intersection when it has the same coverages as the product of the ones of the
    /// rectangles. The coordinates must be the pixels of the bitmap.
    /// </param>
    public static ClipRegion Intersect(ClipRegion? region, DisplayPath path, bool mergeRectangles)
    {
        if (!TryGetRect(path, out var rect) || !IsFinite(rect))
            return new ClipRegion(region, path, rect: null);

        if (!mergeRectangles || region is not { _rect: { } current } || !HasExactIntersection(current.Left, current.Right, rect.Left, rect.Right) || !HasExactIntersection(current.Top, current.Bottom, rect.Top, rect.Bottom))
            return new ClipRegion(region, path, rect);

        var left = Math.Max(current.Left, rect.Left);
        var top = Math.Max(current.Top, rect.Top);
        var right = Math.Max(left, Math.Min(current.Right, rect.Right));
        var bottom = Math.Max(top, Math.Min(current.Bottom, rect.Bottom));
        if (left == current.Left && top == current.Top && right == current.Right && bottom == current.Bottom)
            return region;

        var intersection = new PhysicalRect(left, top, right - left, bottom - top);
        var intersectionPath = new DisplayPath();
        intersectionPath.AddRect(intersection);
        return new ClipRegion(region.Parent, intersectionPath, intersection);
    }

    /// <summary>Returns whether this region is another one, or the intersection of it with other paths.</summary>
    public bool IsWithin(ClipRegion other)
    {
        var region = this;
        while (region.Depth > other.Depth)
        {
            region = region.Parent!;
        }

        return ReferenceEquals(region, other);
    }

    /// <summary>Returns whether a path is a rectangle, which may be followed by a subpath of one point (as the path of <c>rect()</c>).</summary>
    private static bool TryGetRect(DisplayPath path, out PhysicalRect rect)
    {
        if (path.Verbs is not [.., PathVerb.Close, PathVerb.MoveTo] || path.Points.Count is not (5 or 6))
            return path.TryGetRect(out rect);

        var closed = new DisplayPath();
        closed.MoveTo(path.Points[0].X, path.Points[0].Y);
        for (var i = 1; i < path.Points.Count - 1; i++)
        {
            closed.LineTo(path.Points[i].X, path.Points[i].Y);
        }

        closed.Close();
        rect = default;
        return path.Verbs.Take(path.Verbs.Count - 1).SequenceEqual(closed.Verbs) && closed.TryGetRect(out rect);
    }

    private static bool IsFinite(PhysicalRect rect) => double.IsFinite(rect.Left) && double.IsFinite(rect.Top) && double.IsFinite(rect.Right) && double.IsFinite(rect.Bottom);

    /// <summary>
    /// Whether the coverages of the intersection of two intervals are the products of their coverages: each pixel that an interval
    /// covers in part is entirely inside or outside of the other one (two edges in the same pixel are antialiased twice).
    /// </summary>
    private static bool HasExactIntersection(double start1, double end1, double start2, double end2)
        => IsWholeOrApart(start1, start2, end2) && IsWholeOrApart(end1, start2, end2) && IsWholeOrApart(start2, start1, end1) && IsWholeOrApart(end2, start1, end1);

    private static bool IsWholeOrApart(double edge, double start, double end)
    {
        if (Math.Abs(edge - Math.Round(edge, MidpointRounding.AwayFromZero)) <= EdgeTolerance)
            return true;

        var pixel = Math.Floor(edge);
        return (start <= pixel && end >= pixel + 1) || end <= pixel || start >= pixel + 1;
    }
}

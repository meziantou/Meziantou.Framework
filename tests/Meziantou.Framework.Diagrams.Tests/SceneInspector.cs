namespace Meziantou.Framework.Diagrams.Tests;

/// <summary>
/// Reads what a scene draws: the outlines of the shapes, with the curves sampled, and the rectangles of the texts, in the
/// coordinates of the scene. It does not use the code that computes the size of the diagrams, which it checks. The tests of
/// Meziantou.Framework.Mermaid and the fuzz targets also compile this file.
/// </summary>
internal sealed class SceneInspector
{
    private const int CurveSamples = 24;

    private readonly Scene _scene;
    private readonly ITextMeasurer _measurer;

    public SceneInspector(Scene scene, ITextMeasurer? measurer = null)
    {
        _scene = scene;
        _measurer = (measurer ?? AfmTextMeasurer.Default).WithFontFamily(scene.FontFamily);
        Add(scene.Root, SceneTransform.Identity, [], clip: null);
    }

    /// <summary>Gets the shapes, in the order they are drawn.</summary>
    public List<DrawnShape> Shapes { get; } = [];

    /// <summary>Gets the texts, in the order they are drawn.</summary>
    public List<DrawnText> Texts { get; } = [];

    /// <summary>Returns a description of the first element that is drawn outside of the scene, or <see langword="null"/>.</summary>
    /// <param name="tolerance">The distance an element can be outside of the scene.</param>
    public string? FindElementOutsideOfScene(double tolerance = 0.01)
    {
        var view = new SceneBounds(0, 0, _scene.Width, _scene.Height);
        foreach (var text in Texts)
        {
            if (!Contains(view, text.Bounds, tolerance))
                return $"The text '{text.Text}' at {text.Bounds} is outside of the scene of {_scene.Width}x{_scene.Height}";
        }

        foreach (var shape in Shapes)
        {
            if (!Contains(view, shape.Bounds, tolerance))
                return $"The shape {shape} at {shape.Bounds} is outside of the scene of {_scene.Width}x{_scene.Height}";
        }

        return null;
    }

    /// <summary>
    /// Returns a description of the first arrowhead of a graph diagram whose tip is hidden by a node, or <see langword="null"/>.
    /// The nodes are drawn over the edges.
    /// </summary>
    public string? FindHiddenArrowhead()
    {
        var nodes = Shapes.Where(shape => shape.Classes is ["diagram", "nodes", ..] && shape.IsFilled).ToList();
        foreach (var marker in Shapes.Where(shape => shape.Classes is ["diagram", "edges", ..] && shape.HasClass("marker") && shape.IsFilled))
        {
            // The first point of an arrow, a triangle and a diamond is its tip; the point where the edge touches a circle too
            var tip = marker.Outlines[0][0];
            foreach (var node in nodes)
            {
                if (node.ContainsDeeply(tip, distance: 1.5))
                    return $"The arrowhead {marker} at ({tip.X}, {tip.Y}) is under the shape {node} at {node.Bounds}";
            }
        }

        return null;
    }

    public static bool Contains(SceneBounds outer, SceneBounds inner, double tolerance = 0.01) =>
        inner.X >= outer.X - tolerance && inner.Y >= outer.Y - tolerance && inner.Right <= outer.Right + tolerance && inner.Bottom <= outer.Bottom + tolerance;

    public static bool Intersects(SceneBounds first, SceneBounds second, double tolerance = 0.01) =>
        first.X < second.Right - tolerance && second.X < first.Right - tolerance && first.Y < second.Bottom - tolerance && second.Y < first.Bottom - tolerance;

    private void Add(SceneElement element, SceneTransform transform, string[] classes, SceneBounds? clip)
    {
        // The clip of a group is in the coordinates of its parent
        if (element is SceneGroup { Clip: { } groupClip })
        {
            var bounds = GetBounds([[.. GetCorners(groupClip).Select(point => transform.Apply(point.X, point.Y))]]);
            clip = clip is { } parentClip ? Clip(bounds, parentClip) : bounds;
        }

        if (element.Transform is { } own)
        {
            transform = own.Then(transform);
        }

        if (element.CssClass is { } cssClass)
        {
            classes = [.. classes, .. cssClass.Split(' ')];
        }

        switch (element)
        {
            case SceneGroup group:
                foreach (var child in group.Children)
                {
                    Add(child, transform, classes, clip);
                }

                break;

            case SceneText text:
                AddText(text, transform, classes, clip);
                break;

            case SceneShape shape:
                var outlines = GetOutlines(shape).Select(outline => outline.Select(point => transform.Apply(point.X, point.Y)).ToArray()).ToList();
                if (outlines.Count > 0)
                {
                    Shapes.Add(new DrawnShape(shape, classes, outlines, Clip(IsOpenLine(shape) ? GetLineBounds(outlines, GetHalfStrokeWidth(shape)) : GetBounds(outlines, GetHalfStrokeWidth(shape)), clip)));
                }

                break;
        }
    }

    private void AddText(SceneText text, SceneTransform transform, string[] classes, SceneBounds? clip)
    {
        var metrics = _measurer.Measure(text.Text, text.Font);
        var left = text.X - (text.Anchor switch
        {
            SceneTextAnchor.Middle => metrics.Width / 2,
            SceneTextAnchor.End => metrics.Width,
            _ => 0,
        });
        if (text.Rotation is not 0)
        {
            transform = SceneTransform.Rotate(text.Rotation, text.X, text.Y).Then(transform);
        }

        var box = new SceneBounds(left, text.Y - metrics.Ascent, metrics.Width, metrics.Ascent + metrics.Descent);
        Texts.Add(new DrawnText(text.Text, classes, Clip(GetBounds([[.. GetCorners(box).Select(point => transform.Apply(point.X, point.Y))]]), clip)));
    }

    private static double GetHalfStrokeWidth(SceneShape shape) => shape.Stroke is null ? 0 : Math.Max(0, shape.StrokeWidth / 2);

    private static (double X, double Y)[] GetCorners(SceneBounds bounds) => [(bounds.X, bounds.Y), (bounds.Right, bounds.Y), (bounds.Right, bounds.Bottom), (bounds.X, bounds.Bottom)];

    private static List<(double X, double Y)[]> GetOutlines(SceneShape shape) => shape switch
    {
        SceneRectangle rectangle => [GetCorners(new SceneBounds(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height))],
        SceneCircle circle => [[.. Enumerable.Range(0, 32).Select(i => (circle.CenterX + (circle.Radius * Math.Cos(i * Math.PI / 16)), circle.CenterY + (circle.Radius * Math.Sin(i * Math.PI / 16))))]],
        SceneLine line => [[(line.X1, line.Y1), (line.X2, line.Y2)]],
        ScenePath path => GetPathOutlines(path.Data),
        _ => [],
    };

    private static List<(double X, double Y)[]> GetPathOutlines(PathData path)
    {
        var result = new List<(double X, double Y)[]>();
        var current = new List<(double X, double Y)>();
        foreach (var command in path.ToCubicCurves().Commands)
        {
            switch (command.Kind)
            {
                case PathCommandKind.MoveTo:
                    Flush();
                    current.Add((command.X, command.Y));
                    break;

                case PathCommandKind.CubicTo:
                    var start = current[^1];
                    for (var i = 1; i <= CurveSamples; i++)
                    {
                        var t = i / (double)CurveSamples;
                        var u = 1 - t;
                        current.Add((
                            (u * u * u * start.X) + (3 * u * u * t * command.X1) + (3 * u * t * t * command.X2) + (t * t * t * command.X),
                            (u * u * u * start.Y) + (3 * u * u * t * command.Y1) + (3 * u * t * t * command.Y2) + (t * t * t * command.Y)));
                    }

                    break;

                case PathCommandKind.Close:
                    var first = current[0];
                    Flush();
                    current.Add(first);
                    break;

                default:
                    current.Add((command.X, command.Y));
                    break;
            }
        }

        Flush();
        return result;

        void Flush()
        {
            // A single point after the end of a shape is where the next one could start
            if (current.Count > 1 || (current.Count is 1 && result.Count is 0))
            {
                result.Add([.. current]);
            }

            current.Clear();
        }
    }

    private static SceneBounds GetBounds(IReadOnlyList<(double X, double Y)[]> outlines, double margin = 0)
    {
        var points = outlines.SelectMany(outline => outline).ToList();
        var left = points.Min(point => point.X) - margin;
        var top = points.Min(point => point.Y) - margin;
        return new SceneBounds(left, top, points.Max(point => point.X) + margin - left, points.Max(point => point.Y) + margin - top);
    }

    private static bool IsOpenLine(SceneShape shape) => shape is SceneLine || (shape is ScenePath { Fill: null } path && path.Data.Commands.All(command => command.Kind is not PathCommandKind.Close));

    /// <summary>Returns the bounds of lines whose ends are cut square: the width of a segment goes only across it.</summary>
    private static SceneBounds GetLineBounds(IReadOnlyList<(double X, double Y)[]> outlines, double margin)
    {
        var points = new List<(double X, double Y)>();
        foreach (var outline in outlines)
        {
            points.AddRange(outline);
            for (var i = 1; i < outline.Length; i++)
            {
                var (start, end) = (outline[i - 1], outline[i]);
                var length = Math.Sqrt(((end.X - start.X) * (end.X - start.X)) + ((end.Y - start.Y) * (end.Y - start.Y)));
                if (length is 0)
                    continue;

                var (x, y) = ((start.Y - end.Y) / length * margin, (end.X - start.X) / length * margin);
                points.AddRange([(start.X + x, start.Y + y), (start.X - x, start.Y - y), (end.X + x, end.Y + y), (end.X - x, end.Y - y)]);
            }
        }

        return GetBounds([[.. points]]);
    }

    private static SceneBounds Clip(SceneBounds bounds, SceneBounds? clip)
    {
        if (clip is not { } rectangle)
            return bounds;

        var left = Math.Clamp(bounds.X, rectangle.X, rectangle.Right);
        var top = Math.Clamp(bounds.Y, rectangle.Y, rectangle.Bottom);
        return new SceneBounds(left, top, Math.Clamp(bounds.Right, rectangle.X, rectangle.Right) - left, Math.Clamp(bounds.Bottom, rectangle.Y, rectangle.Bottom) - top);
    }

    /// <summary>A text, with the CSS classes of its groups.</summary>
    internal sealed record DrawnText(string Text, IReadOnlyList<string> Classes, SceneBounds Bounds)
    {
        public bool IsIn(string cssClass) => Classes.Contains(cssClass, StringComparer.Ordinal);
    }

    /// <summary>A shape, with its CSS classes and the ones of its groups. The bounds include the width of the line, without the tips of its corners.</summary>
    internal sealed class DrawnShape(SceneShape shape, IReadOnlyList<string> classes, IReadOnlyList<(double X, double Y)[]> outlines, SceneBounds bounds)
    {
        public SceneShape Shape { get; } = shape;

        public IReadOnlyList<string> Classes { get; } = classes;

        public IReadOnlyList<(double X, double Y)[]> Outlines { get; } = outlines;

        public SceneBounds Bounds { get; } = bounds;

        public bool IsFilled => Shape.Fill is not null && Shape is not SceneLine;

        public bool IsIn(string cssClass) => Classes.Contains(cssClass, StringComparer.Ordinal);

        public bool HasClass(string cssClass) => Shape.CssClass is { } value && value.Split(' ').Contains(cssClass, StringComparer.Ordinal);

        /// <summary>Indicates whether the interior of the shape has a point.</summary>
        public bool ContainsPoint((double X, double Y) point)
        {
            var inside = false;
            foreach (var outline in Outlines)
            {
                for (var i = 0; i < outline.Length; i++)
                {
                    var start = outline[i];
                    var end = outline[(i + 1) % outline.Length];
                    if (start.Y > point.Y != end.Y > point.Y && point.X < ((end.X - start.X) * (point.Y - start.Y) / (end.Y - start.Y)) + start.X)
                    {
                        inside = !inside;
                    }
                }
            }

            return inside;
        }

        /// <summary>Indicates whether a point is inside the shape, at a distance from its outline.</summary>
        public bool ContainsDeeply((double X, double Y) point, double distance) =>
            ContainsPoint(point)
            && ContainsPoint((point.X - distance, point.Y))
            && ContainsPoint((point.X + distance, point.Y))
            && ContainsPoint((point.X, point.Y - distance))
            && ContainsPoint((point.X, point.Y + distance));

        public override string ToString() => string.Join('/', Classes);
    }
}

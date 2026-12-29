using System.Globalization;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using static Meziantou.Framework.WebPlatform.Svg.SvgPathData;

namespace Meziantou.Framework.WebPlatform.Svg;

/// <summary>
/// The bounding boxes of the SVG elements (https://svgwg.org/svg2-draft/coords.html#BoundingBoxes) from the geometry of the
/// elements: the basic shapes and the paths (with the exact extrema of the curves and the arcs), their stroke (caps, joins
/// and miter limit), the glyph cells of the texts (see <see cref="SvgTextLayout"/>), and the containers (the union of the
/// children in the user space, with their transform). The markers and the clipping are not supported.
/// </summary>
internal static class SvgBoundingBox
{
    private const int CurveSamples = 64;

    /// <summary>
    /// https://svgwg.org/svg2-draft/types.html#__svg__SVGGraphicsElement__getBBox: the bounding box in the user space of the
    /// element. An element whose geometry is empty has a zero bounding box (https://github.com/w3c/svgwg/issues/1018). An
    /// element that is not rendered has the bounding box it would have if it were rendered
    /// (https://svgwg.org/svg2-draft/coords.html#BoundingBoxes) when it is a shape, a text or a use element in a non-rendered
    /// element (e.g. defs, symbol, clipPath, mask, or a group with display: none); as in all the browsers, an element that is
    /// not connected, that has display: none itself, or a container element that is not rendered has a zero bounding box.
    /// The other uses (e.g. the object bounding box units, ResizeObserver) set <paramref name="notRenderedGeometry"/> to false:
    /// an element that is not rendered has a zero bounding box.
    /// </summary>
    public static DomRect Compute(SvgElement element, bool fill, bool stroke, SvgOutermostViewport? viewport = null, bool notRenderedGeometry = false)
    {
        if (!IsRendered(element) && !(notRenderedGeometry && HasGeometryWhenNotRendered(element)))
            return new DomRect();

        var box = GetBox(element, fill, stroke, uses: null, new InstanceCount(), viewport);
        return box is { } b ? new DomRect(b.MinX, b.MinY, b.MaxX - b.MinX, b.MaxY - b.MinY) : new DomRect();
    }

    /// <summary>The bounding box of the content of an element that is not rendered (e.g. a clipPath element), in its user space, or null.</summary>
    public static (double MinX, double MinY, double MaxX, double MaxY)? ComputeContent(SvgElement element, SvgOutermostViewport? viewport = null, bool stroke = false)
        => element.IsConnected && GetBox(element, fill: true, stroke, uses: null, new InstanceCount(), viewport) is { } box ? (box.MinX, box.MinY, box.MaxX, box.MaxY) : null;

    /// <summary>
    /// Whether the element is rendered (see <see cref="BoxGeneration"/>): it is connected, it generates an SVG box (neither it
    /// nor its ancestors have display: none, it is not a never-rendered element such as a symbol or in one such as defs, it
    /// is in an svg element, and its conditional processing attributes do not prevent its rendering).
    /// </summary>
    private static bool IsRendered(SvgElement element) => SvgUserSpace.GetStyle(element) is { } style && BoxGeneration.Get(style).IsBeingRendered && SvgConditionalProcessing.IsRendered(element);

    /// <summary>Whether an element that is not rendered has the bounding box it would have if it were rendered (see <see cref="Compute"/>).</summary>
    private static bool HasGeometryWhenNotRendered(SvgElement element)
    {
        if (!element.IsConnected || SvgUserSpace.GetOutermostSvgElement(element) is null || GetComputedValue(element, "display") == "none")
            return false;

        return IsInlineLink(element) || element.LocalName is "rect" or "image" or "circle" or "ellipse" or "line" or "polyline" or "polygon" or "path" or "use" or "text" or "tspan" or "textPath";
    }

    /// <summary>Whether an element is an a element in a text content element: it is measured as the text content elements, not as a container.</summary>
    private static bool IsInlineLink(Element element) => element is SvgAElement && SvgTextLayout.GetTextElement(element) is not null;

    private static string? GetComputedValue(Element element, string property) => SvgUserSpace.GetComputedValue(element, property);

    private static double? ResolveLength(Element element, string? value, double percentageBasis) => SvgUserSpace.ResolveLength(element, value, percentageBasis);

    /// <summary>The use elements whose referenced element is being measured, from the innermost: they detect the reference cycles.</summary>
    internal sealed record UseChain(Element Use, UseChain? Parent)
    {
        /// <summary>
        /// Whether a use element that references <paramref name="target"/> is in a reference cycle
        /// (https://svgwg.org/svg2-draft/struct.html#UseElement): as in Chromium, the referenced element is an ancestor of the
        /// element instance of the use element in the shadow trees being measured, i.e. of the use element or of one of the use
        /// elements of the chain. Stopping at the first element referenced again (rather than at the first use element followed
        /// again) bounds the expansion by the number of referenced elements: the use elements of mutually referencing groups
        /// would otherwise be followed in every order.
        /// </summary>
        public static bool IsCycle(UseChain? chain, Element use, Element target)
        {
            if (target.IsInclusiveAncestorOf(use))
                return true;

            for (; chain is not null; chain = chain.Parent)
            {
                if (target.IsInclusiveAncestorOf(chain.Use))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// The number of elements measured as the content of the use elements in one computation: as in the painting and the hit
    /// testing, at most <see cref="Painter.MaxSvgElementInstances"/> are measured (k use elements per level referencing the
    /// previous level would otherwise measure k^depth instances).
    /// </summary>
    private sealed class InstanceCount
    {
        public int Value { get; set; }
    }

    // Not in GetBox: the closure would be allocated by every call
    private static Box? GetBoxOnNewStack(Element element, bool fill, bool stroke, UseChain? uses, InstanceCount instances, SvgOutermostViewport? viewport)
        => StackGuard.RunOnNewStack(() => GetBox(element, fill, stroke, uses, instances, viewport));

    /// <summary>Returns the bounding box of an element in its user space, or null when it has no geometry (it does not contribute to the bounding box of its parent).</summary>
    private static Box? GetBox(Element element, bool fill, bool stroke, UseChain? uses, InstanceCount instances, SvgOutermostViewport? viewport)
    {
        if (!StackGuard.HasSufficientStack)
            return GetBoxOnNewStack(element, fill, stroke, uses, instances, viewport);

        // The elements measured as the content of a use element are counted: the elements over the limit have no geometry
        if (uses is not null)
        {
            if (instances.Value >= Painter.MaxSvgElementInstances)
                return null;

            instances.Value++;
        }

        if (element is not SvgElement || GetComputedValue(element, "display") == "none")
            return null;

        // The content of a use element is measured again for each of its instances: its cycles depend on them
        if (uses is not null || !(IsMeasuredFromOtherElements(element) || (stroke && element is SvgPathElement)))
            return MeasureBox(element, fill, stroke, uses, instances, viewport);

        var cache = SvgBoundingBoxCache.Get(element);
        viewport ??= cache.GetCurrentViewport(element);
        if (cache.TryGetBox(element, fill, stroke, viewport, out var box))
            return box;

        using var operation = cache.BeginOperation();
        var measures = cache.BeginMeasure(element);
        try
        {
            box = MeasureBox(element, fill, stroke, uses: null, instances, viewport);
            if (instances.Value >= Painter.MaxSvgElementInstances)
            {
                cache.SetOperationResultTransient();
            }

            cache.AddBox(element, fill, stroke, viewport, box);
        }
        finally
        {
            if (measures)
            {
                cache.EndMeasure(element);
            }
        }

        return box;
    }

    /// <summary>Whether the bounding box of an element is the one of other elements: its children, or the element that it references.</summary>
    private static bool IsMeasuredFromOtherElements(Element element) => element.LocalName is "g" or "a" or "svg" or "switch" or "symbol" or "clipPath" or "use";

    private static Box? MeasureBox(Element element, bool fill, bool stroke, UseChain? uses, InstanceCount instances, SvgOutermostViewport? viewport)
    {
        switch (element.LocalName)
        {
            case "rect":
            case "image":
            case "foreignObject":
            {
                var (width, height) = SvgUserSpace.GetViewportSize(element, viewport);
                var w = ResolveLength(element, GetComputedValue(element, "width"), width);
                var h = ResolveLength(element, GetComputedValue(element, "height"), height);

                // https://svgwg.org/svg2-draft/embedded.html#ImageElement: the auto size of an image is its natural size (a
                // negative size is an error: auto)
                if (element is SvgImageElement image && (w is null or < 0 || h is null or < 0) && image.GetUsedSize(w is >= 0 ? w : null, h is >= 0 ? h : null, GetComputedValue(element, "image-orientation") != "none") is { } used)
                {
                    (w, h) = used;
                }

                if (w is not > 0 || h is not > 0)
                    return null;

                var x = ResolveLength(element, GetComputedValue(element, "x"), width) ?? 0;
                var y = ResolveLength(element, GetComputedValue(element, "y"), height) ?? 0;
                var box = new Box(x, y, x + w.Value, y + h.Value);
                return element.LocalName == "rect" ? WithStroke(element, box, fill, stroke, viewport) : fill ? box : null;
            }

            case "circle":
            case "ellipse":
            {
                var (width, height) = SvgUserSpace.GetViewportSize(element, viewport);
                double rx, ry;
                if (element.LocalName == "circle")
                {
                    rx = ry = ResolveLength(element, GetComputedValue(element, "r"), SvgUserSpace.GetNormalizedDiagonal((width, height))) ?? 0;
                }
                else
                {
                    // auto is the other radius (https://svgwg.org/svg2-draft/geometry.html#RX)
                    // A negative radius is an error: it is auto
                    var specifiedRx = ResolveLength(element, GetComputedValue(element, "rx"), width) is >= 0 and var validRx ? validRx : (double?)null;
                    var specifiedRy = ResolveLength(element, GetComputedValue(element, "ry"), height) is >= 0 and var validRy ? validRy : (double?)null;
                    rx = specifiedRx ?? specifiedRy ?? 0;
                    ry = specifiedRy ?? specifiedRx ?? 0;
                }

                if (rx <= 0 || ry <= 0)
                    return null;

                var cx = ResolveLength(element, GetComputedValue(element, "cx"), width) ?? 0;
                var cy = ResolveLength(element, GetComputedValue(element, "cy"), height) ?? 0;
                return WithStroke(element, new Box(cx - rx, cy - ry, cx + rx, cy + ry), fill, stroke, viewport);
            }

            case "line":
            case "polyline":
            case "polygon":
            {
                var geometry = SvgSharedGeometry.Get(element, viewport);
                var fillBox = fill ? geometry.FillBox : null;
                return stroke ? Box.Union(fillBox, GetStrokeBox(element, geometry.Commands, viewport)) : fillBox;
            }

            case "path":
            {
                var path = (SvgPathElement)element;
                var fillBox = fill ? path.GetFillBoundingBox() : null;
                return stroke ? Box.Union(fillBox, GetStrokeBox(element, path.GetUsedPathData(), viewport)) : fillBox;
            }

            case "use":
                return GetUseBox((SvgElement)element, fill, stroke, uses, instances, viewport);

            case "text" or "tspan" or "textPath":
            case "a" when IsInlineLink(element):
                // https://svgwg.org/svg2-draft/coords.html#BoundingBoxes: the glyph cells of the text (the stroke is not included)
                return fill && SvgTextLayout.Get(element, viewport, inResource: true)?.GetBoundingBox(element) is { } textBox ? new Box(textBox.MinX, textBox.MinY, textBox.MaxX, textBox.MaxY) : null;

            case "g" or "a" or "svg" or "switch" or "symbol" or "clipPath":
            {
                Box? result = null;
                for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
                {
                    // https://svgwg.org/svg2-draft/render.html#Elements: the symbol and clipPath elements are never rendered as the
                    // descendants of a container: they only have a bounding box on their own, or when a use element references them
                    if (child.LocalName is "symbol" or "clipPath")
                        continue;

                    if (GetBox(child, fill, stroke, uses, instances, viewport) is not { } childBox)
                        continue;

                    result = Box.Union(result, childBox.Transform(SvgUserSpace.GetTransformToParent(child, viewport)));

                    // https://svgwg.org/svg2-draft/struct.html#SwitchElement: only the first direct child that is rendered
                    if (element.LocalName == "switch")
                        break;
                }

                return result;
            }

            default:
                // The other elements are not rendered
                return null;
        }
    }

    /// <summary>https://svgwg.org/svg2-draft/struct.html#UseElement: the bounding box of the referenced element, translated by x and y.</summary>
    private static Box? GetUseBox(SvgElement use, bool fill, bool stroke, UseChain? uses, InstanceCount instances, SvgOutermostViewport? viewport)
    {
        if (GetUseTarget(use) is not { } referenced || UseChain.IsCycle(uses, use, referenced) || GetBox(referenced, fill, stroke, new UseChain(use, uses), instances, viewport) is not { } box)
            return null;

        if (!ReferenceEquals(referenced.NodeDocument, use.NodeDocument))
        {
            SvgBoundingBoxCache.Get(use).SetOperationResultTransient();
        }

        return box.Transform(SvgUserSpace.GetTransform(referenced, viewport).Then(SvgUserSpace.GetUseTranslation(use, viewport)));
    }

    /// <summary>
    /// Returns the element referenced by a use element in its document (or fragment) or in its external resource document
    /// (<see cref="SvgUseElement.GetReferencedElement"/>), or null (a missing reference, or one that contains the use element).
    /// </summary>
    public static Element? GetUseTarget(Element use)
    {
        var referenced = use is SvgUseElement useElement ? useElement.GetReferencedElement() : SvgLinking.GetReferencedElement(use);
        return referenced is null || referenced.IsInclusiveAncestorOf(use) ? null : referenced;
    }

    /// <summary>
    /// Returns the bounding box of an element of an SVG document fragment in the coordinates of the content box of its
    /// outermost svg element (https://drafts.csswg.org/cssom-view/#dom-element-getclientrects: "the bounding box of the element
    /// as defined by the SVG specification, applying the transforms that apply to the element and its ancestors"): its object
    /// bounding box (or its stroke bounding box when <paramref name="stroke"/> is true), transformed by its transform, the
    /// transforms and viewports of its ancestors and the viewBox and the zoom of the outermost svg element. Returns null when the
    /// element has no geometry.
    /// </summary>
    public static PhysicalQuad? GetBoundingQuad(SvgElement element, SvgOutermostViewport viewport, bool stroke = false)
    {
        if (!IsRendered(element) || GetBox(element, fill: true, stroke, uses: null, new InstanceCount(), viewport) is not { } box || SvgUserSpace.GetTransformToOutermostContentBox(element, out _, viewport) is not { } transform)
            return null;

        return new PhysicalQuad(ToOffset(transform.Apply(box.MinX, box.MinY)), ToOffset(transform.Apply(box.MaxX, box.MinY)), ToOffset(transform.Apply(box.MaxX, box.MaxY)), ToOffset(transform.Apply(box.MinX, box.MaxY)));

        static PhysicalOffset ToOffset(SvgPoint point) => new(point.X, point.Y);
    }

    /// <summary>
    /// Returns the size of the reference box of the transforms of an SVG element without CSS box
    /// (https://drafts.csswg.org/css-transforms-1/#transform-box, see <see cref="SvgUserSpace.GetTransformReferenceBox"/>). The
    /// viewport of the outermost svg element is the content box of its box (<paramref name="viewport"/>, from the layout).
    /// </summary>
    public static (double Width, double Height) GetTransformReferenceBox(SvgElement element, string transformBox, SvgOutermostViewport viewport)
    {
        var box = SvgUserSpace.GetTransformReferenceBox(element, transformBox, viewport);
        return (box.Width, box.Height);
    }

    /// <summary>The fill and stroke bounding boxes of a shape whose stroke box is its fill box expanded by half the stroke width (a rectangle with square or round corners, an ellipse).</summary>
    private static Box? WithStroke(Element element, Box box, bool fill, bool stroke, SvgOutermostViewport? viewport)
    {
        var result = fill ? box : (Box?)null;
        if (stroke && GetStrokeWidth(element, viewport) is { } strokeWidth)
        {
            var half = strokeWidth / 2;
            result = Box.Union(result, new Box(box.MinX - half, box.MinY - half, box.MaxX + half, box.MaxY + half));
        }

        return result;
    }

    /// <summary>The stroke width, or null when the element has no stroke.</summary>
    private static double? GetStrokeWidth(Element element, SvgOutermostViewport? viewport)
    {
        if (GetComputedValue(element, "stroke") is null or "none")
            return null;

        var value = GetComputedValue(element, "stroke-width") ?? "1";
        var first = value.Split(',')[0].Trim();
        return ResolveLength(element, first, SvgUserSpace.GetNormalizedDiagonal(SvgUserSpace.GetViewportSize(element, viewport))) is > 0 and var strokeWidth ? strokeWidth : null;
    }

    /// <summary>
    /// The bounding box of a path, or null when it is empty: the points of its segments, with the extrema of the curves and the
    /// arcs. A subpath that is a single moveto only contributes when it is the last one
    /// (https://svgwg.org/svg2-draft/coords.html#BoundingBoxes: the zero-length segments are included).
    /// </summary>
    public static Box? GetFillBox(List<SvgPathCommand> commands)
    {
        if (commands.Count == 0)
            return null;

        var builder = new FillBoxBuilder();
        var normalizer = new Normalizer(keepArcs: true);
        foreach (var command in commands)
        {
            normalizer.Emit(command, static (builder, segment) => builder.Add(segment), builder);
        }

        return builder.Build();
    }

    /// <summary>Computes the bounding box of the segments of a path, without allocation per segment.</summary>
    private sealed class FillBoxBuilder
    {
        private Box? _box;
        private SvgPoint _current;

        // The start of the current subpath, until the subpath has a segment (null when it has one, or for the subpath that starts
        // implicitly after a closepath)
        private SvgPoint? _pendingMove;

        public void Add(NormalizedSegment segment)
        {
            var start = _current;
            _current = segment.Target;
            if (segment.Type == 'M')
            {
                _pendingMove = segment.Target;
                return;
            }

            // (the start of an implicit subpath is a point of the subpath before it, or the origin when the path has no moveto)
            Include(start);
            _pendingMove = null;
            Include(segment.Target);
            switch (segment.Type)
            {
                case 'C':
                    Span<double> parameters = stackalloc double[4];
                    var count = GetCubicExtrema(start.X, segment.Point1.X, segment.Point2.X, segment.Target.X, parameters);
                    count += GetCubicExtrema(start.Y, segment.Point1.Y, segment.Point2.Y, segment.Target.Y, parameters[count..]);
                    foreach (var t in parameters[..count])
                    {
                        Include(CubicPoint(start, segment.Point1, segment.Point2, segment.Target, t));
                    }

                    break;

                case 'A':
                    Span<double> angles = stackalloc double[MaxArcExtrema];
                    foreach (var angle in angles[..GetArcExtrema(segment.Arc, angles)])
                    {
                        Include(segment.Arc.PointAt(angle));
                    }

                    break;
            }
        }

        public Box? Build()
        {
            if (_pendingMove is { } move)
            {
                Include(move);
            }

            return _box;
        }

        private void Include(SvgPoint point) => _box = Box.Union(_box, new Box(point.X, point.Y, point.X, point.Y));
    }

    /// <summary>The bounding box of the stroke of a path, from the flattened path with its caps and joins, or null when it has none.</summary>
    private static Box? GetStrokeBox(Element element, List<SvgPathCommand> commands, SvgOutermostViewport? viewport)
    {
        if (commands.Count == 0 || GetStrokeWidth(element, viewport) is not { } strokeWidth)
            return null;

        Box? result = null;
        var cap = GetComputedValue(element, "stroke-linecap") ?? "butt";
        var join = GetComputedValue(element, "stroke-linejoin") ?? "miter";
        var miterLimit = double.TryParse(GetComputedValue(element, "stroke-miterlimit"), NumberStyles.Float, CultureInfo.InvariantCulture, out var limit) ? limit : 4;
        foreach (var subpath in Flatten(commands))
        {
            if (subpath.HasSegments)
            {
                result = Box.Union(result, GetStrokeBox(subpath, strokeWidth / 2, cap, join, miterLimit));
            }
        }

        return result;
    }

    private static Box? GetStrokeBox(Subpath subpath, double half, string cap, string join, double miterLimit)
    {
        // The consecutive identical points do not change the direction of the stroke
        var points = new List<SvgPoint>(subpath.Points.Count);
        foreach (var point in subpath.Points)
        {
            if (points.Count == 0 || (point - points[^1]).Length > 1e-9)
            {
                points.Add(point);
            }
        }

        if (subpath.Closed && points.Count > 1 && (points[0] - points[^1]).Length <= 1e-9)
        {
            points.RemoveAt(points.Count - 1);
        }

        Box? result = null;
        void Add(SvgPoint point) => result = Box.Union(result, new Box(point.X, point.Y, point.X, point.Y));
        void AddCircle(SvgPoint center) => result = Box.Union(result, new Box(center.X - half, center.Y - half, center.X + half, center.Y + half));

        // https://svgwg.org/svg2-draft/painting.html#StrokeProperties: a zero-length subpath is stroked with its caps (aligned with the x axis)
        if (points.Count == 1)
        {
            if (cap == "round")
            {
                AddCircle(points[0]);
            }
            else if (cap == "square")
            {
                AddCircle(points[0]);
            }

            return result;
        }

        var count = points.Count;
        var segmentCount = subpath.Closed ? count : count - 1;
        for (var i = 0; i < segmentCount; i++)
        {
            var start = points[i];
            var end = points[(i + 1) % count];
            var normal = Normal(end - start) * half;
            Add(start + normal);
            Add(start - normal);
            Add(end + normal);
            Add(end - normal);
        }

        // The joins
        for (var i = subpath.Closed ? 0 : 1; i < (subpath.Closed ? count : count - 1); i++)
        {
            var vertex = points[i];
            var incoming = Direction(vertex - points[(i - 1 + count) % count]);
            var outgoing = Direction(points[(i + 1) % count] - vertex);
            if (join.Contains("round", StringComparison.Ordinal))
            {
                AddCircle(vertex);
                continue;
            }

            if (join.Contains("bevel", StringComparison.Ordinal))
                continue;

            // The miter join (https://svgwg.org/svg2-draft/painting.html#LineJoin): its length is half the stroke width / sin(θ/2)
            var normal1 = new SvgPoint(-incoming.Y, incoming.X);
            var normal2 = new SvgPoint(-outgoing.Y, outgoing.X);
            var dot = (normal1.X * normal2.X) + (normal1.Y * normal2.Y);
            if (1 + dot <= 1e-12)
                continue;

            var miter = (normal1 + normal2) * (half / (1 + dot));
            if (miter.Length / half > miterLimit)
                continue;

            var cross = (incoming.X * outgoing.Y) - (incoming.Y * outgoing.X);
            Add(cross > 0 ? vertex - miter : vertex + miter);
        }

        // The caps
        if (!subpath.Closed && cap != "butt")
        {
            var first = Direction(points[1] - points[0]);
            var last = Direction(points[^1] - points[^2]);
            if (cap == "round")
            {
                AddCircle(points[0]);
                AddCircle(points[^1]);
            }
            else
            {
                var normalFirst = new SvgPoint(-first.Y, first.X) * half;
                var normalLast = new SvgPoint(-last.Y, last.X) * half;
                Add(points[0] - (first * half) + normalFirst);
                Add(points[0] - (first * half) - normalFirst);
                Add(points[^1] + (last * half) + normalLast);
                Add(points[^1] + (last * half) - normalLast);
            }
        }

        return result;

        static SvgPoint Direction(SvgPoint vector) => vector.Length is > 0 and var length ? vector * (1 / length) : new SvgPoint(1, 0);

        static SvgPoint Normal(SvgPoint vector)
        {
            var direction = Direction(vector);
            return new SvgPoint(-direction.Y, direction.X);
        }
    }

    /// <summary>Converts the path to subpaths of points: the curves and the arcs are sampled, including their extrema, so that the bounding box of the points is the exact bounding box of the path.</summary>
    private static List<Subpath> Flatten(List<SvgPathCommand> commands)
    {
        var flattener = new Flattener();
        var normalizer = new Normalizer(keepArcs: true);
        foreach (var command in commands)
        {
            normalizer.Emit(command, static (flattener, segment) => flattener.Add(segment), flattener);
        }

        return flattener.Subpaths;
    }

    private sealed class Flattener
    {
        // The parameters of the points of a curve, or the positions of the points of an arc in its sweep (from 0 to 1)
        private readonly List<double> _positions = new(CurveSamples + MaxArcExtrema);
        private SvgPoint _current;

        public List<Subpath> Subpaths { get; } = [];

        public void Add(NormalizedSegment segment)
        {
            switch (segment.Type)
            {
                case 'M':
                    Subpaths.Add(new Subpath([segment.Target]));
                    break;

                case 'Z':
                    if (Subpaths.Count > 0)
                    {
                        var closed = Subpaths[^1];
                        closed.HasSegments = true;
                        closed.Closed = true;
                        closed.Points.Add(segment.Target);

                        // A segment after a closepath starts a new subpath at the same point
                        Subpaths.Add(new Subpath([segment.Target]));
                    }

                    break;

                default:
                    if (Subpaths.Count == 0)
                    {
                        Subpaths.Add(new Subpath([_current]));
                    }

                    var subpath = Subpaths[^1];
                    subpath.HasSegments = true;
                    AddPoints(subpath.Points, segment);
                    break;
            }

            _current = segment.Target;
        }

        private void AddPoints(List<SvgPoint> points, NormalizedSegment segment)
        {
            if (segment.Type is 'C' or 'A')
            {
                _positions.Clear();
                for (var i = 1; i < CurveSamples; i++)
                {
                    _positions.Add((double)i / CurveSamples);
                }

                Span<double> extrema = stackalloc double[MaxArcExtrema];
                if (segment.Type == 'C')
                {
                    var count = GetCubicExtrema(_current.X, segment.Point1.X, segment.Point2.X, segment.Target.X, extrema);
                    count += GetCubicExtrema(_current.Y, segment.Point1.Y, segment.Point2.Y, segment.Target.Y, extrema[count..]);
                    _positions.AddRange(extrema[..count]);
                    _positions.Sort();
                    foreach (var t in _positions)
                    {
                        points.Add(CubicPoint(_current, segment.Point1, segment.Point2, segment.Target, t));
                    }
                }
                else
                {
                    var arc = segment.Arc;
                    foreach (var angle in extrema[..GetArcExtrema(arc, extrema)])
                    {
                        _positions.Add((angle - arc.StartAngle) / arc.SweepAngle);
                    }

                    _positions.Sort();
                    foreach (var position in _positions)
                    {
                        points.Add(arc.PointAt(arc.StartAngle + (arc.SweepAngle * position)));
                    }
                }
            }

            points.Add(segment.Target);
        }
    }

    /// <summary>The maximum number of extrema of an arc: 2 for x and 2 for y in a full turn, and the ones at its ends.</summary>
    private const int MaxArcExtrema = 8;

    /// <summary>Writes the angles of the points inside an arc where the derivative of x or y is zero, and returns their number.</summary>
    private static int GetArcExtrema(SvgArc arc, Span<double> angles)
    {
        var count = 0;
        AddAngles(Math.Atan2(-arc.Sin * arc.RadiusY, arc.Cos * arc.RadiusX), angles);
        AddAngles(Math.Atan2(arc.Cos * arc.RadiusY, arc.Sin * arc.RadiusX), angles);
        return count;

        void AddAngles(double extremum, Span<double> angles)
        {
            for (var k = -4; k <= 4 && count < angles.Length; k++)
            {
                var angle = extremum + (k * Math.PI);
                if ((angle - arc.StartAngle) / arc.SweepAngle is > 0 and < 1)
                {
                    angles[count++] = angle;
                }
            }
        }
    }

    /// <summary>Writes the parameters in (0, 1) where the derivative of a cubic Bézier is zero (at most 2), and returns their number.</summary>
    private static int GetCubicExtrema(double p0, double p1, double p2, double p3, Span<double> parameters)
    {
        // B'(t) / 3 = a t² + b t + c
        var a = -p0 + (3 * p1) - (3 * p2) + p3;
        var b = 2 * (p0 - (2 * p1) + p2);
        var c = p1 - p0;
        var discriminant = (b * b) - (4 * a * c);
        if (!(discriminant >= 0))
            return 0;

        // The two roots without the subtraction of two close numbers, which loses their digits when a is almost zero. The curve is
        // linear or quadratic when a is zero: the first root is infinite, or not a number
        var q = -(b + Math.CopySign(Math.Sqrt(discriminant), b)) / 2;
        var count = 0;
        if (q / a is > 0 and < 1 and var first)
        {
            parameters[count++] = first;
        }

        if (c / q is > 0 and < 1 and var second)
        {
            parameters[count++] = second;
        }

        return count;
    }

    private static SvgPoint CubicPoint(SvgPoint p0, SvgPoint p1, SvgPoint p2, SvgPoint p3, double t)
    {
        var u = 1 - t;
        return (p0 * (u * u * u)) + (p1 * (3 * u * u * t)) + (p2 * (3 * u * t * t)) + (p3 * (t * t * t));
    }

    private sealed class Subpath(List<SvgPoint> points)
    {
        public List<SvgPoint> Points { get; } = points;

        public bool HasSegments { get; set; }

        public bool Closed { get; set; }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct Box(double MinX, double MinY, double MaxX, double MaxY)
    {
        public static Box Union(Box? a, Box b) => a is { } box ? new Box(Math.Min(box.MinX, b.MinX), Math.Min(box.MinY, b.MinY), Math.Max(box.MaxX, b.MaxX), Math.Max(box.MaxY, b.MaxY)) : b;

        public static Box? Union(Box? a, Box? b) => b is { } box ? Union(a, box) : a;

        public Box Transform(SvgAffine matrix)
        {
            if (matrix.IsIdentity)
                return this;

            var (p1, p2, p3, p4) = (matrix.Apply(MinX, MinY), matrix.Apply(MaxX, MinY), matrix.Apply(MinX, MaxY), matrix.Apply(MaxX, MaxY));
            return new Box(
                Math.Min(Math.Min(p1.X, p2.X), Math.Min(p3.X, p4.X)),
                Math.Min(Math.Min(p1.Y, p2.Y), Math.Min(p3.Y, p4.Y)),
                Math.Max(Math.Max(p1.X, p2.X), Math.Max(p3.X, p4.X)),
                Math.Max(Math.Max(p1.Y, p2.Y), Math.Max(p3.Y, p4.Y)));
        }
    }
}

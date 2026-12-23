using System.Collections.Frozen;
using System.Globalization;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Formatting;

public sealed partial class SvgMinifyFormatter
{
    /// <summary>The geometry attributes of the shapes that can be converted to paths, by local name.</summary>
    private static readonly FrozenDictionary<string, FrozenSet<string>> ShapeAttributes = new Dictionary<string, FrozenSet<string>>(StringComparer.Ordinal)
    {
        ["rect"] = FrozenSet.Create(StringComparer.Ordinal, "x", "y", "width", "height", "rx", "ry"),
        ["line"] = FrozenSet.Create(StringComparer.Ordinal, "x1", "y1", "x2", "y2"),
        ["polyline"] = FrozenSet.Create(StringComparer.Ordinal, "points"),
        ["polygon"] = FrozenSet.Create(StringComparer.Ordinal, "points"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The geometry properties of the shapes and the paths: a style sheet that declares one of them can change the geometry of a shape.</summary>
    private static readonly FrozenSet<string> GeometryProperties = FrozenSet.Create(StringComparer.Ordinal, "x", "y", "width", "height", "rx", "ry", "cx", "cy", "r", "d", "all");

    /// <summary>The properties that depend on the bounding box, the ends or the number of the elements: the paths that have one of them are not merged.</summary>
    private static readonly FrozenSet<string> ElementDependentProperties = FrozenSet.Create(StringComparer.Ordinal,
        "all", "clip-path", "d", "filter", "-webkit-filter", "backdrop-filter", "marker", "marker-start", "marker-mid", "marker-end", "outline", "outline-style", "path-length", "transform-box",
        "mask", "mask-image", "mask-border", "mask-border-source", "-webkit-mask", "-webkit-mask-image", "-webkit-mask-box-image",
        "offset", "offset-path", "offset-distance", "offset-position", "offset-anchor", "offset-rotate",
        "animation", "animation-name", "-webkit-animation", "-webkit-animation-name", "view-transition-name", "anchor-name");

    /// <summary>The properties read to merge the paths, whose value is not known when an animation changes it.</summary>
    private static readonly FrozenSet<string> PaintProperties = FrozenSet.Create(StringComparer.Ordinal,
        "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "vector-effect", "marker-start", "marker-mid", "marker-end");

    /// <summary>The properties that change the area that the stroke of a path covers.</summary>
    private static readonly FrozenSet<string> StrokeProperties = FrozenSet.Create(StringComparer.Ordinal,
        "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "vector-effect");

    /// <summary>The pseudo-classes that match an element according to the pointer or the URL: they would match all the merged paths.</summary>
    private static readonly FrozenSet<string> DynamicPseudoClasses = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "hover", "active", "focus", "focus-visible", "focus-within", "target", "target-within");

    /// <summary>The elements whose children are all drawn, one after the other.</summary>
    private static readonly FrozenSet<string> PathContainers = FrozenSet.Create(StringComparer.Ordinal, "svg", "g", "a", "defs", "symbol", "clipPath", "mask", "marker", "pattern");

    /// <summary>A shape that is written as a path.</summary>
    /// <param name="PathData">The path data of the shape.</param>
    /// <param name="AttributeIndex">The index of the attribute of the shape that is replaced by the <c>d</c> attribute; its other geometry attributes are not written.</param>
    private sealed record ConvertedShape(string PathData, int AttributeIndex);

    internal sealed partial class Minifier
    {
        private readonly Dictionary<Element, ConvertedShape> _convertedShapes = new(ReferenceEqualityComparer.Instance);

        /// <summary>The path data of the paths that may be merged, minified: for the first path of a group, it draws all the paths of the group.</summary>
        private readonly Dictionary<Element, string> _pathData = new(ReferenceEqualityComparer.Instance);

        private int? GetPathPrecision(Element element) => _formatter.Precision is { } precision && !_analysis.IsInBoundingBoxUnits(element) ? precision : null;

        private static bool IsShapeAttribute(string localName, string attributeName) => ShapeAttributes.TryGetValue(localName, out var attributes) && attributes.Contains(attributeName);

        /// <summary>
        /// Converts the shapes whose path data is shorter than their attributes. The shapes are kept when something in the
        /// document depends on the type of the element or on its attributes: a style sheet, an animation, a text or a motion along
        /// the shape (which the browsers only support for the paths), or the markers (which they do not draw on a <c>rect</c>).
        /// </summary>
        private void ConvertShapesToPaths()
        {
            var facts = _analysis.Facts;
            if (_analysis.KeepStructure || _analysis.KeepAttributeValues || facts.DeclaresAnyProperty || facts.StyleSheetKeywords.Contains("path") || IsReferenced("d"))
                return;

            var convertible = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (localName, attributes) in ShapeAttributes)
            {
                if (!facts.StyleSheetKeywords.Contains(localName) && !(localName == "rect" && _analysis.HasMarkers) && !attributes.Any(IsReferenced))
                {
                    convertible.Add(localName);
                }
            }

            foreach (var element in _analysis.Elements)
            {
                if (element.IsSvgNamespace && convertible.Contains(element.LocalName) && !_analysis.RemovedElements.Contains(element) && ConvertShape(element) is { } shape)
                {
                    _convertedShapes.Add(element, shape);
                }
            }

            bool IsReferenced(string attribute) => facts.SelectedAttributes.Contains(attribute) || facts.AnimatedAttributes.Contains(attribute) || facts.DeclaredProperties.Contains(attribute);
        }

        private ConvertedShape? ConvertShape(Element element)
        {
            if (element.HasAttribute("d") || (element.GetAttributeValue("style") is { } style && DocumentFacts.DeclaresProperty(style, GeometryProperties)))
                return null;

            // The length of the markup that is replaced: the names and the geometry attributes
            var localName = element.LocalName;
            var length = localName.Length - "path".Length - " d=\"\"".Length;
            var attributeIndex = -1;
            for (var i = 0; i < element.AttributeCount; i++)
            {
                var name = element.GetAttributeLocalName(i);
                if (element.GetAttributeNamespace(i) is null && IsShapeAttribute(localName, name) && GetAttributeValue(element, i) is { } value)
                {
                    length += name.Length + value.Length + " =\"\"".Length;
                    attributeIndex = attributeIndex < 0 ? i : attributeIndex;
                }
                else if (name == "id" && GetAttributeValue(element, i) is not null && (_analysis.Facts.HasPathReferences || _analysis.Facts.HasScripts))
                {
                    // The text and the motions along a shape are only rendered for the paths; a script can get the shape
                    return null;
                }
            }

            if (attributeIndex < 0 || GetShapePathData(element) is not { } pathData)
                return null;

            if (_formatter.ShortenPathData)
            {
                pathData = SvgValueMinifier.MinifyPathData(pathData, _analysis.PathSimplification, GetPathPrecision(element)) ?? pathData;
            }

            return pathData.Length < length ? new ConvertedShape(pathData, attributeIndex) : null;
        }

        /// <summary>Returns the path data of a shape, or null when it is not rendered, when it has rounded corners, or when an attribute has an error or a unit other than the pixel.</summary>
        private string? GetShapePathData(Element element)
        {
            switch (element.LocalName)
            {
                case "rect":
                {
                    if (TryGetLength("x") is not { } x || TryGetLength("y") is not { } y || TryGetLength("width") is not { } width || TryGetLength("height") is not { } height)
                        return null;

                    // A rectangle without width or height is not rendered, unlike a path, and the opposite sides of a rendered
                    // one must not be rounded to the same coordinate
                    if (TryGetLength("rx") is not { IsZero: true } || TryGetLength("ry") is not { IsZero: true } || !AreDistinctSides(x, width) || !AreDistinctSides(y, height))
                        return null;

                    return SvgValueMinifier.GetRectPathData(x, y, width, height);
                }

                case "line":
                    return TryGetLength("x1") is { } x1 && TryGetLength("y1") is { } y1 && TryGetLength("x2") is { } x2 && TryGetLength("y2") is { } y2
                        ? SvgValueMinifier.GetLinePathData(x1, y1, x2, y2)
                        : null;

                default:
                    var index = element.FindAttribute(@namespace: null, "points");
                    if (index < 0)
                        return null;

                    // The numbers that have too many digits can be computed once they are rounded
                    var closed = element.LocalName == "polygon";
                    return SvgValueMinifier.GetPolylinePathData(element.GetAttributeValue(index), closed) ?? SvgValueMinifier.GetPolylinePathData(_analysis.GetValue(element, index), closed);
            }

            SvgDecimal? TryGetLength(string name)
            {
                // An attribute that is not written has the default value, whatever its unit (0em)
                var index = element.FindAttribute(@namespace: null, name);
                if (index < 0 || _analysis.IsAttributeRemoved(element, index))
                    return SvgDecimal.Zero;

                // The path has the rounded coordinates of the shape
                var value = _analysis.GetValue(element, index);

                return Analyzer.TryReadLength(InfraAscii.StripLeadingAndTrailingAsciiWhitespace(value), out var number, out var unit) &&
                    (unit.IsEmpty || unit.Equals("px", StringComparison.OrdinalIgnoreCase)) && number.FitsInFloat && number.IsArithmeticSafe ? number : null;
            }

            // The renderers read the coordinates of the path in single precision: the opposite side must not be at the same
            // float, whether the path writes it as a relative coordinate (e.g. a side of 4 at x="249984853913") or as an
            // absolute one when it is shorter (e.g. H1000000020 for a side of 33.12345679 at x="999999986.87654321")
            bool AreDistinctSides(SvgDecimal start, SvgDecimal size)
            {
                if (size.Sign <= 0)
                    return false;

                var end = start + size;
                if (GetPathPrecision(element) is { } precision)
                {
                    start = start.Round(precision);
                    end = end.Round(precision);
                }

                var floatStart = (float)start.ToDouble();
                return start != end && floatStart + (float)(end - start).ToDouble() != floatStart && (float)end.ToDouble() != floatStart;
            }
        }

        /// <summary>
        /// Merges the consecutive paths that have the same attributes, and whose boxes (with their stroke) do not overlap: each
        /// path is drawn as it was, as its fill does not depend on the other ones. The paths are kept when something in the
        /// document depends on their number, their bounding box or their ends, and when a <c>use</c> element draws them too.
        /// </summary>
        private void MergePaths()
        {
            var facts = _analysis.Facts;
            if (_analysis.KeepStructure || _analysis.KeepAttributeValues || _analysis.IsAttributeValueKept("d") || facts.DeclaresAnyProperty || facts.AnimatedAttributes.Contains("d") ||
                facts.DeclaredProperties.Overlaps(ElementDependentProperties) || facts.AnimatedAttributes.Overlaps(PaintProperties) || facts.StyleSheetKeywords.Overlaps(DynamicPseudoClasses))
            {
                return;
            }

            // The width of the stroke and the paint servers are not known when they depend on a condition
            if (facts.HasConditionalRules && (facts.HasStyleSheetFragments || facts.DeclaredProperties.Overlaps(StrokeProperties)))
                return;

            var reusedElements = GetReusedElements();
            foreach (var container in _analysis.Elements)
            {
                // The computed values are only known for the elements of the document
                if (!container.IsSvgNamespace || !PathContainers.Contains(container.LocalName) || _analysis.RemovedElements.Contains(container) || !container.IsConnected || reusedElements.Contains(container))
                    continue;

                PathGroup? group = null;
                for (var child = container.FirstChild; child is not null; child = child.NextSibling)
                {
                    if (!IsWritten(child))
                        continue;

                    var path = child is Element element ? GetMergeablePath(element) : null;
                    if (path is not null && group is not null && group.TryAdd(path))
                        continue;

                    AddGroup(group);
                    group = path is null ? null : new PathGroup(path, () => GetStrokeExtent(path.Element));
                }

                AddGroup(group);
            }

            void AddGroup(PathGroup? group)
            {
                if (group is null || group.Paths.Count == 1)
                    return;

                var first = group.Paths[0].Element;
                if (SvgValueMinifier.MergePathData(group.Paths.ConvertAll(path => path.PathData), _analysis.PathSimplification, _formatter.ShortenPathData ? GetPathPrecision(first) : null) is not { } pathData)
                    return;

                _pathData[first] = pathData;
                foreach (var path in group.Paths.Skip(1))
                {
                    _analysis.RemovedElements.Add(path.Element);
                }
            }
        }

        /// <summary>
        /// Returns the elements that are drawn somewhere else in the document, by a <c>use</c> or a <c>feImage</c> element. There,
        /// they inherit the properties of this element: their fill can be a gradient, and their stroke can be wider.
        /// </summary>
        private HashSet<Element> GetReusedElements()
        {
            var identifiers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in _analysis.Elements)
            {
                if (!element.IsSvgNamespace || _analysis.RemovedElements.Contains(element))
                    continue;

                // The reference can also be the value of an animation (<set attributeName="href" to="#a"/>)
                var isAnimation = AnimationElements.Contains(element.LocalName);
                if (!isAnimation && element.LocalName is not ("use" or "feImage"))
                    continue;

                for (var i = 0; i < element.AttributeCount; i++)
                {
                    if (isAnimation ? element.GetAttributeLocalName(i) is "values" or "to" or "from" or "by" : element.GetAttributeLocalName(i) == "href")
                    {
                        ReplaceIdentifierReferences(element, i, element.GetAttributeValue(i), (id, _) =>
                        {
                            identifiers.Add(id);
                            return null;
                        });
                    }
                }
            }

            var result = new HashSet<Element>(ReferenceEqualityComparer.Instance);
            if (identifiers.Count == 0)
                return result;

            foreach (var element in _analysis.Elements)
            {
                if (element.GetAttributeValue("id") is { } id && identifiers.Contains(id) && !result.Contains(element))
                {
                    result.UnionWith(EnumerateElements(element));
                }
            }

            return result;
        }

        private bool IsWritten(Node node) => node switch
        {
            Element element => !_analysis.RemovedElements.Contains(element),
            Text text => ShouldWriteText(text),
            Comment => !_removeComments,
            _ => true,
        };

        /// <summary>
        /// Returns the path data and the other attributes of a path that can be merged with another one, or null: it has no
        /// children, only presentation attributes that do not depend on its bounding box, and path data without error.
        /// </summary>
        private MergeablePath? GetMergeablePath(Element element)
        {
            if (!element.IsSvgNamespace || GetElementLocalName(element) != "path")
                return null;

            for (var child = element.FirstChild; child is not null; child = child.NextSibling)
            {
                if (IsWritten(child))
                    return null;
            }

            string? pathData = null;
            var attributes = new List<(string Name, string Value)>();
            for (var i = 0; i < element.AttributeCount; i++)
            {
                if (GetAttributeValue(element, i) is not { } value)
                    continue;

                if (element.GetAttributeNamespace(i) is not null)
                    return null;

                var name = GetAttributeLocalName(element, i);
                if (name == "d")
                {
                    pathData = value;
                    continue;
                }

                if (!(name is "class" or "style" or "transform" || PresentationalHints.IsSvgPresentationAttribute(name)) || ElementDependentProperties.Contains(name) ||
                    (name == "style" && DocumentFacts.DeclaresProperty(value, ElementDependentProperties)))
                {
                    return null;
                }

                attributes.Add((name, value));
            }

            if (pathData is not null)
            {
                _pathData.Add(element, pathData);
            }

            if (pathData is null || SvgValueMinifier.GetPathBounds(pathData) is not { } bounds)
                return null;

            attributes.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
            return new MergeablePath(element, pathData, bounds, attributes);
        }

        /// <summary>
        /// Returns the maximum distance between the stroke of a path and its geometry (0 without stroke), or null when the path
        /// cannot be merged: its paint depends on its bounding box (a gradient, a pattern), it has markers, or the width of its
        /// stroke is not known.
        /// </summary>
        private double? GetStrokeExtent(Element element)
        {
            var style = element.NodeDocument.GetStyleEngine().GetStyle(element);
            var stroke = style.GetComputedValue("stroke");
            if (IsPaintServer(style.GetComputedValue("fill")) || IsPaintServer(stroke))
                return null;

            if (style.GetComputedValue("marker-start") != "none" || style.GetComputedValue("marker-mid") != "none" || style.GetComputedValue("marker-end") != "none")
                return null;

            if (stroke == "none")
                return 0;

            if (style.GetComputedValue("vector-effect") != "none")
                return null;

            // The width is rounded as the attributes are, so the paths are merged as the ones of the minified document are
            if (!Analyzer.TryReadLength(style.GetComputedValue("stroke-width"), out var width, out var unit) || unit is not "px")
                return null;

            if (GetPathPrecision(element) is { } precision && width.Round(precision) is { IsZero: false } rounded)
            {
                width = rounded;
            }

            // The distance of the corners of the square caps and of the miter joins, in half widths
            var extent = style.GetComputedValue("stroke-linecap") == "square" ? Math.Sqrt(2) : 1;
            if (style.GetComputedValue("stroke-linejoin") is not ("round" or "bevel"))
            {
                if (!double.TryParse(style.GetComputedValue("stroke-miterlimit"), NumberStyles.Float, CultureInfo.InvariantCulture, out var miterLimit))
                    return null;

                extent = Math.Max(extent, miterLimit);
            }

            return width.ToDouble() / 2 * extent;

            static bool IsPaintServer(string paint) => paint.Contains("url(", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A path that can be merged with a path that has the same attributes.</summary>
        /// <param name="Element">The path, or the shape that is converted to a path.</param>
        /// <param name="PathData">Its path data.</param>
        /// <param name="Bounds">A box that contains its geometry.</param>
        /// <param name="Attributes">Its other attributes, sorted by name.</param>
        private sealed record MergeablePath(Element Element, string PathData, SvgValueMinifier.PathBounds Bounds, List<(string Name, string Value)> Attributes);

        /// <summary>Consecutive paths with the same attributes that do not overlap.</summary>
        private sealed class PathGroup(MergeablePath first, Func<double?> getStrokeExtent)
        {
            /// <summary>The maximum number of boxes of a group that are compared with the box of a path: the box of the whole group is used for larger groups.</summary>
            private const int MaxComparedPaths = 1024;

            private SvgValueMinifier.PathBounds _bounds = first.Bounds;
            private double? _strokeExtent;
            private bool _hasStrokeExtent;

            public List<MergeablePath> Paths { get; } = [first];

            public bool TryAdd(MergeablePath path)
            {
                if (!path.Attributes.SequenceEqual(Paths[0].Attributes))
                    return false;

                // The paths have the same attributes and the same parent: they have the same stroke
                if (!_hasStrokeExtent)
                {
                    _strokeExtent = getStrokeExtent();
                    _hasStrokeExtent = true;
                }

                if (_strokeExtent is not { } strokeExtent)
                    return false;

                var distance = 2 * strokeExtent;
                if (!_bounds.IsDisjoint(path.Bounds, distance) && (Paths.Count > MaxComparedPaths || !Paths.TrueForAll(other => other.Bounds.IsDisjoint(path.Bounds, distance))))
                    return false;

                Paths.Add(path);
                _bounds = _bounds.Union(path.Bounds);
                return true;
            }
        }
    }
}

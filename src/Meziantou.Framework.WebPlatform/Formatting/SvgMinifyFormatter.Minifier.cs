using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Formatting;

public sealed partial class SvgMinifyFormatter
{
    /// <summary>Whether a node or one of its descendants (with the content of the templates) is an SVG element.</summary>
    internal static bool ContainsSvgElements(Node node)
    {
        foreach (var element in EnumerateElements(node))
        {
            if (element.IsSvgNamespace)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The minification of the SVG content of a node: the nodes and the attributes that are written, and the minified values
    /// of the attributes and of the style sheets. The SVG writer and <see cref="HtmlMinifyFormatter"/> (for the inline SVG of
    /// an HTML document) write it with their own syntax.
    /// </summary>
    internal sealed partial class Minifier
    {
        private readonly SvgMinifyFormatter _formatter;
        private readonly Analysis _analysis;
        private readonly bool _html;
        private readonly bool _removeComments;
        private readonly CssFormatter? _styleElementFormatter;
        private readonly CssFormatter? _styleAttributeFormatter;

        /// <summary>The formatted text of the style elements, or null when their text is written as is.</summary>
        private readonly Dictionary<Element, string?> _styleSheets = new(ReferenceEqualityComparer.Instance);

        /// <summary>Analyzes <paramref name="root"/>, the node that is written.</summary>
        /// <param name="formatter">The options of the minification.</param>
        /// <param name="root">The node that is written.</param>
        /// <param name="html">
        /// Whether the node is written as HTML: the HTML parser does not read the namespace declarations, and it puts the
        /// prefixed attributes and elements of the SVG content in no namespace and in the SVG namespace.
        /// </param>
        /// <param name="removeComments">Whether the comments are removed.</param>
        /// <param name="styleElementFormatter">The formatter of the style sheets of the <c>style</c> elements, or null to write them as is.</param>
        /// <param name="styleAttributeFormatter">The formatter of the <c>style</c> attributes, or null to write them as is.</param>
        public Minifier(SvgMinifyFormatter formatter, Node root, bool html, bool removeComments, CssFormatter? styleElementFormatter, CssFormatter? styleAttributeFormatter)
        {
            _formatter = formatter;
            _html = html;
            _removeComments = removeComments;
            _styleElementFormatter = styleElementFormatter;
            _styleAttributeFormatter = styleAttributeFormatter;
            _analysis = new Analyzer(formatter, root, html, removeComments).Analyze();
            if (formatter.ConvertShapesToPaths)
            {
                ConvertShapesToPaths();
            }

            if (formatter.MergePaths)
            {
                MergePaths();
            }
        }

        /// <summary>Returns the local name written for an element: <c>path</c> for a shape that is converted to a path.</summary>
        public string GetElementLocalName(Element element) => _convertedShapes.ContainsKey(element) ? "path" : element.LocalName;

        /// <summary>Returns the local name written for an attribute: <c>d</c> for the attribute of a converted shape that is replaced by its path data.</summary>
        public string GetAttributeLocalName(Element element, int index)
            => _convertedShapes.TryGetValue(element, out var shape) && shape.AttributeIndex == index ? "d" : element.GetAttributeLocalName(index);

        /// <summary>Whether the element and its descendants are not written.</summary>
        public bool IsElementRemoved(Element element) => _analysis.RemovedElements.Contains(element);

        /// <summary>
        /// Whether the text node is written: it is not whitespace that is not rendered, and when it is the text of a style
        /// sheet that is formatted (see <see cref="GetFormattedStyleSheet"/>), it is the first text node of the element.
        /// </summary>
        public bool ShouldWriteText(Text text)
        {
            if (text.ParentNode is Element parent && GetFormattedStyleSheet(parent) is { } css)
                return css.Length > 0 && IsFirstText(parent, text);

            return !_analysis.IsTextRemoved(text);

            static bool IsFirstText(Element parent, Text text)
            {
                for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
                {
                    if (child is Text)
                        return ReferenceEquals(child, text);
                }

                return false;
            }
        }

        /// <summary>Returns the value of an attribute that is written, or null when the attribute is not written.</summary>
        public string? GetAttributeValue(Element element, int index)
        {
            var ns = element.GetAttributeNamespace(index);
            var value = element.GetAttributeValue(index);
            if (ns == Namespaces.Xmlns && !_html)
            {
                // The editor elements that are kept (see Analyzer.IsRemovedSubtree) keep the declaration of their namespace
                if (_formatter.RemoveEditorData && EditorNamespaces.Contains(value) && _analysis.UsedNamespaces?.Contains(value) != true)
                    return null;

                // A prefix declaration whose namespace is not used (the default namespace declarations are handled by the serialization algorithm)
                if (_analysis.UsedNamespaces is { } used && element.GetAttributePrefix(index) is not null && value.Length > 0 && !used.Contains(value))
                    return null;

                return value;
            }

            var localName = element.GetAttributeLocalName(index);
            if (ns is null && _convertedShapes.TryGetValue(element, out var shape))
            {
                if (shape.AttributeIndex == index)
                    return _pathData.GetValueOrDefault(element, shape.PathData);

                if (IsShapeAttribute(element.LocalName, localName))
                    return null;
            }

            if (_analysis.IsAttributeRemoved(element, index))
                return null;

            if (ns is null && localName == "d" && _pathData.TryGetValue(element, out var pathData))
                return pathData;

            value = _analysis.GetValue(element, index);
            if (_analysis.Identifiers.Count > 0 && element.IsSvgNamespace)
            {
                value = ns is null && localName == "id"
                    ? _analysis.Identifiers.GetValueOrDefault(value, value)
                    : ReplaceIdentifierReferences(element, index, value, (id, _) => _analysis.Identifiers.GetValueOrDefault(id));
            }

            // An attribute selector or attr() compares or reads the text of the attribute, not its meaning
            return ns is null && !_analysis.IsAttributeValueKept(localName) ? MinifyAttribute(element, localName, value) : value;
        }

        /// <summary>
        /// Returns the text of the style sheet of a style element, formatted by the formatter of the style elements; null when
        /// the text is written as is: there is no formatter, the element is not a CSS style element, or it has children that
        /// are not text nodes (or comments, when they are removed). In HTML, only the style elements of the SVG content are
        /// formatted: the HTML style elements are written by <see cref="HtmlMarkupWriter"/>.
        /// </summary>
        public string? GetFormattedStyleSheet(Element element)
        {
            if (_styleElementFormatter is not { } cssFormatter || element.LocalName != "style" || !(element.IsSvgNamespace || (element.IsHtmlNamespace && !_html)))
                return null;

            if (_styleSheets.TryGetValue(element, out var result))
                return result;

            if (element.IsCssStyleBlock() && HasOnlyTextChildren(element))
            {
                result = cssFormatter.Format(new CssStyleSheet(element.GetChildTextContent()));
            }

            _styleSheets.Add(element, result);
            return result;

            bool HasOnlyTextChildren(Element element)
            {
                for (var child = element.FirstChild; child is not null; child = child.NextSibling)
                {
                    if (!(child is Text || (child is Comment && _removeComments)))
                        return false;
                }

                return true;
            }
        }

        private string MinifyAttribute(Element element, string name, string value)
        {
            if (!element.IsSvgNamespace && !element.IsHtmlNamespace)
                return value;

            if (name == "style" && _styleAttributeFormatter is { } cssFormatter)
            {
                var declarations = new List<CssDeclarationEntry>();
                CssStyleDeclaration.ParseDeclarationBlock(value, declarations, atRule: null);
                return cssFormatter.Format(new CssStyleProperties(parentRule: null, declarations));
            }

            if (name == "class" && _formatter.CollapseWhitespace)
                return InfraString.StripAndCollapseAsciiWhitespace(value);

            if (!element.IsSvgNamespace)
                return value;

            var localName = element.LocalName;
            string? result = null;
            if (name == "d" ? localName == "path" : name == "path" && localName is "animateMotion" or "textPath")
            {
                if (_formatter.ShortenPathData && !_analysis.InterpolatedPathDataAttributes.Contains(name))
                {
                    result = SvgValueMinifier.MinifyPathData(value, _analysis.PathSimplification, GetPathPrecision(element));
                }
            }
            else if (TransformAttributes.Contains(name))
            {
                if (_formatter.ShortenTransforms)
                {
                    result = SvgValueMinifier.MinifyTransform(value, _formatter.TransformPrecision);
                }
            }
            else if (ColorAttributes.Contains(name))
            {
                if (_formatter.ShortenColors)
                {
                    result = SvgValueMinifier.MinifyColor(value);
                }
            }
            else if (_formatter.ShortenNumbers)
            {
                if (NumberListAttributes.Contains(name) || (name == "points" && localName is "polygon" or "polyline") || (name == "values" && localName == "feColorMatrix"))
                {
                    result = SvgValueMinifier.MinifyNumberList(value);
                }
                else if (LengthAttributes.Contains(name))
                {
                    result = SvgValueMinifier.MinifyLengths(value);
                }
            }

            return result ?? value;
        }
    }
}

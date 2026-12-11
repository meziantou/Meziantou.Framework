using System.Buffers;
using System.Collections.Frozen;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Formatting;

public sealed partial class SvgMinifyFormatter
{
    /// <summary>The attributes whose value is a color (or a paint, which can be a color).</summary>
    private static readonly FrozenSet<string> ColorAttributes = FrozenSet.Create(StringComparer.Ordinal, "fill", "stroke", "stop-color", "flood-color", "lighting-color", "color");

    /// <summary>The attributes whose value is a transform list.</summary>
    private static readonly FrozenSet<string> TransformAttributes = FrozenSet.Create(StringComparer.Ordinal, "transform", "gradientTransform", "patternTransform");

    /// <summary>The attributes whose value is a list of numbers without units.</summary>
    private static readonly FrozenSet<string> NumberListAttributes = FrozenSet.Create(StringComparer.Ordinal,
        "viewBox", "stdDeviation", "baseFrequency", "kernelMatrix", "tableValues", "order", "kernelUnitLength", "radius", "rotate");

    /// <summary>The attributes whose value is a number or a length, or a list of them.</summary>
    private static readonly FrozenSet<string> LengthAttributes = FrozenSet.Create(StringComparer.Ordinal,
        "x", "y", "width", "height", "r", "rx", "ry", "cx", "cy", "fx", "fy", "fr", "x1", "y1", "x2", "y2", "dx", "dy",
        "opacity", "fill-opacity", "stroke-opacity", "stop-opacity", "flood-opacity", "stroke-width", "stroke-miterlimit",
        "stroke-dashoffset", "stroke-dasharray", "offset", "pathLength", "refX", "refY", "markerWidth", "markerHeight", "font-size",
        "letter-spacing", "word-spacing", "startOffset", "textLength", "k1", "k2", "k3", "k4", "specularConstant", "specularExponent",
        "diffuseConstant", "surfaceScale", "scale", "seed", "numOctaves", "divisor", "bias", "targetX", "targetY", "amplitude",
        "exponent", "intercept", "slope", "azimuth", "elevation", "limitingConeAngle", "pointsAtX", "pointsAtY", "pointsAtZ", "z");

    private static readonly SearchValues<char> TextEscapeChars = SearchValues.Create("&<>\r");
    private static readonly SearchValues<char> DoubleQuotedEscapeChars = SearchValues.Create("&<\"\t\n\r");
    private static readonly SearchValues<char> SingleQuotedEscapeChars = SearchValues.Create("&<'\t\n\r");

    private sealed class MinifyWriter(SvgMinifyFormatter formatter, TextWriter output) : XmlMarkupWriter(output)
    {
        private readonly SvgMinifyFormatter _formatter = formatter;

        /// <summary>The formatted text of the style elements, or null when their text is written as is.</summary>
        private readonly Dictionary<Element, string?> _styleSheets = new(ReferenceEqualityComparer.Instance);

        private Analysis? _analysis;

        private Analysis CurrentAnalysis => _analysis ?? throw new InvalidOperationException("The node is not analyzed");

        public override void Write(Node node)
        {
            ArgumentNullException.ThrowIfNull(node);
            _analysis = new Analyzer(_formatter, node).Analyze();
            base.Write(node);
        }

        protected override bool ShouldWrite(Node node) => node switch
        {
            Element element => !CurrentAnalysis.RemovedElements.Contains(element),
            Text text => ShouldWriteText(text),
            Comment => !_formatter.RemoveComments,
            DocumentType => !_formatter.RemoveDocumentType,
            _ => true,
        };

        private bool ShouldWriteText(Text text)
        {
            // The formatted style sheet is written in place of the first text node
            if (text.ParentNode is Element parent && GetFormattedStyleSheet(parent) is { } css)
                return css.Length > 0 && IsFirstText(parent, text);

            return !CurrentAnalysis.IsTextRemoved(text);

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

        protected override string? GetAttributeValue(Element element, int index)
        {
            var ns = element.GetAttributeNamespace(index);
            var value = element.GetAttributeValue(index);
            if (ns == Namespaces.Xmlns)
            {
                // The editor elements that are kept (see Analyzer.IsRemovedSubtree) keep the declaration of their namespace
                if (_formatter.RemoveEditorData && EditorNamespaces.Contains(value) && CurrentAnalysis.UsedNamespaces?.Contains(value) != true)
                    return null;

                // A prefix declaration whose namespace is not used (the default namespace declarations are handled by the serialization algorithm)
                if (CurrentAnalysis.UsedNamespaces is { } used && element.GetAttributePrefix(index) is not null && value.Length > 0 && !used.Contains(value))
                    return null;

                return value;
            }

            if (CurrentAnalysis.IsAttributeRemoved(element, index))
                return null;

            // An attribute selector or attr() compares or reads the text of the attribute, not its meaning
            var localName = element.GetAttributeLocalName(index);
            return ns is null && !CurrentAnalysis.IsAttributeValueKept(localName) ? MinifyAttribute(element, localName, value) : value;
        }

        private string MinifyAttribute(Element element, string name, string value)
        {
            if (!element.IsSvgNamespace && !element.IsHtmlNamespace)
                return value;

            if (name == "style" && _formatter.StyleAttributeFormatter is { } cssFormatter)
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
                if (_formatter.ShortenPathData && !CurrentAnalysis.InterpolatedPathDataAttributes.Contains(name))
                {
                    result = SvgValueMinifier.MinifyPathData(value, CurrentAnalysis.PathSimplification);
                }
            }
            else if (TransformAttributes.Contains(name))
            {
                if (_formatter.ShortenTransforms)
                {
                    result = SvgValueMinifier.MinifyTransform(value);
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

        /// <summary>Writes the value of an attribute with the quote that needs no escaping, and only the characters that must be escaped.</summary>
        protected override void WriteAttributeValue(string value)
        {
            var singleQuote = value.Contains('"', StringComparison.Ordinal) && !value.Contains('\'', StringComparison.Ordinal);
            var quote = singleQuote ? '\'' : '"';
            Output.Write('=');
            Output.Write(quote);
            var span = value.AsSpan();
            while (span.IndexOfAny(singleQuote ? SingleQuotedEscapeChars : DoubleQuotedEscapeChars) is var index && index >= 0)
            {
                Output.Write(span[..index]);
                Output.Write(span[index] switch
                {
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '"' => "&quot;",
                    '\'' => "&apos;",
                    '\t' => "&#9;",
                    '\n' => "&#10;",
                    _ => "&#13;",
                });
                span = span[(index + 1)..];
            }

            Output.Write(span);
            Output.Write(quote);
        }

        protected override void WriteText(Text text)
        {
            ArgumentNullException.ThrowIfNull(text);
            var afterText = IsAfterWrittenText(text);
            if (text.ParentNode is Element parent && GetFormattedStyleSheet(parent) is { } css)
            {
                WriteCharacterData(css, afterText);
                return;
            }

            WriteCharacterData(text.Data, afterText);
        }

        /// <summary>Whether the text is written right after another text node, whose end may be "]]".</summary>
        private bool IsAfterWrittenText(Text text)
        {
            for (var sibling = text.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
            {
                if (ShouldWrite(sibling))
                    return sibling is Text;
            }

            return false;
        }

        /// <summary>Writes a text as escaped text or as a CDATA section, whichever is shorter.</summary>
        private void WriteCharacterData(string data, bool afterText)
        {
            var escapedLength = data.Length;
            for (var i = 0; i < data.Length; i++)
            {
                escapedLength += data[i] switch
                {
                    '&' => 4,
                    '<' => 3,
                    '\r' => 4,
                    '>' when MustEscapeGreaterThan(data, i) => 3,
                    _ => 0,
                };
            }

            // A carriage return is normalized to a line feed in a CDATA section
            if (data.Length + 12 < escapedLength && !data.Contains("]]>", StringComparison.Ordinal) && !data.Contains('\r', StringComparison.Ordinal))
            {
                Output.Write("<![CDATA[");
                Output.Write(data);
                Output.Write("]]>");
                return;
            }

            var span = data.AsSpan();
            var offset = 0;
            while (span.IndexOfAny(TextEscapeChars) is var index && index >= 0)
            {
                Output.Write(span[..index]);
                var position = offset + index;
                switch (span[index])
                {
                    case '&':
                        Output.Write("&amp;");
                        break;
                    case '<':
                        Output.Write("&lt;");
                        break;
                    case '\r':
                        Output.Write("&#13;");
                        break;
                    default:
                        Output.Write(MustEscapeGreaterThan(data, position) ? "&gt;" : ">");
                        break;
                }

                span = span[(index + 1)..];
                offset = position + 1;
            }

            Output.Write(span);

            // "]]>" is not allowed in the text: the ">" that follows "]]" is escaped, and the ">" at the start of the text when the
            // previous text may end with "]"
            bool MustEscapeGreaterThan(string data, int index) => index < 2 ? afterText && (index == 0 || data[0] == ']') : data[index - 1] == ']' && data[index - 2] == ']';
        }

        protected override void WriteProcessingInstruction(ProcessingInstruction processingInstruction)
        {
            ArgumentNullException.ThrowIfNull(processingInstruction);
            Output.Write("<?");
            Output.Write(processingInstruction.Target);
            if (processingInstruction.Data.Length > 0)
            {
                Output.Write(' ');
                Output.Write(processingInstruction.Data);
            }

            Output.Write("?>");
        }

        protected override void WriteVoidElementEnd() => Output.Write("/>");

        /// <summary>
        /// Returns the text of the style sheet of a style element, formatted by <see cref="StyleElementFormatter"/>; null when the
        /// text is written as is: there is no formatter, the element is not a CSS style element, or it has children that are not
        /// text nodes (or comments, when they are removed).
        /// </summary>
        private string? GetFormattedStyleSheet(Element element)
        {
            if (_formatter.StyleElementFormatter is not { } cssFormatter || element.LocalName != "style" || !(element.IsSvgNamespace || element.IsHtmlNamespace))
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
                    if (!(child is Text || (child is Comment && _formatter.RemoveComments)))
                        return false;
                }

                return true;
            }
        }
    }
}

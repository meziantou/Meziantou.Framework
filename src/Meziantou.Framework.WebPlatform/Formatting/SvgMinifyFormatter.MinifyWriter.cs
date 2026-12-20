using System.Buffers;
using System.Collections.Frozen;
using Meziantou.Framework.WebPlatform.Dom;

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

        private Minifier? _minifier;

        private Minifier CurrentMinifier => _minifier ?? throw new InvalidOperationException("The node is not analyzed");

        public override void Write(Node node)
        {
            ArgumentNullException.ThrowIfNull(node);
            _minifier = new Minifier(_formatter, node, html: false, _formatter.RemoveComments, _formatter.StyleElementFormatter, _formatter.StyleAttributeFormatter);
            base.Write(node);
        }

        protected override bool ShouldWrite(Node node) => node switch
        {
            Element element => !CurrentMinifier.IsElementRemoved(element),
            Text text => CurrentMinifier.ShouldWriteText(text),
            Comment => !_formatter.RemoveComments,
            DocumentType => !_formatter.RemoveDocumentType,
            _ => true,
        };

        protected override string? GetAttributeValue(Element element, int index) => CurrentMinifier.GetAttributeValue(element, index);

        protected override string GetLocalName(Element element) => CurrentMinifier.GetElementLocalName(element);

        protected override string GetAttributeLocalName(Element element, int index) => CurrentMinifier.GetAttributeLocalName(element, index);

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
            var precedingBrackets = CountPrecedingWrittenBrackets(text);
            if (text.ParentNode is Element parent && CurrentMinifier.GetFormattedStyleSheet(parent) is { } css)
            {
                WriteCharacterData(css, precedingBrackets);
                return;
            }

            WriteCharacterData(text.Data, precedingBrackets);
        }

        /// <summary>
        /// Returns the number of "]" (at most 2) at the end of the text nodes written right before the text. The text nodes are
        /// merged when the markup is parsed again (the comments between them are removed), so a "&gt;" at the start of the text
        /// may end a "]]&gt;" sequence.
        /// </summary>
        private int CountPrecedingWrittenBrackets(Text text)
        {
            var count = 0;
            for (var sibling = text.PreviousSibling; sibling is not null && count < 2; sibling = sibling.PreviousSibling)
            {
                if (!ShouldWrite(sibling))
                    continue;

                if (sibling is not Text previousText)
                    break;

                var data = previousText.Data;
                var index = data.Length - 1;
                while (index >= 0 && count < 2 && data[index] == ']')
                {
                    count++;
                    index--;
                }

                if (index >= 0)
                    break;
            }

            return count;
        }

        /// <summary>Writes a text as escaped text or as a CDATA section, whichever is shorter.</summary>
        private void WriteCharacterData(string data, int precedingBrackets)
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

            // "]]>" is not allowed in the text: the ">" that follows "]]" is escaped, including the "]" that end the text nodes
            // written right before the text
            bool MustEscapeGreaterThan(string data, int index) => index switch
            {
                0 => precedingBrackets >= 2,
                1 => data[0] == ']' && precedingBrackets >= 1,
                _ => data[index - 1] == ']' && data[index - 2] == ']',
            };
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
    }
}
